using static Director.Ink;
using static System.Math;
namespace Director;

public sealed partial class MapPane
{
    internal CameraView InstrumentCamera => Camera ?? throw new InvalidOperationException(Ui.T("地图尚未就绪"));
    internal Mission? Offline;
    internal Action<Airfield>? AirportPicked;
    internal readonly List<(Rect box,Airfield field)> airportHits = [];
    internal bool ShowBulls = true;
    internal bool Measuring => Tool is "测距" or "蓝靶眼" or "红靶眼";
    internal Geo? Blue => Live ? State?.BlueBull : Offline?.Theatre == Atlas?.Region ? Offline?.BlueBull : null;
    internal Geo? Red => Live ? State?.RedBull : Offline?.Theatre == Atlas?.Region ? Offline?.RedBull : null;
    internal Action? MeasurementChanged;
    Point? rubber;
    Geo rubberGround;
    internal sealed record Fix(Geo At, string Name, double? Alt = null, double? Course = null,
        string? GroupKey = null, string? Native = null, string? Id = null, string? Session = null);
    internal readonly List<Fix> Measures = [];
    Fix? StartFix => Tool switch
    {
        "蓝靶眼" => Blue is { } b ? new(b, Ui.T("蓝方靶眼")) : null,
        "红靶眼" => Red is { } r ? new(r, Ui.T("红方靶眼")) : null,
        _ => Measures.FirstOrDefault()
    };
    IEnumerable<Fix> Destinations => Tool == "测距" ? Measures.Skip(1) : Measures;
    Fix? Resolve(Fix? f)
    {
        if (f?.GroupKey == null) return f;
        if (!Live || State == null || f.Session != State.Session || !State.Groups.TryGetValue(f.GroupKey, out var g) || g.Native != f.Native) return null;
        var u = g.Members.FirstOrDefault(m => m.Id == f.Id && m.Name == f.Name && Shows(g,m));
        if(u!=null)u=DisplayMember(u);
        return u == null ? null : f with { At = u.At, Alt = u.Alt, Course = u.Heading };
    }
    internal IEnumerable<Geo> MeasurementPoints()
    {
        if (Resolve(StartFix) is { } start) yield return start.At;
        foreach (var f in Destinations) if (Resolve(f) is { } target) yield return target.At;
    }
    internal void ResetMeasures(bool undo = false)
    {
        if (undo && Measures.Count != 0) Measures.RemoveAt(Measures.Count-1);
        else Measures.Clear();
        rubber = null; Overlay(); MeasurementChanged?.Invoke();
    }
    static string Degrees(double a) => $"{Round((a%360+360)%360)%360:000}°";
    internal static string Reading(Fix a, Fix b, bool details, string region)
    {
        var (range, bearing) = Nav.Inverse(a.At,b.At);
        var dist = range < 1000 ? $"{range:0.#} m" : $"{range/1000:0.00} km";
        string result = (range < .01 ? Ui.T("重合") : Degrees(bearing)+"T") + $"   {dist}";
        if (!details) return result;
        result += $"   /   {range/1852:0.00} NM";
        if (range >= .01 && a.Course is double gridHeading)
        {
            // DCS orientations are relative to the theatre grid, not true north.
            double convergence = Atan(Tan((a.At.Lon-Nav.Projection(region).cm)*Nav.Rad)*Sin(a.At.Lat*Nav.Rad))/Nav.Rad;
            result += Ui.T("\n相对首单位航向  ") + Degrees(bearing-gridHeading-convergence);
        }
        if (a.Alt is double h && b.Alt is double k) result += Ui.F($"   Δ高 {k-h:+0;-0;0} m");
        return result;
    }
    internal string MeasurementText()
    {
        if (StartFix is not { } anchor) return Tool == "测距" ? Ui.T("点击地图或单位选择 1 号点") : Ui.T("任务未提供该方靶眼，主机请检查插件版本。");
        if (Resolve(anchor) is not { } a) return Ui.T("1 号点  ") + anchor.Name + Ui.T(" 已离线，请重新选择");
        var lines = new List<string>{ $"1   {a.Name}\n{Nav.Coordinates(a.At)}" };
        int i = 1;
        foreach (var f in Destinations)
        {
            i++;
            lines.Add(Resolve(f) is { } b ? $"1 → {i}   {b.Name}\n{Nav.Coordinates(b.At)}\n" + Reading(a,b,true,Atlas!.Region) : Ui.F($"1 → {i}   {f.Name} 已离线"));
        }
        lines.Add(i == 1 ? Ui.T("点击地图或单位选择 2 号点") : Tool == "测距" ? Ui.T("再次点击开始新测量") : Ui.T("继续点击可添加多个目标"));
        return string.Join("\n\n", lines);
    }
    IEnumerable<(Flight g, Unit u, Geo pos)> MissionUnits()
    {
        if (Offline == null) yield break;
        foreach (var g in Offline.Groups)
        {
            if (g.Category == "static" && !ShowStatic) continue;
            foreach(var u in g.Units)
            {
                if(!Shows(g,u))continue;
                if(u.Location is {} p)yield return (g,u,p);
                else if(!g.Selected && g.Points.Count>0 && Camera is {} camera)
                {
                    var start=g.Points[0];
                    var h=camera.Surface.Height(start.Pos);
                    yield return (g,u with {Height=start.Agl?h+start.Alt:Max(h,start.Alt)},start.Pos);
                }
            }
        }
    }
    Fix PickFix(CameraView cam, Point p, Geo? ground = null)
    {
        Fix? best = null;
        double near = 17;
        if (Live && State != null)
        {
            foreach (var g in State.Groups.Values.Where(g=>ShowStatic||g.Kind!="static")) foreach (var u in g.Members.Where(m=>Shows(g,m)).Select(DisplayMember))
            {
                double d = (cam.Project(u.At,u.Alt)-p).Length;
                if (d >= near) continue;
                near = d; best = new(u.At,u.Name,u.Alt,u.Heading,g.Id,g.Native,u.Id,State.Session);
            }
        }
        else if (!Live)
        {
            foreach (var (_,u,pos) in MissionUnits())
            {
                double d = (cam.Project(pos,u.Height)-p).Length;
                if (d >= near) continue;
                near = d; best = new(pos,u.Name,u.Height,u.Course);
            }
        }
        if (best != null) return best;
        var at = ground ?? cam.Unproject(p);
        return new(at, Live?Ui.T("地图地点"):at.ToString());
    }
    internal void MeasurePick(Point p, bool forceGround=false)
    {
        if (!Measuring || Camera is not { } cam || Tool != "测距" && StartFix == null) return;
        if (Tool == "测距" && Measures.Count == 2) Measures.Clear();
        if (forceGround)
        {
            var position=cam.Unproject(p);
            Measures.Add(new(position,Live?Ui.T("地图地点"):position.ToString()));
        }
        else Measures.Add(PickFix(cam,p));
        rubber = null;
        MeasurementChanged?.Invoke(); Overlay();
    }
    internal void PickFeature(Point p, CameraView cam)
    {
        if(!Live && PickingRange){TryPickRange(p,cam);return;}
        foreach (var hit in airportHits) if (hit.box.Contains(p)) { AirportPicked?.Invoke(hit.field); return; }
        if (!Live)
        {
            if(HitNumber(p,out var flight,out int index)){Chosen?.Invoke(flight,index);return;}
            foreach (var g in Routes.Where(Shows).OrderByDescending(g=>g == Active))
                for (int i=0; i<g.Points.Count; i++)
                {
                    var w=g.Points[i]; double h=cam.Surface.Height(w.Pos);
                    if ((cam.Project(w.Pos,w.Agl ? h+w.Alt : Max(h,w.Alt))-p).Length < 14) { Chosen?.Invoke(g,i); return; }
                }
            foreach (var (g,u,pos) in MissionUnits())
                if ((cam.Project(pos,u.Height)-p).Length < 12)
                { Chosen?.Invoke(g,0); return; }
        }
        if (Atlas == null) return;
        Airfield? match = null; double distance = double.PositiveInfinity;
        foreach (var field in Atlas.Places.Airports)
        {
            var center = cam.Project(field.Center);
            if ((center-p).Length < 12) { match = field; break; }
            foreach (var r in field.Runways)
            {
                var a = cam.Project(r.Start); var v = cam.Project(r.End)-a;
                double d = (a+v*Clamp(Vector.Multiply(p-a,v)/Max(1,v.LengthSquared),0,1)-p).Length;
                if (d >= distance || d > Max(12,cam.Scale*r.Width*.65)) continue;
                distance = d; match = field;
            }
        }
        if (match != null) AirportPicked?.Invoke(match);
    }
    void DrawMissionSymbols(DrawingContext dc, CameraView cam, Chart chart)
    {
        if (Offline?.Theatre != Atlas!.Region) return;
        foreach (var (g,u,pos) in MissionUnits())
        {
            bool fixedObject=g.Category=="static";
            if (!fixedObject && !Measuring && Time!=null && g.Selected) continue;
            if (Abs(Presented.X(pos)) > Presented.Width || Abs(Presented.Y(pos)) > 3*Presented.Width+25000) continue;
            var p=cam.Project(pos,u.Height);
            if (p.X < -23 || p.Y < -23 || p.X > ActualWidth+23 || p.Y > ActualHeight+23) continue;
            var icon=UnitSymbols.Resolve(g.Category,u.Type);
            double scale=Presented.Width>20000 && !g.Selected ? .63 : 1;
            SymbolPainter.DrawSymbol(dc,p,icon,(u.Course??0)-Yaw,SymbolPainter.SideColor(g.Side),Ranges.Selection && rangePick?.MissionGroup==g,scale:scale);
            // Numbered route pins move aside, keeping the unit at its real position.
            if (g.Selected || Measuring) chart.Reserve(p,15);
        }
    }
    void DrawInstruments(DrawingContext dc, CameraView cam, Chart chart)
    {
        if (ShowBulls || Tool == "蓝靶眼") Bull(Blue, Ui.T("蓝方靶眼"),"#67CCFF",14);
        if (ShowBulls || Tool == "红靶眼") Bull(Red, Ui.T("红方靶眼"),"#FF7774",10);
        void Bull(Geo? fix,string name,string color,int radius)
        {
            if (fix is not { } at) return;
            var p = cam.Project(at);
            dc.DrawEllipse(null,new Pen(B(Back),4),p,radius,radius);
            dc.DrawEllipse(null,new Pen(B(color),2),p,radius,radius);
            dc.DrawEllipse(B(color),new Pen(B(Back),1),p,3,3);
            foreach (var d in new[] {new Vector(1,0),new(0,1),new(-1,0),new(0,-1)})
                Line(dc,p+d*(radius-4),p+d*(radius+5),color,2);
            chart.Pin(new(p.X+radius,p.Y),name,color,offset:true);
        }
        if (!Measuring || Resolve(StartFix) is not { } start) return;
        var from = cam.Project(start.At,start.Alt);
        var tint=Tool switch {"红靶眼"=>"#DD3941","蓝靶眼"=>"#0965F8",_=>Depth?"#FCDB85":"#0965F8"};
        int index = 1;
        foreach (var f in Destinations)
        {
            index++;
            if (Resolve(f) is { } target) Arrow(target,index);
        }
        if (rubber is { } cursor && origin == null && (Tool!="测距" || Measures.Count==1)) Arrow(System.Windows.Input.Keyboard.Modifiers.HasFlag(System.Windows.Input.ModifierKeys.Shift)
                ? new Fix(rubberGround,"") : PickFix(cam,cursor,rubberGround),0);
        chart.Number(from,"1",tint,true,true);
        void Arrow(Fix target,int i)
        {
            var to = cam.Project(target.At,target.Alt);
            var d = to-from;
            if (d.Length > 1)
            {
                var n = d/d.Length; var side = new Vector(-n.Y,n.X);
                var tip = to-n*Min(10,d.Length*.15);
                var wing = tip-n*Min(13,d.Length*.4);
                foreach (var c in new[] {Depth?Back:"#FEFFFFFF",i==0?"#8D9EAD":tint})
                {
                    double w=c==Back||c=="#FEFFFFFF"?5.5:2.5;
                    Line(dc,from,tip,c,w);
                    Line(dc,wing+side*6,tip,c,w+1); Line(dc,wing-side*6,tip,c,w+1);
                }
                chart.Pin(from+d*.5,Reading(start,target,false,Atlas!.Region),tint,offset:true);
            }
            if (i!=0) chart.Number(to,i.ToString(),tint,true);
        }
    }
}
