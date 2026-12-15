using System;
using System.Threading;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Switcher {
    internal interface IQuotaSource { Roster FetchQuota(CancellationToken cancel=default(CancellationToken)); }

    internal sealed class Limit {
        public double? Remaining;
        public DateTimeOffset? Reset;
        public int Minutes;
        public string Label {
            get {
                if(Minutes==10080) return "每周剩余";
                if(Minutes%1440==0) return Minutes/1440+" 天剩余";
                if(Minutes%60==0) return Minutes/60+" 小时剩余";
                return Minutes+" 分钟剩余";
            }
        }
        public bool Expired(DateTimeOffset now) { return Reset.HasValue && Reset.Value<=now; }
        public string Amount(DateTimeOffset now) {
            if(Expired(now) || !Remaining.HasValue) return "—";
            if(Remaining>0 && Remaining<1) return "<1%";
            return Math.Floor(Remaining.Value).ToString(CultureInfo.InvariantCulture)+"%";
        }
        public string When(DateTimeOffset now) {
            if(Expired(now)) return "已到期，请刷新";
            if(!Reset.HasValue) return Remaining.HasValue ? "重置时间未知" : "暂无数据";
            var date=Reset.Value.LocalDateTime;
            var days=(date.Date-now.LocalDateTime.Date).Days;
            return (days==0?"今天":days==1?"明天":date.ToString("MM/dd",CultureInfo.InvariantCulture))
                +date.ToString(" HH:mm",CultureInfo.InvariantCulture)+" 重置";
        }
    }

    // Treat quota metadata as optional. A malformed measurement must not break account selection.
    internal sealed class Quota {
        public Limit Short=new Limit{Minutes=300}, Week=new Limit{Minutes=10080};
        public DateTimeOffset? Updated;
        public bool Online, FromLocal;
        internal Quota Cached() {
            return new Quota{Short=Short,Week=Week,Updated=Updated,FromLocal=FromLocal};
        }
        public bool HasData { get { return Short.Remaining.HasValue || Week.Remaining.HasValue; } }
        static object Get(object raw,string key) {
            var map=raw as IDictionary<string,object>;
            object item;
            return map!=null && map.TryGetValue(key,out item) ? item : null;
        }
        static double? Number(object raw,double max) {
            double value;
            if(raw==null || raw is bool || !Double.TryParse(Convert.ToString(raw,CultureInfo.InvariantCulture),
                NumberStyles.Float,CultureInfo.InvariantCulture,out value) || !(value>=0 && value<=max)) return null;
            return value;
        }
        static DateTimeOffset? Time(object raw) {
            var seconds=Number(raw,4102444800L);
            if(!seconds.HasValue || seconds.Value==0) return null;
            return DateTimeOffset.FromUnixTimeSeconds((long)seconds.Value);
        }
        public static Quota Read(object raw,bool fromRequest) {
            var data=new Quota { Updated=Time(Get(raw,"updated_at")) };
            data.FromLocal=(Get(raw,"source") as string)=="local";
            data.Online=fromRequest && (Get(raw,"source") as string)=="api" &&
                        Get(Get(raw,"refresh"),"status") as string=="ok";
            foreach(var key in new[]{"primary","secondary"}) {
                var window=Get(raw,key);
                if(window==null) continue;
                var duration=Number(Get(window,"window_minutes"),525600);
                var used=Number(Get(window,"used_percent"),100);
                int minutes=duration>=1 ? (int)duration.Value : key=="primary"?300:10080;
                var limit=new Limit{Minutes=minutes,Reset=Time(Get(window,"resets_at")),
                    Remaining=used.HasValue?(double?)(100-used.Value):null};
                if(minutes==10080 || (minutes!=300 && key=="secondary")) data.Week=limit;
                else data.Short=limit;
            }
            return data;
        }

        public static void Merge(Roster target,Roster response,WorkspaceNames cache=null) {
            var byKey=response.accounts.ToDictionary(a=>a.account_key,StringComparer.Ordinal);
            foreach(var row in target.accounts) {
                if(!row.Stored) continue;
                Account match;
                if(!byKey.TryGetValue(row.account_key,out match)) continue;
                if(!String.IsNullOrWhiteSpace(match.account_name)) row.account_name=match.account_name;
                if(!String.IsNullOrWhiteSpace(match.plan)) row.plan=match.plan;
                var data=Read(match.usage,true);
                if(row.Multiple && !data.Online) continue;
                if(data.Online && data.HasData && row.account_key.Contains("::") &&
                    !row.account_key.StartsWith("apikey::",StringComparison.OrdinalIgnoreCase)) {
                    var sample=UsageSample.FromVerified(data,row.plan);
                    if(row.Quota.HasData && (sample==null || data.Updated<row.Quota.Updated)) continue;
                    if(cache!=null) cache.RememberVerified(row.account_key,sample);
                }
                if((data.Online && data.HasData) || (data.HasData && (!row.Quota.HasData ||
                    (data.Updated.HasValue && (!row.Quota.Updated.HasValue || data.Updated>row.Quota.Updated))))) row.Quota=data;
            }
        }
    }

    internal sealed partial class Desktop {
        const int RowHeight=98;
        // The overview and the expanded row render the same quota sample in different styles.
        sealed class MeterView {
            public Account Row;
            public Grid Grid;
            public TextBlock Stamp;
            public bool Dark;
        }
        readonly List<MeterView> meters=new List<MeterView>();
        readonly System.Windows.Threading.DispatcherTimer clock=new System.Windows.Threading.DispatcherTimer();
        Task pending=Task.FromResult(0);
        CancellationTokenSource refreshCancellation;
        bool requesting,refreshWarning;

        Grid MeterPair(Account account,bool dark,TextBlock stamp) {
            var grid=new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(16)});
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            meters.Add(new MeterView{Row=account,Grid=grid,Stamp=stamp,Dark=dark});
            return grid;
        }

        void PaintMeter(Grid parent,int column,Limit data,bool dark,bool stale,DateTimeOffset now) {
            bool unavailable=data.Expired(now) || !data.Remaining.HasValue;
            double left=unavailable?0:data.Remaining.Value;
            var muted=dark?"#C3CDE3":"#626E83";
            var accent=left<=10 ? (dark?"#FFAE93":"#BC492C") : (dark?"#82E5D2":"#5271C9");
            var color=unavailable?muted:left<=10?accent:dark?"#FFFFFF":"#1C2941";
            var holder=new StackPanel { VerticalAlignment=VerticalAlignment.Center };
            var text=new DockPanel {LastChildFill=false};
            var when=Label(!data.Remaining.HasValue && !data.Reset.HasValue && requesting?"正在查询":data.When(now),11.5,muted);
            DockPanel.SetDock(when,Dock.Right); text.Children.Add(when);
            var label=Label(data.Label,12,muted);
            text.Children.Add(label);
            var value=Label(data.Amount(now),14,color,true);value.Margin=new Thickness(6,-1,0,0); text.Children.Add(value);
            holder.Children.Add(text);
            var bar=new Grid {Height=4,Margin=new Thickness(0,5,0,0)};
            bar.Children.Add(new Border{CornerRadius=new CornerRadius(2),Background=Ink(dark?"#38C4D1EE":"#E8ECF3")});
            if(left>0) {
                var fill=new Border{CornerRadius=new CornerRadius(2),Background=Ink(accent),Opacity=stale?0.65:1};
                bar.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(left,GridUnitType.Star)});
                bar.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(100-left,GridUnitType.Star)});
                Grid.SetColumnSpan(bar.Children[0],2);
                bar.Children.Add(fill);
            }
            holder.Children.Add(bar);
            Grid.SetColumn(holder,column);
            parent.Children.Add(holder);
        }

        void PaintQuotas() {
            var now=DateTimeOffset.Now;
            bool stale=false,cached=false;
            DateTimeOffset? oldest=null;
            foreach(var pair in meters) {
                var grid=pair.Grid;
                var quota=pair.Row.Quota;
                bool dark=pair.Dark;
                bool old=!quota.Online || !quota.Updated.HasValue || now-quota.Updated.Value>TimeSpan.FromMinutes(10);
                bool expired=quota.Short.Expired(now)||quota.Week.Expired(now);
                bool single=quota.Short.Minutes>=1440 && quota.Short.Remaining.HasValue &&
                    !quota.Week.Remaining.HasValue && !quota.Week.Reset.HasValue;
                if(expired || !quota.Short.Remaining.HasValue || (!single && !quota.Week.Remaining.HasValue)) stale=true;
                if(old && quota.HasData) cached=true;
                if(quota.Updated.HasValue && (!oldest.HasValue || quota.Updated<oldest)) oldest=quota.Updated;
                grid.ToolTip=(quota.Online?"在线额度":"本地记录")+
                    (quota.Updated.HasValue?" · "+quota.Updated.Value.LocalDateTime.ToString("MM/dd HH:mm"):"")+
                    "\n重置时间按电脑本地时区显示"+
                    (pair.Row.Linked && !pair.Row.active && !quota.Online?"\n请按 F5 重试，或检查该空间的独立授权。":"");
                grid.Children.Clear();
                PaintMeter(grid,0,quota.Short,dark,old,now);
                if(single) Grid.SetColumnSpan(grid.Children[0],3);
                else PaintMeter(grid,2,quota.Week,dark,old,now);
                pair.Stamp.Text=old && quota.HasData ?
                    (quota.FromLocal?"本地估算 ":"缓存 ")+(quota.Updated.HasValue?quota.Updated.Value.LocalDateTime.ToString(
                    quota.Updated.Value.LocalDateTime.Date==now.LocalDateTime.Date?"HH:mm":"MM/dd HH:mm"):""):"";
            }
            var status=Find<TextBlock>("QuotaStatus");
            status.Text=meters.Count==0?"":requesting?"额度更新中…":stale?"部分额度待刷新":cached || !oldest.HasValue?"含缓存额度":
                "额度更新于 "+oldest.Value.LocalDateTime.ToString("HH:mm");
            if(!requesting && meters.Count>0 && meters.All(m=>!m.Row.Quota.HasData)) status.Text="额度暂不可用";
            if(!requesting && roster!=null && roster.accounts.Any(a=>a.Pending)) {
                int pendingCount=roster.accounts.Count(a=>a.Pending && !a.NeedsLogin);
                status.Text=pendingCount>0 ? pendingCount+" 个空间待同步" : "部分空间需授权";
            }
            status.ToolTip="打开时自动刷新所有已授权空间，按 F5 可重新查询。标有缓存的额度来自上次成功查询。";
        }
        internal void ApplyWorkspaceData(Roster data,Roster result) {
            if(roster!=data || !IsLoaded) return;
            Quota.Merge(data,result,names);
            foreach(var row in data.accounts)
                if(row.Quota.Online && row.Quota.HasData) confirmed[row.account_key]=row.Quota;
            UpdateNames();
            PaintQuotas();
        }
        // Refresh does not enter the workspace-switch workflow. Run independent providers
        // concurrently, then reconcile once by workspace key, including collapsed groups.
        async Task RefreshQuotas(Roster data,IQuotaSource provider) {
            var stop=new CancellationTokenSource();
            refreshCancellation=stop;
            var cancel=stop.Token;
            var visible=roster;
            bool refreshOnly=data==null;
            try {
                if(refreshOnly) {
                    try {data=await Task.Run(()=>source.List(cancel));}
                    catch(Exception) {
                        if(IsLoaded && roster==visible && !busy) {
                            foreach(var row in visible.accounts) row.Quota=row.Quota.Cached();
                            Notice("刷新失败，已保留上次的账号和额度。请按 F5 重试。",true);
                            refreshWarning=true;
                        }
                        return;
                    }
                    if(!IsLoaded || roster!=visible || busy) return;
                }
                var saved=data.accounts.Where(a=>a.Stored).ToArray();
                var stored=Task.Run(()=>{
                    try {return provider.FetchQuota(cancel);} catch(Exception) {return null;}
                });
                var profiles=Task.Run(()=>{
                    try {
                        if(source is LocalBackend) return QuotaProfile.ReadAll(saved,names,cancel);
                    } catch(Exception) {}
                    return new QuotaProfile.Reading[0];
                });
                var discovery=source as IDiscovery;
                Session session=null;
                UsageSample current=null;
                bool discoveryFailed=false;
                if(discovery!=null && (data.Active!=null || data.SessionUnknown)) {
                    try {
                        session=await Task.Run(()=>{
                            using(var client=discovery.OpenSession(cancel)) {
                                var login=client.List(true);
                                login.Check(login.ActiveKey);
                                if(!saved.Any(a=>a.account_key==login.ActiveKey) && saved.Any(login.Owns)) {
                                    try {
                                        current=client.ReadUsage(login);
                                        names.SaveUsage(login.ActiveKey,current);
                                    } catch(Exception) {}
                                }
                                return login;
                            }
                        });
                    } catch(Exception) {discoveryFailed=true;}
                }
                var readings=await profiles;
                var result=await stored;
                if(cancel.IsCancellationRequested || roster!=visible || !IsLoaded || busy) return;

                // Do not publish the registry-only list. It omits session-linked workspaces.
                bool reconcile=refreshOnly || visible!=data;
                int count=data.accounts.Length;
                bool changed=false;
                if(session!=null) {
                    changed=data.Align(session);
                    if(!data.SessionUnknown) {
                        session.Expand(data,names);
                        names.RememberLinked(data,session);
                    }
                }
                if(reconcile && !data.SessionUnknown && visible.active_account_key==data.active_account_key) {
                    // A timeout isn't a membership removal. Keep only entries bound to a
                    // still-saved owner. Successful discovery supersedes the previous list.
                    var missing=visible.accounts.Where(old=>!old.Stored && !old.active &&
                        (discoveryFailed || (old.QuotaOnly && QuotaProfile.Exists(old))) &&
                        saved.Any(owner=>owner.GroupKey==old.GroupKey) && !names.Skipped(old.account_key) &&
                        !data.accounts.Any(a=>a.account_key==old.account_key));
                    data.accounts=data.accounts.Concat(missing.Select(old=>new Account{
                        account_key=old.account_key,email=old.email,plan=old.plan,NativeName=old.NativeName,
                        Linked=old.Linked,QuotaOnly=old.QuotaOnly,Pending=old.Pending,NeedsLogin=old.NeedsLogin
                    })).ToArray();
                }
                QuotaProfile.Merge(data,readings);
                if(current!=null && session!=null && data.Active!=null && data.Active.Linked && data.active_account_key==session.ActiveKey)
                    data.Active.Quota=current.Apply(data.Active,true);
                bool redraw=reconcile ? !visible.UpdateMatchingRows(data) : changed || count!=data.accounts.Length;
                if(redraw) {
                    string previous=message.Text;
                    var previousInk=message.Foreground;
                    var previousIcon=state.Data;
                    Display(data);
                    if(!refreshOnly && !changed) {
                        message.Text=previous;
                        message.Foreground=state.Stroke=previousInk;
                        state.Data=previousIcon;
                    }
                }
                if(result!=null) ApplyWorkspaceData(roster,result);
                else UpdateNames();
                if(discoveryFailed) {
                    Notice(data.SessionUnknown?"无法核实当前空间，请按 F5 重试。":
                        "已核实当前空间，其他空间的清单暂未更新。可按 F5 重试。",data.SessionUnknown);
                    refreshWarning=true;
                } else if(refreshOnly && !redraw && !data.SessionUnknown && refreshWarning)
                    Notice("已更新账号列表。");
            } finally {
                refreshCancellation=null;
                stop.Dispose();
                if(IsLoaded) {
                    requesting=false;
                    refresh.IsEnabled=!busy;
                    PaintQuotas();
                }
            }
        }
    }
}
