using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

public partial class Main
{
    void AddFlightPoint(Geo at)
    {
        if(panel!=1 || sending || ActiveDraft is not {Frozen:false,Role:"idle"} g || !g.Type.Flying || !at.Valid)return;
        if(g.Waypoints.Count>=24)throw new IOException(Ui.T("每组最多预设 24 个航点"));
        double alt=Altitude(g.Type.Kind,g.NextAltitude??g.Members[0].Alt.ToString("R"),g.Agl,true);
        g.Waypoints.Add(new(at,alt));
        LiveEditor();Map.Overlay();
    }

    void DraftFlightRoute(Deployment g,FlightInputs units)
    {
        Add(Rule());
        Add(Beside(Heading(Ui.F($"预设航路   {g.Waypoints.Count} / 24")),Link(Ui.T("全览预设航路"),()=>
            Map.FrameMarkers(g.Members.Concat(g.Waypoints).Select(m=>(m.At,m.Alt,g.Agl)).ToArray()))));
        if(server.Current?.Placement2!=true){Add(Tip(Ui.T("请更新主机插件后使用预设航路。")));return;}
        if(g.Role!="idle"){Add(Hint(Ui.T("将整组任务切换为「普通 / 待命」后可预设航路。")));return;}
        Add(Hint(Ui.T("领机出生点为 00。设置下一点高度，依次点选地图。航点沿用组速，确认预放置后整组沿航路飞行。")));
        Add(units.HeightField(g.Agl?Ui.T("下一点离地"):Ui.T("下一点海拔"),g.NextAltitude??g.Members[0].Alt.ToString("R"),v=>g.NextAltitude=v));
        void Refresh(){LiveEditor();Map.Overlay();}
        var picking=Map.Tool=="预设航路";
        Row(ActionButton(picking?Ui.T("结束选点"):Ui.T("添加航点"),()=>{SetTool(picking?"选择":"预设航路");Refresh();},true),
            ActionButton(Ui.T("撤回末点"),()=>{g.Waypoints.RemoveAt(g.Waypoints.Count-1);Refresh();},false,g.Waypoints.Count>0),
            ActionButton(Ui.T("清空航路"),()=>{g.Waypoints.Clear();Refresh();},false,g.Waypoints.Count>0));
        if(g.Waypoints.Count==0)return;
        var rows=new StackPanel();
        foreach(var (point,index) in g.Waypoints.Select((p,i)=>(p,i)))
        {
            var label=Hint("");
            void Render()=>label.Text=$"{index+1:00}   {AltText(point.Alt,units.Feet)}   {(g.Agl?"AGL":"MSL")}\n{Nav.Coordinates(point.At)}";
            Render();units.HeightChanged+=Render;
            rows.Children.Add(Beside(label,Link(Ui.T("删除"),()=>{g.Waypoints.Remove(point);Refresh();})));
        }
        Add(new ScrollViewer{Content=rows,MaxHeight=170,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
    }
}
