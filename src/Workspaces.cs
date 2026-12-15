using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace Switcher {
    internal sealed partial class WorkspaceNames {
        readonly string directory;
        readonly Dictionary<string,string> names=new Dictionary<string,string>();
        readonly HashSet<string> skipped=new HashSet<string>();
        public WorkspaceNames(string path) { directory=path; }

        // Filenames do not contain an email or a workspace ID.
        internal static string Digest(string key) {
            using(var hash=SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-","");
        }
        string FilePath(string key) { return Path.Combine(directory,Digest(key)+".txt"); }
        public bool Skipped(string key) {
            return directory==null ? skipped.Contains(key) : File.Exists(Path.Combine(directory,Digest(key)+".skip"));
        }
        public void Skip(string key,bool value) {
            if(directory==null) {
                if(value) skipped.Add(key); else skipped.Remove(key);
                return;
            }
            var path=Path.Combine(directory,Digest(key)+".skip");
            if(value) {
                Directory.CreateDirectory(directory);
                File.WriteAllBytes(path,new byte[0]);
            } else if(File.Exists(path)) File.Delete(path);
        }
        public void Forget(string key) {
            names.Remove(key);
            if(directory!=null && File.Exists(FilePath(key))) File.Delete(FilePath(key));
            if(directory!=null && File.Exists(UsagePath(key))) File.Delete(UsagePath(key));
        }
        public string Read(string key) {
            string value;
            if(names.TryGetValue(key,out value)) return value;
            value="";
            if(directory!=null) {
                try {
                    var file=FilePath(key);
                    if(File.Exists(file) && new FileInfo(file).Length<=256)
                        value=File.ReadAllText(file,Encoding.UTF8).Trim();
                } catch(IOException) {} catch(UnauthorizedAccessException) {}
            }
            names[key]=value;
            return value;
        }
        public void Save(string key,string value) {
            value=value.Trim();
            if(value.Length>36 || value.Any(Char.IsControl)) throw new ArgumentException("名称不符合要求。");
            if(directory!=null) {
                Directory.CreateDirectory(directory);
                File.WriteAllText(FilePath(key),value,new UTF8Encoding(false));
            }
            names[key]=value;
        }
        string BaseName(Account a) {
            var note=Read(a.account_key);
            if(note!="") return note;
            if(!String.IsNullOrWhiteSpace(a.alias)) return a.alias.Trim();
            if(!String.IsNullOrWhiteSpace(a.NativeName)) return a.NativeName.Trim();
            if(!String.IsNullOrWhiteSpace(a.account_name)) return a.account_name.Trim();
            switch((a.plan??"").ToLowerInvariant()) {
                case "free": case "plus": case "pro": case "go": return "个人空间";
                default: return "工作空间";
            }
        }
        public void Apply(Roster roster) {
            foreach(var group in roster.accounts.GroupBy(a=>a.GroupKey)) {
                bool multiple=group.Count()>1;
                foreach(var a in group) {
                    a.Multiple=multiple;
                    a.Workspace=BaseName(a);
                }
                if(!multiple) continue;
                foreach(var rows in group.GroupBy(a=>a.Workspace,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()>1)) {
                    var ids=rows.ToDictionary(a=>a,a=>Digest(a.account_key));
                    int length=4;
                    while(length<64 && ids.Values.Select(v=>v.Substring(0,length)).Distinct().Count()<ids.Count) length++;
                    foreach(var row in rows) row.Workspace=ids[row].Substring(0,length)+" · "+row.Workspace;
                }
            }
        }
    }

    internal sealed partial class Desktop {
        readonly Dictionary<string,Quota> confirmed=new Dictionary<string,Quota>(StringComparer.Ordinal);
        readonly Dictionary<Account,Action> updateLabels=new Dictionary<Account,Action>();
        readonly WorkspaceNames names;
        readonly Button addSpace,editSpace;
        void UpdateNames() {
            names.Apply(roster);
            var current=roster.Active;
            if(current!=null) {
                identity.Text=current.Title;
                identity.ToolTip=current.Title+"\n"+current.Details;
                identity.FontSize=identity.Text.Length>28?18:identity.Text.Length>23?20:22;
                plan.Text=current.Details;
                plan.ToolTip=current.Details;
                editSpace.ToolTip="修改工作空间备注 · "+current.Workspace;
            }
            foreach(var update in updateLabels.Values) update();
        }
        void Rename(Account row) {
            if(busy || row==null) return;
            var dialog=new Window { Owner=this,Title="工作空间备注",WindowStartupLocation=WindowStartupLocation.CenterOwner,
                ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,SizeToContent=SizeToContent.Height,Width=392,
                Background=Brushes.White,FontFamily=FontFamily };
            var panel=new StackPanel{Margin=new Thickness(24,20,24,22)};
            dialog.Content=panel;
            var title=Label(row.email??row.Title,15,"#1D2233",true);
            title.ToolTip=row.email;
            panel.Children.Add(title);
            var caption=Label(row.PlanText+"  ·  "+row.Workspace,13,"#677288");
            caption.Margin=new Thickness(0,5,0,15);
            panel.Children.Add(caption);
            var box=new TextBox{Text=names.Read(row.account_key),MaxLength=36,Padding=new Thickness(10,8,10,8),
                FontSize=14,BorderBrush=Ink("#BFC8D7"),Foreground=Ink("#1D2233")};
            AutomationProperties.SetName(box,"工作空间备注");
            panel.Children.Add(box);
            var hint=Label("仅保存在这台电脑上。留空可恢复默认名称。",12,"#616A80");
            hint.Margin=new Thickness(0,9,0,20);panel.Children.Add(hint);
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
            var cancel=new Button{Content="取消",Style=(Style)Root.Resources["Tool"],Width=68,IsCancel=true};
            var save=new Button{Content="保存",Style=(Style)Root.Resources["Tool"],Width=76,IsDefault=true,
                Background=Ink("#1D2233"),Foreground=Brushes.White,Tag="primary",Margin=new Thickness(9,0,0,0)};
            save.Click+=(s,e)=>{
                try { names.Save(row.account_key,box.Text);dialog.DialogResult=true; }
                catch(Exception) {hint.Text="备注保存失败，请检查名称或本机目录权限。";hint.Foreground=Ink("#AC4130");}
            };
            buttons.Children.Add(cancel);buttons.Children.Add(save);panel.Children.Add(buttons);
            dialog.Loaded+=(s,e)=>{box.Focus();box.SelectAll();};
            if(dialog.ShowDialog()==true) UpdateNames();
        }
        internal static string LoginResult(IEnumerable<string> before, Account current,bool workspace) {
            if(current==null) return "登录已结束，未识别到当前工作空间，请刷新。";
            if(before.Contains(current.account_key)) return "已登录现有工作空间，未新增记录。请在授权时选择其他空间。";
            return workspace?"已添加工作空间，额度将单独显示。":"登录成功，已添加新记录。";
        }
    }
}
