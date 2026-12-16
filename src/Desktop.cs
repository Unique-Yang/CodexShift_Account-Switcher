using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Markup;
using System.Reflection;
using System.Runtime.InteropServices;

[assembly: AssemblyTitle("CodexShift")]
[assembly: AssemblyProduct("CodexShift")]
[assembly: AssemblyCompany("CodexShift contributors")]
[assembly: AssemblyFileVersion("1.0.1.0")]
[assembly: AssemblyInformationalVersion("1.0.1")]

namespace Switcher {
    // Vector decoration. All coordinates are device-independent; no bitmap backgrounds.
    sealed class Ribbon : FrameworkElement {
        protected override void OnRender(DrawingContext dc) {
            double w=ActualWidth,h=ActualHeight;
            if (w<1 || h<1) return;
            dc.PushClip(new RectangleGeometry(new Rect(0,0,w,h),18,18));
            dc.PushTransform(new ScaleTransform(w/500,h/136));
            var glow=new RadialGradientBrush(Color.FromArgb(145,95,80,229),Colors.Transparent);
            dc.DrawEllipse(glow,null,new Point(475,90),145,130);
            var shimmer=new RadialGradientBrush(Color.FromArgb(92,46,213,223),Colors.Transparent);
            dc.DrawEllipse(shimmer,null,new Point(410,146),125,82);
            for (int i=0;i<39;i++) {
                double t=i/38.0;
                var lines=new StreamGeometry();
                using (var c=lines.Open()) {
                    c.BeginFigure(new Point(179+68*t,163),false,false);
                    c.BezierTo(new Point(277,139-94*t),new Point(329,45+130*t),new Point(403,82+23*t),true,false);
                    c.BezierTo(new Point(462,112-80*t),new Point(460,-10+95*t),new Point(530,3+76*t),true,false);
                }
                var b=new LinearGradientBrush();
                b.StartPoint=new Point(255,0); b.EndPoint=new Point(520,0); b.MappingMode=BrushMappingMode.Absolute;
                b.GradientStops.Add(new GradientStop(Color.FromArgb(0,101,229,244),0));
                b.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(78+85*t),101,229,244),0.5));
                b.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(185-70*t),193,184,255),0.82));
                b.GradientStops.Add(new GradientStop(Color.FromArgb(42,201,185,254),1));
                dc.DrawGeometry(null,new Pen(b,0.74),lines);
            }
            dc.Pop();dc.Pop();
        }
    }

    sealed partial class Desktop : Window {
        readonly IBackend source;
        internal readonly Grid Root;
        internal readonly StackPanel Rows;
        internal readonly ScrollViewer Viewport;
        readonly Button add,refresh;
        readonly TextBlock message,identity,plan,section;
        readonly Path state;
        readonly Geometry defaultIcon;
        Roster roster;
        bool busy,writing;
        internal T Find<T>(string name) where T:FrameworkElement { return (T)Root.FindName(name); }
        static SolidColorBrush Ink(string hex) {
            var brush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();return brush;
        }
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
        public Desktop(IBackend backend,WorkspaceNames preferences=null,MenuEntry entry=null) {
            source=backend;
            names=preferences??new WorkspaceNames(backend is LocalBackend ? System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexAccountSwitcher","Workspaces") : null);
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Switcher.Window.xaml"))
                Root=(Grid)XamlReader.Load(stream);
            Title=Program.ProductName;
            Width=Math.Min(468,SystemParameters.WorkArea.Width-16);
            Height=Math.Min(720,SystemParameters.WorkArea.Height-16);
            SizeToContent=SizeToContent.Manual; WindowStartupLocation=WindowStartupLocation.CenterScreen;
            FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI"); Background=Brushes.White;
            WindowStyle=WindowStyle.None; ResizeMode=ResizeMode.CanMinimize;
            WindowChrome.SetWindowChrome(this,new WindowChrome {
                CaptionHeight=0, CornerRadius=new CornerRadius(0), GlassFrameThickness=new Thickness(0),
                ResizeBorderThickness=new Thickness(0), UseAeroCaptionButtons=false
            });
            SourceInitialized+=(s,e)=>{
                var h=new WindowInteropHelper(this).Handle;
                HwndSource.FromHwnd(h).CompositionTarget.RenderMode=RenderMode.SoftwareOnly;
                int rounded=2; DwmSetWindowAttribute(h,33,ref rounded,4);
            };
            Content=Root;
            Find<Grid>("Wave").Children.Add(new Ribbon());
            Find<Grid>("TitleBar").MouseLeftButtonDown+=(s,e)=>{
                if(e.ButtonState==MouseButtonState.Pressed) DragMove();
            };
            Find<Button>("Minimize").Click+=(s,e)=>WindowState=WindowState.Minimized;
            Find<Button>("CloseWindow").Click+=(s,e)=>Close();
            if(entry==null && backend is LocalBackend) entry=MenuEntry.Local;
            BindMenu(entry);
            add=Find<Button>("Add"); refresh=Find<Button>("Reload");
            addSpace=Find<Button>("AddSpace");editSpace=Find<Button>("EditSpace");
            addSpace.Click+=async (s,e)=>await Submit(null,true);
            editSpace.Click+=(s,e)=>Rename(roster==null?null:roster.Active);
            Find<Button>("RemoveActive").Click+=async(s,e)=>await RequestRemoval(roster==null?null:roster.Active);
            identity=Find<TextBlock>("Identity"); plan=Find<TextBlock>("Plan"); section=Find<TextBlock>("Section");
            message=Find<TextBlock>("Message"); state=Find<Path>("StateIcon"); defaultIcon=state.Data;
            Rows=Find<StackPanel>("Rows"); Viewport=Find<ScrollViewer>("Viewport");
            clock.Interval=TimeSpan.FromSeconds(30);
            clock.Tick+=(s,e)=>{if(!busy && roster!=null) PaintQuotas();};
            Closed+=(s,e)=>clock.Stop();
            refresh.Click+=async(s,e)=>await RefreshOnReturn();
            add.Click+=async(s,e)=>await Submit(null);
            Closing+=(s,e)=>{ if(writing){e.Cancel=true;Notice("正在处理账号，请等待操作完成。");} };
            PreviewKeyDown+=(s,e)=>{
                if(e.Key==Key.Escape) { Close(); e.Handled=true;return; }
                if(busy) return;
                if(e.Key==Key.F5) { e.Handled=true;refresh.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return; }
                if(e.Key!=Key.Up && e.Key!=Key.Down) return;
                var actions=navigation.Where(b=>b.IsVisible).ToArray();
                if(actions.Length==0) return;
                int from=Array.FindIndex(actions,a=>a.IsKeyboardFocused);
                int next=from<0?0:(from+(e.Key==Key.Down?1:-1)+actions.Length)%actions.Length;
                actions[next].Focus();actions[next].BringIntoView();e.Handled=true;
            };
            SetBusy(true);
            Loaded+=async (s,e)=>await LoadList();
            if(backend is LocalBackend) Activated+=async (s,e)=>await RefreshOnReturn();
        }
        void BindMenu(MenuEntry entry) {
            var shortcut=Find<Button>("MenuButton");
            if(entry==null) {shortcut.IsEnabled=false;return;}
            Activated+=(s,e)=>{if(shortcut.IsEnabled) UpdateMenu(entry,shortcut);};
            Loaded+=async(s,e)=>{
                if(entry.Enabled && !entry.Running) await ChangeMenu(entry,shortcut,true,true);
                else UpdateMenu(entry,shortcut);
            };
            shortcut.Click+=async(s,e)=>await ChangeMenu(entry,shortcut,!entry.Running,false);
        }
        static void UpdateMenu(MenuEntry entry,Button shortcut) {
            bool running=entry.Running;
            shortcut.Content=running?"菜单入口已开":"开启菜单入口";
            shortcut.Foreground=Ink(running?"#087258":"#596070");
            shortcut.ToolTip=running?"点击关闭菜单入口，关闭后下次也不会自动开启":
                "在「退出登录」旁显示切换账号入口，下次打开时自动开启";
        }
        async Task ChangeMenu(MenuEntry entry,Button shortcut,bool start,bool automatic) {
            shortcut.IsEnabled=false;
            if(automatic) shortcut.Content="入口开启中…";
            try {
                if(!automatic) entry.Remember(start);
                if(!await entry.Apply(start)) Notice("入口状态未改变，请重试。",true);
                else if(!automatic) Notice(start?"打开 Codex 头像菜单，在「退出登录」旁点「切换账号」。":"已关闭菜单入口。",false,true);
            } catch(Exception) {Notice("无法更新菜单入口，请检查安装目录和设置权限。",true);}
            finally {shortcut.IsEnabled=true;UpdateMenu(entry,shortcut);}
        }
        internal bool Busy {get{return busy;}}
        void SetBusy(bool value) {
            busy=value; refresh.IsEnabled=!value && !requesting; add.IsEnabled=!value && roster!=null;
            Rows.IsEnabled=add.IsEnabled;
            addSpace.IsEnabled=add.IsEnabled && roster.Active!=null;
            editSpace.IsEnabled=add.IsEnabled && roster.Active!=null;
            Find<Button>("RemoveActive").IsEnabled=editSpace.IsEnabled;
        }
        void Notice(string text,bool error=false,bool success=false) {
            refreshWarning=false;
            message.Text=text;
            message.Foreground=Ink(error?"#B1392D":success?"#08755A":"#626B7A");
            state.Stroke=message.Foreground;
            state.Data=success?Geometry.Parse("M2,9 L7,14 L16,4"):defaultIcon;
        }
        static TextBlock Label(string value,double size,string color,bool bold=false) {
            return new TextBlock {Text=value,FontSize=size,Foreground=Ink(color),
                FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,
                TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
        }
        Grid Row(Account row,int index,bool nested=false) {
            var grid=new Grid{Height=nested?(row.Pending?54:88):RowHeight};
            grid.RowDefinitions.Add(new RowDefinition{Height=new GridLength(nested?51:56)});
            grid.RowDefinitions.Add(new RowDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(nested?0:46)});
            grid.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(1,GridUnitType.Star)});
            grid.ColumnDefinitions.Add(new ColumnDefinition {Width=GridLength.Auto});
            if(index>0) {
                var rule=new Border{Background=Ink("#EDF0F4"),Height=1,VerticalAlignment=VerticalAlignment.Top};
                Grid.SetColumnSpan(rule,3); grid.Children.Add(rule);
            }
            if(!nested) grid.Children.Add(Avatar(row.Title,index,36));
            var info=new StackPanel {VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,10,0),
                                     ToolTip=row.Title+"\n"+row.Details};
            var heading=new DockPanel();
            var pencil=new Button{Style=(Style)Root.Resources["Tool"],Width=24,Height=22,
                ToolTip="修改工作空间备注",Margin=new Thickness(4,0,0,0)};
            pencil.Content=new Path {Style=(Style)Root.Resources["Glyph"],Stroke=Ink("#838DA1"),StrokeThickness=1.35,
                Data=Geometry.Parse("M3,15 L4,11 L12,3 Q13,2 14,3 L15,4 Q16,5 15,6 L7,14 Z M10.5,4.5 L13.5,7.5")};
            pencil.Click+=(s,e)=>Rename(row);
            if(row.Linked && source is LocalBackend) {
                var connected=QuotaProfile.Exists(row);
                var manage=new Button{Style=(Style)Root.Resources["Tool"],Width=66,Height=22,FontSize=11.5,
                    Content=connected?"自动刷新":"授权刷新",Foreground=Ink(connected?"#087258":"#4561B6"),
                    ToolTip=connected?"已独立授权，打开选择器时自动刷新。点击管理授权。":"为此空间单独授权一次，之后打开选择器时自动刷新。"};
                manage.Click+=async(s,e)=>await ManageProfile(row);
                DockPanel.SetDock(manage,Dock.Right);heading.Children.Add(manage);
            }
            if(row.Stored) {
                var remove=new Button{Name="RemoveSaved",Style=(Style)Root.Resources["Tool"],Width=26,Height=24,
                    ToolTip="从本机删除账号或工作空间",Content=new Path{Style=(Style)Root.Resources["Glyph"],
                    Stroke=Ink("#818CA1"),StrokeThickness=1.35,Data=(Geometry)Root.Resources["Trash"]}};
                AutomationProperties.SetName(remove,"删除本机记录 "+row.email+" "+row.Workspace);
                remove.Click+=async(s,e)=>await RequestRemoval(row);
                DockPanel.SetDock(remove,Dock.Right);heading.Children.Add(remove);
            }
            DockPanel.SetDock(pencil,Dock.Right);heading.Children.Add(pencil);
            var title=Label(row.Title,nested?14.5:15.5,"#191E30",true);
            heading.Children.Add(title);info.Children.Add(heading);
            var detail=new DockPanel { Margin=new Thickness(0,nested?1:3,0,0) };
            var stamp=Label("",11.5,"#816035");
            stamp.Margin=new Thickness(8,0,0,0);
            DockPanel.SetDock(stamp,Dock.Right);detail.Children.Add(stamp);
            var subtitle=Label(row.Details,nested?12:13,"#6B7385");
            detail.Children.Add(subtitle);info.Children.Add(detail);
            Grid.SetColumn(info,1);grid.Children.Add(info);
            bool same=roster.Active!=null && row.GroupKey==roster.Active.GroupKey;
            var verb=row.QuotaOnly?"仅查额度":row.Pending?(row.NeedsLogin?"单独登录":"同步全部"):(same?"切换空间":"切换账号");
            var action=RowControl(row,verb);
            updateLabels[row]=()=>{
                title.Text=row.Title;
                subtitle.Text=row.Pending?(row.NeedsLogin?"需要单独授权":"待同步"):(nested?row.PlanText:row.Details);
                info.ToolTip=row.Title+"\n"+row.Details;
                AutomationProperties.SetName(pencil,"修改工作空间备注 "+row.Workspace);
                AutomationProperties.SetName(action,(row.active?"正在使用 ":row.Pending||row.QuotaOnly?verb+" ":"切换到 ")+row.Title+"，"+row.Details);
            };
            Grid.SetColumn(action,2); grid.Children.Add(action);
            if(row.Pending) {
                action.ToolTip=row.NeedsLogin?"此空间需要额外授权，请单独登录。":"同步全部后显示此空间的额度和重置时间。";
                return grid;
            }
            var pair=MeterPair(row,false,stamp);
            pair.Margin=new Thickness(0,0,0,nested?6:8);
            Grid.SetColumnSpan(pair,3);Grid.SetRow(pair,1);grid.Children.Add(pair);
            return grid;
        }
        FrameworkElement RowControl(Account row,string verb) {
            if(row.QuotaOnly) return new Border {Width=100,Height=32,ToolTip="切换到该账号后可选择此空间。",
                Child=new TextBlock {Text=verb,Foreground=Ink("#677288"),HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
            if(row.active) {
                var status=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
                status.Children.Add(new Ellipse{Width=7,Height=7,Fill=Ink("#119678"),Margin=new Thickness(0,0,8,0)});
                status.Children.Add(Label("正在使用",13,"#087258",true));
                return new Border{Name="CurrentWorkspaceBadge",Width=100,Height=32,CornerRadius=new CornerRadius(9),
                    Background=Ink("#E5F7F0"),Child=status};
            }
            var action=new Button{Style=(Style)Root.Resources["Tool"],Tag="primary",Width=100,Height=34,
                Background=Ink("#1D2233"),Foreground=Brushes.White};
            navigation.Add(action);
            AutomationProperties.SetName(action,"切换到 "+row.Title);
            var buttonContent=new StackPanel{Orientation=Orientation.Horizontal};
            buttonContent.Children.Add(new Path { Data=Geometry.Parse("M1,5 H15 L11,1 M15,11 H1 L5,15"),
                Width=16,Height=16,Stroke=Brushes.White,StrokeThickness=1.5,StrokeLineJoin=PenLineJoin.Round,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,VerticalAlignment=VerticalAlignment.Center,
                Margin=new Thickness(0,0,8,0) });
            buttonContent.Children.Add(Label(verb,13,"#FFFFFF",true));
            action.Content=buttonContent;
            action.Click+=async (s,e)=>{
                if(row.Pending) await Submit(null,!row.NeedsLogin);
                else await Submit(row);
            };
            return action;
        }
        internal void Display(Roster data) {
            bool sameSpace=roster!=null && roster.active_account_key==data.active_account_key;
            double offset=sameSpace?Viewport.VerticalOffset:0;
            roster=data;
            var current=data.Active;
            names.Apply(data);
            bool hasOthers=data.accounts.Any(a=>!a.active);
            meters.Clear();updateLabels.Clear();
            foreach(var account in data.accounts) {
                if(account.Linked) {
                    if(account.Quota!=null && account.Quota.Online) continue;
                    var sample=names.LoadUsage(account.account_key);
                    account.Quota=sample==null?new Quota():sample.Apply(account,false);
                    continue;
                }
                var local=Quota.Read(account.usage,false);
                Quota previous;
                // Session logs have no reliable workspace binding. Only reuse a verified sample for this exact key.
                if(confirmed.TryGetValue(account.account_key,out previous)) {
                    account.Quota=previous.Cached();
                } else {
                    var saved=account.Stored?names.LoadUsage(account.account_key):null;
                    var cached=saved==null?new Quota():saved.CachedQuota();
                    // Registry estimates can belong to a sibling workspace. Prefer our exact-key snapshot.
                    account.Quota=account.Multiple || local.FromLocal || (cached.HasData &&
                        (!local.HasData || !local.Updated.HasValue || cached.Updated>=local.Updated)) ? cached : local;
                }
            }
            var hero=Find<Border>("CurrentQuota");
            Find<StackPanel>("HeroInfo").Margin=new Thickness(17,current==null?32:10,17,0);
            hero.Visibility=current==null?Visibility.Collapsed:Visibility.Visible;
            var activeStamp=Find<TextBlock>("ActiveStamp");
            activeStamp.Text="";
            hero.Child=current==null?null:MeterPair(current,true,activeStamp);
            Find<TextBlock>("ActiveLabel").Text=current==null?"当前未登录":"当前工作空间";
            editSpace.Visibility=current==null?Visibility.Collapsed:Visibility.Visible;
            Find<Button>("RemoveActive").Visibility=current!=null && current.Stored?Visibility.Visible:Visibility.Collapsed;
            Find<Ellipse>("Dot").Fill=Ink(current==null?"#A3ADC8":"#75EAC1");
            identity.Text=current==null?"欢迎使用 Codex":current.Title;
            plan.Text=current==null?"添加或切换至已保存的账号":current.Details;
            if(data.SessionUnknown) {
                Find<TextBlock>("ActiveLabel").Text="当前工作空间";
                identity.Text="暂未核实当前空间";
                plan.Text="请刷新或重新登录以确认";
            }
            Find<Path>("PlanIcon").Visibility=current==null?Visibility.Collapsed:Visibility.Visible;
            plan.Margin=new Thickness(current==null?0:7,0,0,0);
            identity.ToolTip=identity.Text;plan.ToolTip=plan.Text;
            identity.MaxWidth=Math.Min(368,Width-112);
            identity.HorizontalAlignment=HorizontalAlignment.Left;
            identity.FontSize=identity.Text.Length>28?18:identity.Text.Length>23?20:22;
            identity.LineHeight=32;identity.LineStackingStrategy=LineStackingStrategy.BlockLineHeight;
            section.Text=data.accounts.Any(a=>a.Multiple)?"账号与空间":current==null?"本机账号":"其他账号";
            addSpace.Visibility=(source is LocalBackend ? data.accounts.Any(a=>a.Pending && !a.NeedsLogin) :
                data.accounts.Length>0)?Visibility.Visible:Visibility.Collapsed;
            Populate(data);
            if(!hasOthers) {
                var empty=Label(current==null?"点击「添加账号」开始登录":"当前登录下没有其他已保存的空间",14,"#697283");
                empty.TextAlignment=TextAlignment.Center;empty.Height=45;empty.Margin=new Thickness(0,19,0,0);
                Rows.Children.Add(empty);
            }
            Viewport.ScrollToVerticalOffset(offset);
            UpdateNames();
            PaintQuotas();
            clock.Start();
            Notice(!hasOthers?"添加账号将打开浏览器，请按提示完成登录。":"切换将重启 Codex，必要时会结束后台进程。请先保存工作。");
            if(data.SessionUnknown) Notice("未找到与 Codex 当前会话匹配的本机记录。请刷新或重新登录。",true);
            SetBusy(false);
        }
        internal async Task RefreshOnReturn() {
            if(!IsLoaded || busy || writing || requesting || OwnedWindows.Count>0) return;
            var provider=source as IQuotaSource;
            if(roster==null || provider==null) {await LoadList();return;}
            // Keep the current controls and their focus while the providers build a fresh snapshot.
            requesting=true;
            refresh.IsEnabled=false;
            Find<TextBlock>("QuotaStatus").Text="额度更新中…";
            pending=RefreshQuotas(null,provider);
            await pending;
        }
        static string Explain(Exception e) {
            return e is InvalidOperationException?e.Message:"操作未完成，请检查本地组件和应用状态。";
        }
        async Task LoadList(Roster verified=null) {
            SetBusy(true);Notice("正在读取本机账号…");
            try {
                var data=verified??await Task.Run(()=>source.List());
                if(IsLoaded) {
                    var provider=source as IQuotaSource;
                    requesting=provider!=null && data.accounts.Length>0;
                    Display(names.Preview(data));
                    if(requesting) pending=RefreshQuotas(data,provider);
                }
            } catch(Exception ex) {
                roster=null;Rows.Children.Clear();navigation.Clear();updateLabels.Clear();identity.Text="暂时无法读取账号";plan.Text="请刷新重试";
                meters.Clear();requesting=false;
                Find<Border>("CurrentQuota").Visibility=Visibility.Collapsed;
                Find<TextBlock>("ActiveStamp").Text="";Find<TextBlock>("QuotaStatus").Text="";
                Find<StackPanel>("HeroInfo").Margin=new Thickness(17,32,17,0);
                Find<TextBlock>("ActiveLabel").Text="账号状态未知";
                editSpace.Visibility=Find<Button>("RemoveActive").Visibility=Visibility.Collapsed;
                Find<Path>("PlanIcon").Visibility=Visibility.Collapsed;
                identity.ToolTip=null;plan.ToolTip=null;Find<Ellipse>("Dot").Fill=Ink("#A3ADC8");
                SetBusy(false);Notice(Explain(ex),true);
            }
        }
        async Task ManageProfile(Account row) {
            if(busy || roster==null || !roster.accounts.Contains(row) || !row.Linked) return;
            bool exists=QuotaProfile.Exists(row);
            string prompt=row.email+"  ·  "+row.Workspace+"\n\n";
            prompt+=exists?"已启用独立额度查询。选择「是」重新授权，「否」退出此空间的独立登录，「取消」保留现状。":
                "请在浏览器中登录此账号并选择该空间。Codex 将独立保存这次登录，以后打开选择器时自动查询额度。";
            prompt+="\n\n不会切换或重启当前 Codex。";
            writing=true;
            SetBusy(true);
            string error=null;
            bool disconnect=false;
            try {
                var choice=MessageBox.Show(this,prompt,"自动刷新额度",exists?MessageBoxButton.YesNoCancel:MessageBoxButton.OKCancel,
                    MessageBoxImage.Information,MessageBoxResult.Cancel);
                if(choice==MessageBoxResult.Cancel) return;
                disconnect=choice==MessageBoxResult.No;
                if(!pending.IsCompleted) await pending;
                if(disconnect) {
                    Notice("正在退出独立登录…");
                    await Task.Run(()=>QuotaProfile.Disconnect(row));
                } else {
                    Notice("请在浏览器中授权 "+row.Workspace+"，当前空间保持不变。");
                    await Task.Run(()=>names.SaveUsage(row.account_key,QuotaProfile.Authorize(row)));
                }
            } catch(Exception ex) {error=Explain(ex);}
            finally {writing=false;SetBusy(false);}
            await LoadList();
            if(error!=null) Notice(error,true);
            else Notice(disconnect?"已退出独立登录。":"已授权，以后打开选择器时会自动刷新。",false,true);
        }
        async Task Submit(Account target,bool syncOnly=false) {
            if(busy || roster==null || (target!=null && !roster.accounts.Contains(target))) return;
            if(syncOnly && roster.Active==null) return;
            string prompt=syncOnly?
                "将进入当前账号下可直接访问且未单独保存的空间，更新额度后返回原空间。已移除或需额外授权的空间会跳过。":
                "请在浏览器中登录。将同步此账号可直接访问的空间，包括之前手动删除的空间，完成后回到授权时选择的空间。";
            if(target==null && MessageBox.Show(this,prompt+"\n\n将退出 Codex，必要时会结束后台进程。请先保存工作。",
                syncOnly?"同步全部工作空间":"添加账号",MessageBoxButton.OKCancel,MessageBoxImage.Information,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
            var before=roster.accounts.Where(a=>!a.Pending).Select(a=>a.account_key).ToArray();
            var key=roster.active_account_key; writing=true;SetBusy(true);
            var started=System.Diagnostics.Stopwatch.StartNew();
            var workflow=new Workflow(source,names);
            string error=null;
            string phase="停止后台查询";
            long since=0;
            var timings=new System.Collections.Generic.List<string>();
            Action<string> progress=text=>{
                long now=started.ElapsedMilliseconds;
                if(now>since) timings.Add(phase+"  "+(now-since)+" ms");
                since=now;
                phase=text.TrimEnd('…');
                Notice(text);
            };
            try {
                if(!pending.IsCompleted) {
                    if(target!=null && refreshCancellation!=null) {
                        Notice("正在停止后台查询…");
                        refreshCancellation.Cancel();
                    } else Notice("正在完成额度查询，请稍候…");
                    await pending;
                }
                await Task.Run(()=>workflow.Run(target,key,text=>Dispatcher.Invoke(new Action(()=>progress(text))),syncOnly));
            } catch(Exception e) {error=Explain(e);}
            finally {writing=false;}
            var failedPhase=phase;
            if(target!=null) progress("正在更新列表…");
            await LoadList(workflow.Verified);
            // A startup probe can fail after the switch has already been committed.
            // Trust only a fresh, exact workspace match, never the previous UI or quota.
            bool matches=workflow.MatchesTarget(roster,target);
            if(error!=null && matches && workflow.CheckingStartup)
                Notice("已切换到目标空间。如 Codex 未自动启动，请手动打开。");
            else if(error!=null && matches && workflow.CheckingLogin)
                Notice("已切换并重新核实当前空间，本次未保存登录快照。");
            else if(error!=null) Notice(target==null?error:failedPhase+" · "+error,true);
            else if(roster!=null && target!=null && roster.active_account_key!=target.account_key)
                Notice("当前账号与目标不一致，请检查其他切换工具。",true);
            else if(roster!=null) {
                bool added=target==null && roster.Active!=null && !before.Contains(roster.active_account_key);
                if(workflow.Summary!=null) Notice(workflow.Summary);
                else Notice(target==null?LoginResult(before,roster.Active,false):"切换完成，Codex 已重启。用时 "+started.Elapsed.TotalSeconds.ToString("0.0")+" 秒",false,added || target!=null);
            }
            if(target!=null) {
                timings.Add(phase+"  "+(started.ElapsedMilliseconds-since)+" ms");
                Find<Grid>("TitleBar").ToolTip="上次切换耗时\n"+String.Join("\n",timings);
            }
        }
    }

    static class Program {
        internal const string ProductName="CodexShift";
        static bool PickerTitle(string title) {
            return title==ProductName || title=="Codex 账号切换";
        }
        [DllImport("user32.dll",EntryPoint="AllowSetForegroundWindow")]
        internal static extern bool GrantFocus(int processId);
        internal static void Present(Window window) {
            if(window.WindowState==WindowState.Minimized) window.WindowState=WindowState.Normal;
            var target=window.OwnedWindows.OfType<Window>().LastOrDefault(w=>w.IsVisible)??window;
            target.Activate();
            target.Topmost=true;
            target.Topmost=false;
            target.Focus();
        }
        static void NotifyFirst(EventWaitHandle show) {
            using(var self=System.Diagnostics.Process.GetCurrentProcess()) {
                foreach(var p in System.Diagnostics.Process.GetProcessesByName(self.ProcessName)) {
                    using(p) {
                        try {
                            if(p.Id!=self.Id && p.SessionId==self.SessionId && PickerTitle(p.MainWindowTitle) &&
                               String.Equals(p.MainModule.FileName,self.MainModule.FileName,StringComparison.OrdinalIgnoreCase))
                                GrantFocus(p.Id);
                        } catch(InvalidOperationException) {} catch(System.ComponentModel.Win32Exception) {}
                    }
                }
            }
            show.Set();
        }
        internal static bool OtherPicker(string current,string candidate,string title) {
            return PickerTitle(title) && !String.Equals(current,candidate,StringComparison.OrdinalIgnoreCase);
        }
#if PACKAGED
        // All releases share a mutex. Otherwise starting an installed update can silently
        // forward both the desktop shortcut and --from-menu to the obsolete portable build.
        static bool CheckPreviousVersion() {
            string legacy=System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                @".codex-tools\desktop\Switcher.exe");
            bool accepted=false,oldMenu=false;
            using(var self=System.Diagnostics.Process.GetCurrentProcess()) {
                var others=System.Diagnostics.Process.GetProcessesByName(self.ProcessName);
                try {
                    foreach(var p in others) {
                        try {
                            if(p.Id==self.Id || p.SessionId!=self.SessionId || p.HasExited) continue;
                            string path=p.MainModule.FileName;
                            if(String.Equals(path,self.MainModule.FileName,StringComparison.OrdinalIgnoreCase)) continue;
                            if(!OtherPicker(self.MainModule.FileName,path,p.MainWindowTitle)) {
                                if(String.Equals(path,legacy,StringComparison.OrdinalIgnoreCase)) oldMenu=true;
                                continue;
                            }
                            if(!accepted && !ConfirmUpdate()) return false;
                            accepted=true;
                            // WM_CLOSE allows the other picker to refuse while writing.
                            if(!p.HasExited && (!p.CloseMainWindow() || !p.WaitForExit(2500))) {
                                MessageBox.Show("旧版仍在运行，请等操作完成并关闭旧窗口后再打开新版。",ProductName);
                                return false;
                            }
                        } catch(InvalidOperationException) {} catch(System.ComponentModel.Win32Exception) {}
                    }
                } finally {foreach(var p in others) p.Dispose();}
            }
            if(oldMenu && QuickButton.Running) {
                if(!accepted && !ConfirmUpdate()) return false;
                QuickButton.Stop();
                for(int i=0;i<40 && QuickButton.Running;i++) Thread.Sleep(50);
                if(QuickButton.Running) {
                    MessageBox.Show("旧版菜单入口仍在运行，请右键关闭后，在新版中重新开启。",ProductName);
                } else {
                    try {
                        QuickButton.Start();
                        for(int i=0;i<40 && !QuickButton.Running;i++) Thread.Sleep(50);
                    } catch(System.ComponentModel.Win32Exception) {}
                    if(!QuickButton.Running)
                        MessageBox.Show("请在新版窗口中重新开启菜单入口。",ProductName);
                }
            }
            return true;
        }
        static bool ConfirmUpdate() {
            return MessageBox.Show("检测到另一个版本的账号切换器。是否关闭旧版并改用安装版？\n\n若旧版菜单入口已开启，将由新版接管。Codex 会保持运行，登录不变。",
                ProductName,MessageBoxButton.YesNo,MessageBoxImage.Question)==MessageBoxResult.Yes;
        }
#endif
        [STAThread] public static void Main(string[] args) {
            if(args.Length==1 && args[0]=="--quick") {QuickButton.Run();return;}
            if(args.Length==1 && args[0]=="--close-quick") {QuickButton.Stop();return;}
#if PACKAGED
            if(String.IsNullOrEmpty(CodexSessions.Locate())) {
                var open=MessageBox.Show("需要安装或更新 Microsoft Store 版 Codex 才能切换账号。完成后请重新打开切换器。\n\n现在打开 Microsoft Store 吗？",
                    ProductName,MessageBoxButton.YesNo,MessageBoxImage.Information);
                if(open==MessageBoxResult.Yes) {
                    try {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                            "ms-windows-store://pdp/?PFN="+LocalBackend.Family){UseShellExecute=true});
                    } catch(System.ComponentModel.Win32Exception) {
                        MessageBox.Show("请打开 Microsoft Store，安装或更新 OpenAI 的 Codex 桌面应用。",ProductName);
                    }
                }
                return;
            }
            if(!CheckPreviousVersion()) return;
#endif
            RunPicker(new LocalBackend(),args.Length==1 && args[0]=="--from-menu");
        }
        internal static void RunPicker(IBackend backend,bool fromMenu) {
            var scope=backend is LocalBackend?"":".Fixture";
            bool first;
            using(var show=new EventWaitHandle(false,EventResetMode.AutoReset,@"Local\CodexAccountSwitcher.Show.1"+scope))
            using(var guard=new Mutex(true,@"Local\CodexAccountSwitcher.Desktop.1"+scope,out first)) {
                if(!first) {NotifyFirst(show);return;}
                var app=new Application();
                var window=new Desktop(backend);
                if(fromMenu) window.ContentRendered+=(s,e)=>Present(window);
                var signal=ThreadPool.RegisterWaitForSingleObject(show,(o,t)=>{
                    window.Dispatcher.BeginInvoke(new Action(async ()=>{
                        if(!window.IsLoaded) return;
                        Present(window);
                        if(backend is LocalBackend) await window.RefreshOnReturn();
                    }));
                },null,Timeout.Infinite,false);
                try {app.Run(window);}
                finally {signal.Unregister(null);}
            }
        }
    }
}
