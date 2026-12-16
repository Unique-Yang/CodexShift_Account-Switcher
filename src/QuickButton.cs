using System;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Switcher {
    // Keep the user's opt-out separate from the lifetime of the helper process.
    internal sealed class MenuEntry {
        internal static readonly MenuEntry Local=new MenuEntry(System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"CodexAccountSwitcher"),
            ()=>QuickButton.Running,QuickButton.Start,QuickButton.Stop);
        readonly string disabledFile;
        readonly Func<bool> running;
        readonly Action start,stop;
        internal MenuEntry(string folder,Func<bool> running,Action start,Action stop) {
            disabledFile=System.IO.Path.Combine(folder,"Menu.disabled");
            this.running=running;this.start=start;this.stop=stop;
        }
        internal bool Enabled {get{return !System.IO.File.Exists(disabledFile);}}
        internal bool Running {get{return running();}}
        internal void Remember(bool enabled) {
            if(enabled==Enabled) return;
            if(enabled) System.IO.File.Delete(disabledFile);
            else {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(disabledFile));
                using(System.IO.File.Create(disabledFile)) {}
            }
        }
        internal async System.Threading.Tasks.Task<bool> Apply(bool enabled) {
            if(Running!=enabled) {
                if(enabled) start();else stop();
                for(int i=0;i<30 && Running!=enabled;i++)
                    await System.Threading.Tasks.Task.Delay(100);
            }
            return Running==enabled;
        }
    }

    // An independent window. Only shown beside a verified, visible account menu.
    internal sealed class QuickButton : Window {
        const string ExitName=@"Local\CodexAccountSwitcher.CloseQuick.1";
        const int W=92,H=34;
        readonly DispatcherTimer timer=new DispatcherTimer();
        readonly ContextMenu menu=new ContextMenu();
        readonly IntPtr handle;
        IntPtr checkedWindow;
        int checkedPid;
        bool matches;
        bool checking;
        DateTime nextCheck;
        [StructLayout(LayoutKind.Sequential)] struct Bounds {public int left,top,right,bottom;}
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr previous,int x,int y,int w,int height,uint flags);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h,int key,out Bounds value,int size);
        static Brush Ink(string hex) {return (Brush)new BrushConverter().ConvertFromString(hex);}

        internal static Border MakeButton() {
            var content=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center,
                VerticalAlignment=VerticalAlignment.Center};
            content.Children.Add(new System.Windows.Shapes.Path{
                Data=Geometry.Parse("M1,5 H15 L11,1 M15,11 H1 L5,15"),Width=16,Height=16,
                Stroke=Ink("#8AE9DA"),StrokeThickness=1.6,StrokeLineJoin=PenLineJoin.Round,VerticalAlignment=VerticalAlignment.Center,
                StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round});
            content.Children.Add(new TextBlock{Text="切换账号",FontSize=12.5,FontWeight=FontWeights.SemiBold,
                FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI"),Foreground=Brushes.White,
                Margin=new Thickness(7,0,0,0),VerticalAlignment=VerticalAlignment.Center});
            var face=new Border{Width=W,Height=H,CornerRadius=new CornerRadius(10),Background=Ink("#20283E"),
                BorderBrush=Ink("#455068"),BorderThickness=new Thickness(1),Child=content,
                Cursor=System.Windows.Input.Cursors.Hand,ToolTip="打开 CodexShift  ·  右键关闭菜单入口"};
            face.MouseEnter+=(s,e)=>face.Background=Ink("#354363");
            face.MouseLeave+=(s,e)=>face.Background=Ink("#20283E");
            return face;
        }
        internal static Rect Position(Rect host,Rect row,double scale) {
            if(row.IsEmpty || scale<=0 || !host.IntersectsWith(row)) return Rect.Empty;
            double x=row.Right+5*scale;
            if(x+W*scale>host.Right) x=row.Left-(W+5)*scale;
            var pos=new Rect(Math.Round(x),Math.Round(row.Top+(row.Height-H*scale)/2),
                Math.Round(W*scale),Math.Round(H*scale));
            return host.Contains(pos) && !pos.IntersectsWith(row) ? pos : Rect.Empty;
        }
        internal static bool Running {
            get {
                EventWaitHandle signal;
                if(!EventWaitHandle.TryOpenExisting(ExitName,out signal)) return false;
                signal.Dispose();return true;
            }
        }
        internal static void Start() {
            using(var p=Process.Start(new ProcessStartInfo(System.Reflection.Assembly.GetExecutingAssembly().Location,"--quick"){
                UseShellExecute=false,WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory})) {}
        }
        internal QuickButton(bool watchHost=true) {
            Title=Program.ProductName+" 快捷换号";
            ShowInTaskbar=false;ShowActivated=false;Topmost=true;
            WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
            AllowsTransparency=true;Background=Brushes.Transparent;
            Width=W;Height=H;WindowStartupLocation=WindowStartupLocation.Manual;
            var face=MakeButton();
            var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetValue(ContentPresenter.ContentSourceProperty,"Content");
            var button=new Button{Content=face,ClickMode=ClickMode.Press,Focusable=false,Padding=new Thickness(0),
                BorderThickness=new Thickness(0),Background=Brushes.Transparent,Cursor=System.Windows.Input.Cursors.Hand,
                Template=new ControlTemplate(typeof(Button)){VisualTree=presenter}};
            System.Windows.Automation.AutomationProperties.SetName(button,"切换账号");
            Content=button;
            AddItem("关闭菜单入口",()=>{
                try {if(watchHost) MenuEntry.Local.Remember(false);}
                catch(Exception) {MessageBox.Show("无法保存设置，本次关闭后下次可能自动开启。",Program.ProductName);}
                Close();
            });
            button.ContextMenu=menu;
            button.Click+=(s,e)=>OpenPicker();
            handle=new WindowInteropHelper(this).EnsureHandle();
            HwndSource.FromHwnd(handle).AddHook(NoActivate);
            timer.Interval=TimeSpan.FromMilliseconds(300);
            timer.Tick+=(s,e)=>RefreshTarget();
            Closed+=(s,e)=>timer.Stop();
            if(watchHost) timer.Start();
        }
        bool launching;
        async void OpenPicker() {
            // The host menu can lose focus between pointer-down and pointer-up.
            if(launching || !IsVisible) return;
            launching=true;
            try {
                Activate();
                using(var child=Process.Start(new ProcessStartInfo(
                    System.Reflection.Assembly.GetExecutingAssembly().Location,"--from-menu"){
                        UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory,
                        WindowStyle=ProcessWindowStyle.Normal})) {
                    if(child==null) throw new InvalidOperationException();
                    Program.GrantFocus(child.Id);
                    Conceal();
                    var failed=await System.Threading.Tasks.Task.Run(()=>child.WaitForExit(1000) && child.ExitCode!=0);
                    if(failed) throw new InvalidOperationException();
                }
            } catch(Exception) {
                MessageBox.Show("无法打开账号选择器，请检查安装目录。",Program.ProductName);
            } finally {launching=false;}
        }
        static IntPtr NoActivate(IntPtr wnd,int message,IntPtr w,IntPtr l,ref bool handled) {
            if(message==0x21) {handled=true;return new IntPtr(3);} // WM_MOUSEACTIVATE: MA_NOACTIVATE
            return IntPtr.Zero;
        }
        void AddItem(string caption,Action action) {
            var item=new MenuItem{Header=caption};
            item.Click+=(s,e)=>action();
            menu.Items.Add(item);
        }
        Rect previous=Rect.Empty;
        Rect Host(IntPtr h) {
            if(h==IntPtr.Zero || h==handle || IsIconic(h)) return Rect.Empty;
            int pid;
            if(GetWindowThreadProcessId(h,out pid)==0) return Rect.Empty;
            if(h!=checkedWindow || checkedPid!=pid || DateTime.UtcNow>=nextCheck) {
                checkedWindow=h;checkedPid=pid;matches=DesktopExit.IsDesktopWindow(pid);
                nextCheck=DateTime.UtcNow.AddSeconds(5);
            }
            if(!matches) return Rect.Empty;
            Bounds b;
            if(DwmGetWindowAttribute(h,9,out b,16)!=0 || b.right<=b.left || b.bottom<=b.top) return Rect.Empty;
            return new Rect(b.left,b.top,b.right-b.left,b.bottom-b.top);
        }
        void Conceal() {
            if(IsVisible) Hide();
            previous=Rect.Empty;
        }
        async void RefreshTarget() {
            if(menu.IsOpen || launching) return;
            var h=GetForegroundWindow();
            var host=Host(h);
            if(host.IsEmpty || host!=lastHost) Conceal();
            lastHost=host;
            if(host.IsEmpty || checking) return;
            checking=true;
            try {
                double scale=GetDpiForWindow(h)/96.0;
                var row=await System.Threading.Tasks.Task.Run(()=>MenuAnchor.Locate(h,scale));
                if(!timer.IsEnabled || menu.IsOpen || launching) return;
                if(h!=GetForegroundWindow() || Host(h)!=host) {Conceal();return;}
                var next=Position(host,row,scale);
                if(next.IsEmpty) {Conceal();return;}
                if(!IsVisible) {
                    SetWindowPos(handle,IntPtr.Zero,(int)next.X,(int)next.Y,(int)next.Width,(int)next.Height,0x14);
                    Show();
                }
                if(previous!=next) {
                    SetWindowPos(handle,IntPtr.Zero,(int)next.X,(int)next.Y,(int)next.Width,(int)next.Height,0x14);
                    previous=next;
                }
            } catch(Exception) {Conceal();}
            finally {checking=false;}
        }
        Rect lastHost=Rect.Empty;
        internal static void Stop() {
            EventWaitHandle signal;
            if(EventWaitHandle.TryOpenExisting(ExitName,out signal)) using(signal) signal.Set();
        }
        internal static void Run() {
            bool first;
            using(var mutex=new Mutex(true,@"Local\CodexAccountSwitcher.Quick.1",out first)) {
                if(!first || !MenuEntry.Local.Enabled) return;
                using(var exit=new EventWaitHandle(false,EventResetMode.AutoReset,ExitName)) {
                    var app=new Application();
                    var button=new QuickButton();
                    var signal=ThreadPool.RegisterWaitForSingleObject(exit,(o,t)=>
                        button.Dispatcher.BeginInvoke(new Action(button.Close)),null,Timeout.Infinite,true);
                    try {app.Run();}
                    finally {signal.Unregister(null);}
                }
            }
        }
    }
}
