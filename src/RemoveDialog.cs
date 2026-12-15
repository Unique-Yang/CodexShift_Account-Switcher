using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Switcher {
    internal sealed partial class Desktop {
        Removal ConfirmRemoval(Account row) {
            var group=Removal.Group(roster,row);
            var single=new Removal(roster,row,false);
            var all=new Removal(roster,row,true);
            var chosen=single;
            var dialog=new Window{Owner=this,Title="删除本机记录",WindowStartupLocation=WindowStartupLocation.CenterOwner,
                ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,SizeToContent=SizeToContent.Height,
                Width=Math.Min(430,Width),Background=Brushes.White,FontFamily=FontFamily};
            var panel=new StackPanel{Margin=new Thickness(24,20,24,22)};
            dialog.Content=new Border{Child=panel,Background=Brushes.White};
            var title=Label("",18,"#1D2233",true);
            panel.Children.Add(title);
            var email=Label(String.IsNullOrWhiteSpace(row.email)?row.Title:row.email,14,"#252E42",true);
            email.Margin=new Thickness(0,16,0,6);
            email.TextWrapping=TextWrapping.Wrap;
            panel.Children.Add(email);
            var spaces=Label("",13,"#45516B");
            spaces.TextWrapping=TextWrapping.Wrap;spaces.LineHeight=22;
            var list=new ScrollViewer{MaxHeight=Math.Min(115,SystemParameters.WorkArea.Height*0.22),
                VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=spaces};
            panel.Children.Add(new Border{Background=Ink("#F4F6FA"),CornerRadius=new CornerRadius(8),Child=list,Padding=new Thickness(12,8,12,8)});
            var selectAll=new CheckBox{Name="EntireAccount",FontSize=13,Foreground=Ink("#26334A"),VerticalContentAlignment=VerticalAlignment.Center,
                Content="删除此账号在本机保存的全部 "+group.Length+" 个空间",Margin=new Thickness(0,13,0,0),
                Visibility=group.Length>1?Visibility.Visible:Visibility.Collapsed};
            panel.Children.Add(selectAll);
            var note=Label("仅删除本机登录记录和备注，不影响线上账号及团队。",13,"#636E83");
            note.TextWrapping=TextWrapping.Wrap;note.LineHeight=21;note.Margin=new Thickness(0,14,0,0);panel.Children.Add(note);
            var warning=Label("",13,"#A13E33");
            warning.TextWrapping=TextWrapping.Wrap;warning.LineHeight=21;warning.Margin=new Thickness(0,7,0,0);
            panel.Children.Add(warning);
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,
                Margin=new Thickness(0,20,0,0)};
            var cancel=new Button{Name="CancelRemoval",Content="取消",Width=76,Height=34,Style=(Style)Root.Resources["Tool"],
                BorderBrush=Ink("#DFE3EB"),IsCancel=true,IsDefault=true,FontSize=13};
            var confirm=new Button{Name="ConfirmRemoval",Style=(Style)Root.Resources["Tool"],Width=114,Height=34,FontSize=13,
                Background=Ink("#BD3940"),Foreground=Brushes.White,Tag="danger",Margin=new Thickness(9,0,0,0)};
            Action update=()=>{
                bool entire=selectAll.IsChecked==true;
                chosen=entire?all:single;
                title.Text=entire || group.Length==1?"从本机删除账号？":"从本机删除工作空间？";
                spaces.Text=String.Join("\n",(entire?group:new[]{row}).Select(a=>a.Workspace+"  ·  "+a.PlanText+(a.active?"  ·  使用中":"")));
                warning.Visibility=chosen.IncludesCurrent?Visibility.Visible:Visibility.Collapsed;
                warning.Text=(chosen.Last?"删除最后一个账号将退出本机登录。":"删除当前空间后将切换到其他账号或空间。")+
                    "\n请先保存工作。Codex 将重启，后台任务可能中断。";
                confirm.Content=entire?"删除 "+group.Length+" 个空间":group.Length>1?"删除此空间":"删除账号";
            };
            selectAll.Checked+=(s,e)=>update();selectAll.Unchecked+=(s,e)=>update();update();
            cancel.Click+=(s,e)=>dialog.DialogResult=false;
            confirm.Click+=(s,e)=>dialog.DialogResult=true;
            buttons.Children.Add(cancel);buttons.Children.Add(confirm);panel.Children.Add(buttons);
            dialog.Loaded+=(s,e)=>cancel.Focus();
            return dialog.ShowDialog()==true?chosen:null;
        }

        internal async Task RequestRemoval(Account row) {
            if(busy || roster==null || row==null || !row.Stored || !roster.accounts.Contains(row)) return;
            Removal choice;
            try {choice=ConfirmRemoval(row);}
            catch(Exception e) { Notice(Explain(e),true);return; }
            if(choice==null) return;
            writing=true;SetBusy(true);
            string error=null;
            try {
                if(!pending.IsCompleted) { Notice("正在等待额度查询结束…");await pending; }
                await Task.Run(()=>choice.Run(source,t=>Dispatcher.Invoke(new Action(()=>Notice(t)))));
            } catch(Exception e) {error=Explain(e);}
            finally {writing=false;}
            if(choice.Verified) {
                foreach(var key in choice.Keys) {
                    confirmed.Remove(key);
                    try {names.Skip(key,true);names.Forget(key);}
                    catch(Exception) {error="记录已删除，但未能保存同步偏好或清除备注，请检查本机目录权限。";}
                }
            }
            await LoadList();
            if(roster==null) return;
            if(error!=null) Notice(error,true);
            else if(roster.accounts.Any(a=>a.Stored && choice.Keys.Contains(a.account_key)))
                Notice("仍检测到已删除的登录记录，请核对 Codex 登录状态。",true);
            else Notice(choice.Last?"已删除最后一个本机账号。可点击「添加账号」重新登录。":
                "已删除 "+choice.Count+" 条本机登录记录。"+(choice.IncludesCurrent?"请核对上方的当前工作空间。":"可用「添加账号」重新登录。"),false,true);
        }
    }
}
