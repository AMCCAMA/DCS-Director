using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

// One command panel's read-only telemetry. The host supplies the display
// format and current data. This component has no server or command actions.
internal sealed class GroupTelemetry
{
    readonly Func<Member,string> describe;
    readonly Dictionary<string,TextBlock> rows=[];
    readonly TextBlock? speed,altitude,fuel;
    internal IReadOnlyDictionary<string,TextBlock> Rows=>rows;
    internal TextBlock Summary {get;}=Hint("");
    internal Grid? Metrics {get;}
    internal TextBlock OrderStatus {get;}=Hint("");

    internal GroupTelemetry(bool stationary,Func<Member,string> describe)
    {
        this.describe=describe;
        Summary.LineHeight=stationary?24:22;
        Summary.Foreground=B(Navy);
        OrderStatus.Foreground=B(Green);
        if(stationary)return;
        Metrics=Columns((1.1,Metric(Ui.T("速度"),out speed)),(1.16,Metric(Ui.T("高度"),out altitude)),
            (.74,Metric(Ui.T("燃油"),out fuel,false)));
    }

    static UIElement Metric(string title,out TextBlock readout,bool bar=true)
    {
        var box=new StackPanel {Margin=new(3,0,2,0)};
        box.Children.Add(LabelText(title,13,false,Slate));
        readout=LabelText("—",17,true,Navy);
        readout.Margin=new(0,3,0,1);
        box.Children.Add(readout);
        return bar?Beside(box,new Border {Width=1,Height=32,Background=B(Stroke),Margin=new(0,0,11,0)}):box;
    }

    internal TextBlock AddMember(string id)
    {
        var row=Hint("");
        row.Foreground=B(Navy);
        row.LineHeight=21;
        return rows[id]=row;
    }

    internal static string Height(double metres,bool feet)=>feet?$"{metres/.3048:N0} ft":$"{metres:N0} m";

    internal void Refresh(Group group,bool knots,bool feet,bool showMembers)
    {
        var lead=group.Members.FirstOrDefault(m=>m.Id==group.UnitId)??group.Members.FirstOrDefault();
        if(Metrics==null)
        {
            Summary.Text=lead==null?"":describe(lead);
            return;
        }
        if(lead!=null)
        {
            speed!.Text=knots?$"{lead.Speed/1.852:0} kt":$"{lead.Speed:0} km/h";
            altitude!.Text=Height(lead.Alt,feet);
            fuel!.Text=lead.Fuel==""?"—":lead.Fuel.Replace(Ui.T("油量 "),"");
            speed.ToolTip=altitude.ToolTip=fuel.ToolTip=Ui.T("领队  ·  ")+lead.Name+"  /  "+lead.Model;
        }
        if(!showMembers && Summary.Text!="")return;
        var lines=new List<string>(group.Members.Count);
        foreach(var member in group.Members)
        {
            var line=describe(member);
            lines.Add(line);
            if(rows.TryGetValue(member.Id,out var row))row.Text=line;
        }
        Summary.Text=string.Join("\n\n",lines);
    }

    internal void ShowOrder(CurrentOrder? order,string role)
    {
        string message="",status=order?.Status??"";
        if(order!=null)
        {
            int count=order.Queue==""?0:order.Queue.Count(c=>c=='.')+1;
            message=role+"  ·  "+Ui.HostText(status)+(count>0?$"   {Math.Min(count,order.Index)} / {count}":"");
        }
        OrderStatus.Foreground=B(status.Contains("错误") || status.Contains("无可用")?Hot:
            status.Contains("未见开火") || status.Contains("仅有机炮")?Amber:Green);
        OrderStatus.Text=message;
        OrderStatus.Visibility=message==""?Visibility.Collapsed:Visibility.Visible;
    }
}
