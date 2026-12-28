using static Director.Ink;
using static System.Math;
namespace Director;
public sealed partial class MapPane
{
    internal Dictionary<string, UnitType>? Types;
    internal readonly List<Deployment> Previews = [];
    internal DraftUnit? DraftSelection;
    internal List<OrderTarget> TargetQueue = [];
    internal Action<Group, Member>? UnitHit;
    internal Action<DraftUnit>? OnDraft;
    DraftUnit? movingDraft;
    Deployment? movingGroup;
    Vector grab;
    UnitSymbol IconFor(Group group,Member unit)=>
        UnitSymbols.Resolve(group.Kind,unit.Model,Types?.GetValueOrDefault(unit.Model)?.Attributes??"");

    void LiveChart(DrawingContext dc,CameraView cam,Chart chart,LiveProjection layout,LiveUnitBatch? batch)
    {
        sightTargets.Clear();
        DraftPins.Clear();
        if(State==null)return;
        var leader=Current?.Members.FirstOrDefault(m=>m.Id==Current.UnitId)??Current?.Members.FirstOrDefault();
        if(leader!=null)leader=Shows(Current!,leader)?DisplayMember(leader):null;
        if(!Directing && ShowsCurrent && Current!=null && Current.Route.Count>0)
            Track(Current.Waypoints.ToArray(),false);
        if(!Directing && (Current==null || ShowsCurrent) && Draft.Count>0)
        {
            bool route=Current?.Kind is "air" or "helo";
            Track(Draft.Select(p=>(p,route?DraftAltitude??0:0, !route||DraftAgl||DraftAltitude==null)).ToArray(),true);
        }
        int budget=Clamp((int)(WorkArea.Width*WorkArea.Height/25000),9,55);
        var labels=new List<(Point p,string text,string side,bool active,bool player)>();
        var visible=layout.Visible;
        // Only one group gets priority. Keep the other groups in snapshot
        // order without sorting the entire roster on every mouse movement.
        var primary=Ranges.Selection?State.Groups.GetValueOrDefault(RangeGroupId??""):Current;
        bool beforeStem=batch!=null && Depth && (Ranges.Selection && rangePick!=null?RangeGroupId!=null:Current!=null);
        if(primary!=null && State.Groups.GetValueOrDefault(primary.Id)==primary)DrawGroup(primary);
        foreach(var group in State.Groups.Values)
            if(group!=primary)DrawGroup(group);

        void DrawGroup(Group group)
        {
            if(!ShowStatic && group.Kind=="static")return;
            string color=SymbolPainter.SideColor(group.Side);
            bool selected=Ranges.Selection && rangePick!=null ? group.Id==RangeGroupId : group==Current;
            var (separate,dense)=layout.Project(group);
            for(int i=visible.Count-1;i>=0;i--)
            {
                var (u,p)=visible[i];
                if(Ranges.Enabled && (Depth || visibilityOptions.Ground) && RangeGroupId!=null && group.Id!=RangeGroupId)
                    sightTargets.Add((p,group,u));
                bool active=selected&&i==0;
                if(active&&Depth)
                {
                    chart.Stem(p,cam.Project(u.At),chart.Primary);
                    beforeStem=false;
                }
                var icon=IconFor(group,u);
                double scale=dense && i>0 ? .68 : 1;
                if(batch!=null && !beforeStem)batch.Symbol(p,icon,u.Heading-Yaw,color,active,scale);
                else SymbolPainter.DrawSymbol(dc,p,icon,u.Heading-Yaw,color,active,scale:scale);
                if(ShowHealth)DrawHealth(dc,p,u);
                if(!WorkArea.Contains(p))continue;
                // A player in a wingman slot needs a label even when AI formation labels collapse.
                bool named=u.PlayerName!="";
                if(i==0||separate||named)chart.Reserve(p,active ? 24 : 20);
                if(named || active || (i==0||separate)&&labels.Count<budget)
                {
                    string caption=separate&&group.Members.Count>1?u.Name:group.Name+((!separate&&group.Members.Count>1)?$"  ×{group.Members.Count}":"");
                    bool showRange=active && Ranges.Enabled && Ranges.Show(group.Side,group.Kind,true,ReferenceRanges.Sam(u.Model,Types?.GetValueOrDefault(u.Model)));
                    bool showTelemetry=separate && Presented.Width<3500;
                    if(named)caption=showRange || showTelemetry ? u.PlayerName : u.PlayerName+"   ·   "+u.Model;
                    if(showTelemetry)caption+="   "+Readout(u);
                    if(showRange)
                    {
                        double r=ReferenceRanges.Radius(u.Model,Types?.GetValueOrDefault(u.Model),u);
                        caption+= r>0 ? $"   ·   {r/1000:0.##} km" : u.Ammo==0?Ui.T("   ·   无弹药"):Ui.T("   ·   无已知射程");
                    }
                    labels.Add((p,caption,group.Side,active,named));
                }
            }
        }
        batch?.Present(ground,dc,RenderSize,VisualTreeHelper.GetDpi(this));
        foreach(var (p,text,side,active,_) in labels.OrderByDescending(x=>x.active).ThenByDescending(x=>x.player).Take(budget))
            chart.Badge(p,text,Chart.RouteBlue,current:active,hostile:side=="red");
        void Track((Geo at,double alt,bool agl)[] route,bool draft)
        {
            string line=draft?(Depth?"#AAFFE4":Chart.DraftGreen):chart.Primary;
            var anchors=new Point[route.Length];
            Point? prev=draft && leader!=null ? cam.Project(leader.At,leader.Alt):null;
            for(int i=0;i<route.Length;i++)
            {
                var (at,alt,agl)=route[i];
                double terrain=cam.Surface.Height(at);
                var p=cam.Project(at,agl?terrain+alt:Max(terrain,alt));
                if(prev is {} a)chart.Segment(a,p,line,draft);
                if(Depth)chart.Stem(p,cam.Project(at),line);
                prev=anchors[i]=p;
            }
            for(int i=0;i<route.Length;i++)
            {
                bool coincide=leader!=null && (cam.Project(leader.At,leader.Alt)-anchors[i]).Length<31;
                var mark=chart.Node(anchors[i],$"{i:00}",line,draft?i==ReplacePin:i==CurrentLeg,coincide,draft,true);
                if(draft) DraftPins.Add((mark,anchors[i]));
            }
            chart.PaintNodes();
        }
    }
    internal OrderTarget? LaserPreview;
    internal bool Directing;
    internal Geo? DirectorPin;
    Point DraftPoint(CameraView cam, Deployment group, DraftUnit item)
    {
        double floor = cam.Surface.Height(item.At);
        var altitude = group.Type.Flying ? (group.Agl ? floor + item.Alt : item.Alt) : floor;
        return cam.Project(item.At, altitude);
    }
    void DrawOrders(DrawingContext dc, CameraView cam,Chart chart)
    {
        if (State == null) return;
        int i = 0;
        var numbered=new List<Point>();
        foreach (var target in TargetQueue)
        {
            i++;
            if (target.Find(State) is not { } pair || !Shows(pair.group,pair.member)) continue;
            var current=DisplayMember(pair.member);
            var p = cam.Project(current.At, current.Alt);
            if(p.X<0||p.X>ActualWidth||p.Y<0||p.Y>ActualHeight)continue;
            if(numbered.Any(at=>(at-p).Length<28))
            {
                dc.DrawEllipse(B(Gold),new Pen(B("#64370C"),.75),p,3.5,3.5); continue;
            }
            numbered.Add(p);chart.Reserve(p,18);
            dc.DrawEllipse(null, new Pen(B(Gold), 2), p, 17, 17);
            dc.DrawEllipse(B("#582A13"), new Pen(B(Gold), 1), new(p.X + 15, p.Y - 15), 10, 10);
            Text(dc, i.ToString("00"), p.X + 8, p.Y - 22, 10, White, true);
        }
        (Point point, string model)? selected = null;
        foreach (var g in Previews)
        {
            if(!Shows(g))continue;
            if(g.Members.Count>0 && g.Waypoints.Count>0)
            {
                var prev=DraftPoint(cam,g,g.Members[0]);
                int number=0;
                foreach(var fix in g.Waypoints)
                {
                    var p=DraftPoint(cam,g,fix);
                    chart.Segment(prev,p,Chart.DraftGreen,true);
                    if(Depth)chart.Stem(p,cam.Project(fix.At),Chart.DraftGreen);
                    chart.Node(p,(++number).ToString("00"),Chart.DraftGreen,false,false,true,true);
                    prev=p;
                }
                chart.PaintNodes();
            }
            foreach (var m in g.Members)
            {
                var point = DraftPoint(cam, g, m);
                if (Depth && g.Type.Flying) chart.Stem(point,cam.Project(m.At),White);
                SymbolPainter.DrawSymbol(dc, point, UnitSymbols.Resolve(g.Type.Kind, g.Type.Model, g.Type.Attributes), g.Heading - Yaw, g.Frozen ? Muted : SymbolPainter.SideColor(g.Country.Side), Ranges.Selection && rangePick!=null?g==rangePick.Preview:m==DraftSelection, true);
                chart.Reserve(point,m == DraftSelection ? 24 : 19);
                if(m==DraftSelection)selected=(point,g.Type.Model);
            }
        }
        if(selected is { } item)chart.Badge(item.point,item.model,Chart.RouteBlue,current:true);
    }
    internal bool HitUnit(Point cursor)
    {
        if (!Live || Camera is not { } cam || State == null) return false;
        if(PickingRange)return TryPickRange(cursor,cam);
        var picking = Tool is "消息单位" or "收件组群" or "激光目标" or "挑选单位" or "挑选编组" or "爆炸目标";
        if (!picking && Tool != "选择") return false;
        double near = 21; Group? chosen = null; Member? unit = null;
        foreach (var g in State.Groups.Values.Where(g=>g.Kind!="static" || ShowStatic && (!picking || Tool is "激光目标" or "消息单位"))) foreach (var m in g.Members)
            {
                if(!Shows(g,m))continue;
                var displayed=DisplayMember(m);
                double dist = (cam.Project(displayed.At, displayed.Alt) - cursor).Length;
                if (dist >= near) continue;
                near = dist; chosen = g; unit = m;
            }
        if (chosen != null && unit != null)
        {
            if (picking) UnitHit?.Invoke(chosen, unit); else Picked?.Invoke(chosen);
            return true;
        }
        if (picking) Error?.Invoke(Ui.T("请点击单位图标"));
        return picking;
    }
    internal bool BeginDraftDrag(Point p)
    {
        movingDraft = null; movingGroup = null;
        if (!Live || PickingRange || Tool is not ("预放置" or "选择") || Camera is not { } cam) return false;
        double radius = 21;
        foreach (var g in Previews.Where(x => !x.Frozen && Shows(x))) foreach (var m in g.Members)
            {
                var offset = DraftPoint(cam, g, m) - p;
                if (offset.Length >= radius) continue;
                radius = offset.Length; movingGroup = g; movingDraft = m; grab = offset;
            }
        if (movingDraft == null) return false;
        DraftSelection = movingDraft; Overlay(); return true;
    }
    internal bool DragDraft(Point cursor)
    {
        if (movingDraft == null || movingGroup == null || Camera is not { } cam) return false;
        if (movingGroup.Frozen || !Previews.Contains(movingGroup)) { movingDraft = null; movingGroup = null; return false; }
        var point = cursor + grab;
        if(!movingGroup.Type.Flying)movingDraft.At=cam.Unproject(point);
        else
        {
            var nearest=movingDraft.At;
            double best=double.PositiveInfinity;
            for(int i=0;i<9;i++)
            {
                double h=movingDraft.Alt+(movingGroup.Agl?cam.Surface.Height(movingDraft.At):0);
                movingDraft.At=cam.OnPlane(point.X-ActualWidth*.5,point.Y-ActualHeight*.5,h);
                double error=(point-DraftPoint(cam,movingGroup,movingDraft)).Length;
                if(error<best){best=error;nearest=movingDraft.At;}
                if(error<.12)break;
            }
            movingDraft.At=nearest;
        }
        Overlay(); return true;
    }
    internal bool EndDraftDrag(Point p)
    {
        if (!DragDraft(p)) return false;
        var item = movingDraft!; movingDraft = null; movingGroup = null;
        OnDraft?.Invoke(item); return true;
    }
}
