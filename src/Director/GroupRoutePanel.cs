using static Director.WorkspaceWidgets;

namespace Director;

// The list owns layout, units and selection styling. Only a group identity
// and a waypoint index leave it. The shell resolves the current snapshot.
internal sealed class GroupRoutePanel
{
    readonly Action<string,int> select;
    readonly StackPanel rows=new();
    internal ScrollViewer View {get;}
    internal IEnumerable<Button> Buttons=>rows.Children.OfType<Button>();

    internal GroupRoutePanel(double maxHeight,Action<string,int> select)
    {
        this.select=select;
        View=new ScrollViewer { Content=rows,MaxHeight=maxHeight,VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
    }

    internal void Show(Group group,int leg,bool feet)
    {
        rows.Children.Clear();
        if(group.Route.Count==0)
        {
            rows.Children.Add(Hint(Ui.T("主机尚未提供该编组的航路。")));
            return;
        }
        string id=group.Native;
        foreach(var (p,i) in group.Route.Select((p,i)=>(p,i)))
        {
            var height=group.HeightAt(i);
            var altitude=height is {} level?GroupTelemetry.Height(level.Metres,feet):"";
            string line=height is {} z?"      "+altitude+(z.Agl?" AGL":""):"";
            string hint=height is {} h?"    "+altitude+(h.Agl?" AGL":" MSL"):"";
            var button=Btn($"{i:00}    {Nav.Coordinates(p).Replace("\n","\n        ")}{line}",()=>select(id,i));
            button.SetResourceReference(FrameworkElement.StyleProperty,"Plain");
            button.HorizontalContentAlignment=HorizontalAlignment.Left;
            button.FontWeight=FontWeights.Normal;
            button.FontSize=height.HasValue?13.2:14;
            button.MinHeight=86;
            button.Margin=new(0,1,0,1);
            button.ToolTip=Ui.T("定位到航点 ")+i.ToString("00")+hint;
            button.Tag=leg==i?"\uE73E":"\uECCA";
            Accent(button,leg==i);
            rows.Children.Add(button);
        }
    }
}
