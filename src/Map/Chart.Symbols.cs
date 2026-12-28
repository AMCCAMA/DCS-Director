using static System.Math;
using static Director.Ink;

namespace Director;

// Screen cartography. Printed kneeboards use the existing fixed-size symbols
// and their own colours at the 1536 x 2048 page resolution.
public sealed partial class Chart
{
    internal const string RouteBlue = SymbolPainter.Blue, Lavender = "#E0BDFF", DraftGreen = "#007D70";
    internal string Primary => camera.Three ? Lavender : RouteBlue;
    Rect safe = new(0, 0, width, height);
    internal List<(Point center, Flight flight, int index)>? WaypointHits;
    internal void SetWorkspace(Rect r)
    {
        safe = r;
        safe.Inflate(-3, -3);
        if (r.Width > 300 && r.Height > 300)
        {
            occupied.Add(new(r.Right - 57, r.Top, 56, 72));
            occupied.Add(new(r.Right - 51, r.Bottom - 126, 54, 126));
        }
    }
    internal void Reserve(Point p, double r)
    {
        if (Inside(p)) occupied.Add(new(p.X - r, p.Y - r, r * 2, r * 2));
    }
    bool Free(Rect r)
    {
        if (!safe.Contains(r)) return false;
        foreach (var box in occupied) if (box.IntersectsWith(r)) return false;
        return true;
    }
    static double InkBrightness(string color)
    {
        var c = B(color).Color;
        return c.R * .28 + c.G * .59 + c.B * .13;
    }
    [ThreadStatic] static Dictionary<string, Geometry>? outlines;
    // Draw actual glyph outlines once, then use the same path for its halo
    // and fill. This stays crisp over both roads and alternating ridge shadows.
    bool PlaceName(Point p, string text, bool major = false, bool waypoint = false)
    {
        if (!safe.Contains(p) || text.Length == 0) return false;
        double size = major ? 16 : waypoint ? 14 : 13.5;
        var label = PinLabel(text, size, White, 159);
        double w = label.Width + 8, h = label.Height + 4;
        Rect r = new(p.X + (waypoint ? 23 : 7), p.Y - h * .5, w, h);
        int tries = waypoint ? 4 : 2;
        bool found = false;
        for (int j = 0; j < tries; j++)
        {
            if (j == 1) r.X = p.X - r.Width - (waypoint ? 23 : 7);
            if (j == 2) { r.X = p.X - w * .5; r.Y = p.Y - h - 22; }
            if (j == 3) r.Y = p.Y + 22;
            var room = r; room.Inflate(waypoint ? 1 : 13, waypoint ? 0 : 11);
            if (!Free(room)) continue;
            found = true; break;
        }
        if (!found) return false;
        var cache = outlines ??= new();
        string key = (major ? "M" : waypoint ? "W" : "T") + text;
        if (!cache.TryGetValue(key, out var glyph))
        {
            if (cache.Count >= 1200) cache.Clear();
            glyph = label.BuildGeometry(new(0, 0)); glyph.Freeze(); cache[key] = glyph;
        }
        double x = Round(r.X + 4), y = Round(r.Y + 2);
        string main = camera.Three ? "#FFFFFF" : "#102237", halo = camera.Three ? "#B615202D" : "#EFFFFFFF";
        var pen = new Pen(B(halo), camera.Three ? 3.25 : 3.7) { LineJoin = PenLineJoin.Round };
        if (!waypoint) dc.DrawEllipse(B(main), new Pen(B(halo), 1.7), p, major ? 4 : 3.4, major ? 4 : 3.4);
        dc.PushTransform(new TranslateTransform(x, y));
        dc.DrawGeometry(null, pen, glyph);
        dc.DrawGeometry(B(main), null, glyph);
        dc.Pop();
        r.Union(p); r.Inflate(4, 4); occupied.Add(r);
        return true;
    }
    void LocalNames(Gazetteer g, bool moving)
    {
        int limit = Clamp((int)(safe.Width * safe.Height / (moving ? 106000 : camera.Three ? 91500 : 66500)), 3, 22);
        int placed = 0;
        foreach (var t in g.Towns)
        {
            if (Abs(view.X(t.At)) > view.Width * 1.6 || Abs(view.Y(t.At)) > view.Width * 2) continue;
            var p = camera.Project(t.At);
            if (!safe.Contains(p) || terrain.Data.Local != null && terrain.Data.ClassAt(t.At) == 0) continue;
            if (PlaceName(p, t.DisplayName, placed < 3) && ++placed >= limit) break;
        }
    }
    internal void Badge(Point p, string text, string color, bool offset = true, bool airport = false, bool current = false, bool hostile = false)
    {
        if (!safe.Contains(p)) return;
        bool dark = camera.Three && !hostile;
        var fill = hostile ? "#FAFFF4F2" : dark ? "#E311223B" : current ? RouteBlue : airport ? "#F2FFFFFF" : "#F0DDEFFF";
        var ink = hostile ? "#B42735" : dark || current ? "#FFFFFF" : "#102745";
        if (!airport && !current && !hostile && color != RouteBlue && color != Lavender && color != "#71D5FF")
        {
            fill = InkBrightness(color) > 146 ? "#EB11263E" : "#F2FFFFFF"; ink = color;
        }
        var label = PinLabel(text, current ? 14 : 13, ink, Min(204, safe.Width * .65));
        double w = label.Width + 18 + (airport ? 20 : 0), h = current ? 29 : 25;
        double gap = offset ? 23 : 7;
        Rect r = default;
        for (int k = 0; k < 10; k++)
        {
            double x = (k & 1) == 0 ? p.X + gap : p.X - gap - w;
            double y = p.Y - h * .5 + ((k / 2) switch { 1 => -31, 2 => 31, 3 => -61, 4 => 61, _ => 0 });
            if (current && k < 2) { x = p.X - w * .5; y = k == 0 ? p.Y - h - 28 : p.Y + 28; }
            r = new(x, y, w, h);
            if (Free(r)) break;
            if (k == 9) return;
        }
        if (r.Top - p.Y > 13 || p.Y - r.Bottom > 13)
        {
            var q = new Point(Clamp(p.X, r.Left + 8, r.Right - 8), Clamp(p.Y, r.Top, r.Bottom));
            Line(dc, p, q, camera.Three ? "#C7F9EEFF" : "#C532578D", 1.25);
        }
        var edge = hostile ? "#88FCA5A3" : current && dark ? Lavender : dark ? "#44E3F4FF" : "#C3FFFFFF";
        dc.DrawRoundedRectangle(B(fill), new Pen(B(edge), current ? 1.55 : .9), r, 8, 8);
        if (airport)
        {
            var symbol = UnitSymbols.Tint(UnitSymbols.Resolve("air","@transport"),B(ink).Color,false);
            dc.DrawImage(symbol,new Rect(r.X+5,r.Y+h*.5-10,20,20));
        }
        dc.DrawText(label, new(r.X + 9 + (airport ? 20 : 0), r.Y + (h - label.Height) * .5));
        r.Inflate(4, 3); occupied.Add(r);
    }
    internal void Stem(Point air, Point ground, string color)
    {
        if (!camera.Three || (air - ground).Length < 5 || !Inside(ground) && !Inside(air)) return;
        Line(dc, air, ground, "#6C1C1630", 3);
        dc.DrawLine(new Pen(B("#F6FFFFFF"), 1.45) { DashStyle = new DashStyle([2.3, 2.2], .1), DashCap = PenLineCap.Round }, air, ground);
        dc.DrawEllipse(B(color), new Pen(B("#AB271938"), 1.6), ground, 4.3, 4.3);
    }
    internal void Segment(Point a, Point b, string color, bool draft = false, bool secondary = false)
    {
        if (Max(a.X, b.X) < 0 || Min(a.X, b.X) > width || Max(a.Y, b.Y) < 0 || Min(a.Y, b.Y) > height) return;
        if (draft)
        {
            Line(dc, a, b, camera.Three ? "#B5102D35" : "#FCFFFFFF", 5.9);
            dc.DrawLine(new Pen(B(camera.Three ? "#99F8E2" : DraftGreen), 3.1)
            { DashStyle = new DashStyle([3, 2], 0), DashCap = PenLineCap.Round }, a, b);
            return;
        }
        if (camera.Three)
        {
            if (!secondary) Line(dc, a, b, "#3526134A", 10);
            Line(dc, a, b, "#86211A39", secondary ? 4.7 : 6.2);
            Line(dc, a, b, color, secondary ? 2.35 : 3.65);
            if (!secondary) Line(dc, a, b, "#70FFFFFF", 1.1);
        }
        else
        {
            Line(dc, a, b, "#51FFFFFF", secondary ? 6.2 : 9.6);
            Line(dc, a, b, "#FBFFFFFF", secondary ? 5.1 : 7.4);
            Line(dc, a, b, color, secondary ? 2.85 : 4.35);
        }
    }
    readonly List<(Point point, double radius, string ink, bool bright, bool selected, FormattedText text)> pendingNumbers = [];
    internal void PaintNodes()
    {
        foreach (var node in pendingNumbers) DrawNode(node.point, node.radius, node.ink, node.bright, node.selected, node.text);
        pendingNumbers.Clear();
    }
    internal Point Node(Point p, string text, string color, bool selected = false, bool leader = false, bool small = false, bool defer = false)
    {
        if (!Inside(p)) return p;
        bool bright = InkBrightness(color) > 149;
        var ink = bright ? "#17142F" : "#FFFFFF";
        var label = PinLabel(text, small ? 11.5 : 13.1, ink, 0);
        double r = Max(small ? 12 : 15, label.Width * .5 + 4.5);
        Point center = p;
        Rect box = default;
        int count = leader ? 1 : 0;
        for (; count <= 32; count++)
        {
            if (count > 0)
            {
                double angle = (count - 1) * PI / 4, offset = (small ? 29 : 35) + ((count - 1) / 8) * 29;
                center = new(p.X + Sin(angle) * offset, p.Y - Cos(angle) * offset);
            }
            box = new(center.X - r, center.Y - r, r * 2, r * 2);
            if (Free(box) || !safe.Contains(p) && count == 0) break;
            if (count == 32) { center = p; box = new(p.X - r, p.Y - r, r * 2, r * 2); break; }
        }
        if (center != p)
        {
            Line(dc, p, center, camera.Three ? Back : "#ECFFFFFF", 3.8); Line(dc, p, center, color, 1.6);
            dc.DrawEllipse(B(color), null, p, 3, 3);
        }
        // Draw all leaders before the numbered discs. Coincident points
        // must not put their leader through an already drawn number.
        if (defer) pendingNumbers.Add((center, r, color, bright, selected, label));
        else DrawNode(center, r, color, bright, selected, label);
        box.Inflate(selected ? 6 : 2, selected ? 6 : 2); occupied.Add(box);
        return center;
    }
    void DrawNode(Point center, double r, string color, bool bright, bool selected, FormattedText label)
    {
        var rim = camera.Three ? "#63211632" : "#32173968";
        dc.DrawEllipse(B(rim), null, new(center.X, center.Y + 1.2), r + 2.3, r + 2.3);
        if (selected)
        {
            dc.DrawEllipse(null, new Pen(B(rim), 5), center, r + 5, r + 5);
            dc.DrawEllipse(null, new Pen(B("#F6FFFFFF"), 2.1), center, r + 5, r + 5);
        }
        dc.DrawEllipse(B(color), new Pen(B(camera.Three && bright ? "#ADEDE1FF" : "#FFFFFFFF"), camera.Three ? 1.35 : 2), center, r, r);
        dc.DrawText(label, new(center.X - label.Width * .5, center.Y - label.Height * .5 - .5));
    }
    internal Waypoint? DragPreview;
    void FlightRoute(Flight g, int selected, double? time)
    {
        bool active = selected >= 0;
        bool automatic = g.UseMapTint ?? string.Equals(g.Color, Files.Colors[0], StringComparison.OrdinalIgnoreCase);
        string color = active && automatic ? Primary : g.Color;
        double Alt(Waypoint w) => w.Agl ? w.Alt + terrain.Data.Height(w.Pos) : Max(terrain.Data.Height(w.Pos), w.Alt);
        Waypoint At(int i)=>i==selected && DragPreview!=null?DragPreview:g.Points[i];
        int count=g.Points.Count;
        Span<Point> pts=count<=64?stackalloc Point[count]:new Point[count];
        Span<Point> pins=count<=64?stackalloc Point[count]:new Point[count];
        pins.Clear();
        for(int i=0;i<count;i++)
        {
            var w=At(i);
            pts[i]=camera.Project(w.Pos,Alt(w));
        }
        var leader = g.Units.FirstOrDefault();
        // Imported projects may only have a route and a type, without a parked position.
        bool atStart = time == null && leader is {Location:null} && pts.Length>0 && g.Category!="static" && Inside(pts[0]);
        if(atStart)Reserve(pts[0],18);
        for (int i = 0; i < pts.Length; i++)
        {
            if (i > 0) Segment(pts[i - 1], pts[i], color, secondary: !active);
            if (camera.Three) Stem(pts[i], camera.Project(At(i).Pos), color);
        }
        for (int i = 0; i < pts.Length; i++)
        {
            if (!Inside(pts[i])) continue;
            pins[i] = Node(pts[i], g.PointLabel(i), color, selected == i, small: !active, defer: true);
            WaypointHits?.Add((pins[i], g, i));
        }
        PaintNodes();
        if(atStart)
        {
            var d = pts[Min(1,pts.Length-1)]-pts[0];
            double startAngle = d.LengthSquared>0 ? Atan2(d.X,-d.Y)/Nav.Rad : (leader!.Course??0)-Atan2(camera.SinR,camera.CosR)/Nav.Rad;
            SymbolPainter.DrawSymbol(dc,pts[0],UnitSymbols.Resolve(g.Category,leader!.Type),startAngle,SymbolPainter.SideColor(g.Side));
        }
        if (time != null && g.Category!="static")
        {
            var legs = g.Plan();
            var w = Flight.At(legs, time.Value);
            var i = Array.FindIndex(legs, l => l.T > time);
            i = i < 0 ? legs.Length - 1 : Max(1, i);
            var p = camera.Project(w.Pos, Alt(w));
            var d = pts[Min(pts.Length - 1, i)] - pts[Max(0, i - 1)];
            if (Inside(p))
            {
                var symbol = UnitSymbols.Resolve(g.Category,leader?.Type ?? "");
                var bearing = d.LengthSquared>0 ? Atan2(d.X,-d.Y)/Nav.Rad : (leader?.Course ?? 0)-Atan2(camera.SinR,camera.CosR)/Nav.Rad;
                SymbolPainter.DrawSymbol(dc,p,symbol,bearing,color,active);
                Reserve(p,active ? 24 : 20); Badge(p, g.Name, color, current: active);
            }
        }
        if (active)
            for (int i = 0; i < pts.Length; i++)
                if (g.Points[i].Name.Length > 0 && safe.Contains(pts[i])) PlaceName(pins[i], g.Points[i].Name, waypoint: true);
        foreach (var m in g.Marks) Badge(camera.Project(new(m.Lat, m.Lon)), m.Label, Gold);
    }
}
