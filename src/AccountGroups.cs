using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Switcher {
    internal sealed partial class Desktop {
        // Store only deliberate choices so a newly active login opens by default.
        readonly Dictionary<string,bool> expanded=new Dictionary<string,bool>(StringComparer.Ordinal);
        readonly List<Button> navigation=new List<Button>();
        internal Button[] GroupHeaders {get{return navigation.Where(b=>b.Name=="GroupHeader").ToArray();}}
        internal Button[] Actions {get{return navigation.Where(b=>b.Name!="GroupHeader" && b.IsVisible).ToArray();}}

        static Border Avatar(string name,int index,int size) {
            string[] shades={"#EBECFE","#DBF4F0","#FDEBDA","#F2E6F7"};
            string[] colors={"#5157AE","#117763","#994D22","#845195"};
            var letter=System.Globalization.StringInfo.GetNextTextElement(name).ToUpperInvariant();
            var initial=Label(letter,size*0.43,colors[index%4],true);
            initial.HorizontalAlignment=HorizontalAlignment.Center;
            return new Border{Width=size,Height=size,CornerRadius=new CornerRadius(size/2.0),
                Background=Ink(shades[index%4]),HorizontalAlignment=HorizontalAlignment.Left,
                VerticalAlignment=VerticalAlignment.Center,Child=initial};
        }

        void Populate(Roster data) {
            navigation.Clear();
            Rows.Children.Clear();
            Rows.MinHeight=0;
            var groups=data.accounts.GroupBy(a=>a.GroupKey).Where(g=>g.Any(a=>!a.active))
                .OrderByDescending(g=>g.Any(a=>a.active));
            int index=0;
            foreach(var group in groups) {
                if(group.Count()==1) Rows.Children.Add(Row(group.First(),index));
                else Rows.Children.Add(GroupPanel(group.Key,group.ToArray(),index));
                index++;
            }
        }

        FrameworkElement GroupPanel(string key,Account[] items,int index) {
            var active=items.FirstOrDefault(a=>a.active);
            string email=(active??items[0]).email.Trim();
            var panel=new StackPanel{Margin=new Thickness(0,index==0?0:5,0,5)};
            var header=new Button{Name="GroupHeader",Style=(Style)Root.Resources["Tool"],Width=Double.NaN,
                Height=48,Padding=new Thickness(9,0,11,0),
                HorizontalContentAlignment=HorizontalAlignment.Stretch,Background=Ink("#F5F7FB")};
            var line=new DockPanel();
            var avatar=Avatar(email,index,34);
            avatar.Margin=new Thickness(0,0,11,0);
            line.Children.Add(avatar);
            var arrow=new Path{Style=(Style)Root.Resources["Glyph"],Stroke=Ink("#586580"),
                Margin=new Thickness(12,0,0,0),StrokeThickness=1.65};
            DockPanel.SetDock(arrow,Dock.Right);line.Children.Add(arrow);
            string count=items.Length+" 个空间";
            var countText=Label(count,12.5,"#606C82");
            countText.Margin=new Thickness(10,0,0,0);
            DockPanel.SetDock(countText,Dock.Right);line.Children.Add(countText);
            line.Children.Add(Label(email,14.5,"#1D2639",true));
            header.Content=line;panel.Children.Add(header);
            navigation.Add(header);

            var children=new StackPanel();
            var branch=new Border{BorderThickness=new Thickness(1.5,0,0,0),BorderBrush=Ink("#E4E9F3"),
                Margin=new Thickness(22,4,0,1),Padding=new Thickness(10,0,0,0),Child=children};
            panel.Children.Add(branch);
            foreach(var item in items.OrderByDescending(a=>a.active))
                children.Children.Add(Row(item,children.Children.Count,true));

            bool open;
            if(!expanded.TryGetValue(key,out open)) open=active!=null;
            Action render=()=>{
                branch.Visibility=open?Visibility.Visible:Visibility.Collapsed;
                arrow.Data=Geometry.Parse(open?"M4,7 L9,12 L14,7":"M7,4 L12,9 L7,14");
                string verb=open?"收起":"展开";
                header.ToolTip=verb+"工作空间 · "+email;
                AutomationProperties.SetName(header,verb+" "+email+"，"+count);
            };
            Action<bool> toggle=value=>{
                open=value;expanded[key]=open;
                render();
                header.BringIntoView();
            };
            header.Click+=(s,e)=>toggle(!open);
            header.PreviewKeyDown+=(s,e)=>{
                if(e.Key!=Key.Left && e.Key!=Key.Right) return;
                toggle(e.Key==Key.Right);
                e.Handled=true;
            };
            render();
            return panel;
        }
    }
}
