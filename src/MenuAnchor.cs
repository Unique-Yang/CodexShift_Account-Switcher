using System;
using Rect=System.Windows.Rect;
using System.Windows.Automation;

namespace Switcher {
    // Read only the geometry of the visible account menu. Never invoke or focus a host control.
    internal static class MenuAnchor {
        static Condition Named(params string[] labels) {
            return new OrCondition(Array.ConvertAll(labels,s=>(Condition)new PropertyCondition(
                AutomationElement.NameProperty,s,PropertyConditionFlags.IgnoreCase)));
        }
        static readonly Condition Logout=Named("退出登录","退出登錄","登出","Log out","Sign out","Logout");
        static readonly Condition Help=Named("帮助","說明","Help");
        static readonly Condition Visible=new PropertyCondition(AutomationElement.IsOffscreenProperty,false);
        static readonly Condition LogoutItem=new AndCondition(Logout,Visible,new OrCondition(
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.MenuItem),
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Button),
            new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Text)));

        internal static Rect Locate(IntPtr hwnd,double scale) {
            try {
                var root=AutomationElement.FromHandle(hwnd);
                if(root==null) return Rect.Empty;
                var item=root.FindFirst(TreeScope.Descendants,LogoutItem);
                if(item==null) return Rect.Empty;
                var row=item.Current.BoundingRectangle;
                if(row.IsEmpty || row.Height<9*scale || row.Height>76*scale) return Rect.Empty;
                var parent=TreeWalker.ControlViewWalker.GetParent(item);
                for(int i=0;i<6 && parent!=null;i++) {
                    var bounds=parent.Current.BoundingRectangle;
                    if(bounds.Width>590*scale || bounds.Height>1200*scale) break;
                    if(bounds.Width>=132*scale && bounds.Height>row.Height+10*scale) {
                        var menu=parent.Current.ControlType==ControlType.Menu;
                        if(!menu) {
                            var help=parent.FindFirst(TreeScope.Descendants,new AndCondition(Help,Visible));
                            if(help!=null) {
                                var above=help.Current.BoundingRectangle;
                                menu=!above.IsEmpty && above.Top<row.Top && row.Top-above.Bottom<70*scale;
                            }
                        }
                        if(menu) return new Rect(Math.Min(row.Left,bounds.Left),row.Top,
                            Math.Max(row.Right,bounds.Right)-Math.Min(row.Left,bounds.Left),row.Height);
                    }
                    parent=TreeWalker.ControlViewWalker.GetParent(parent);
                }
            } catch(ElementNotAvailableException) {} catch(InvalidOperationException) {}
              catch(System.Runtime.InteropServices.COMException) {} catch(ArgumentException) {}
            return Rect.Empty;
        }
    }
}
