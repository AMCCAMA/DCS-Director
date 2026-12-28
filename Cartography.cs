using System.Windows.Media.Media3D;
using static System.Math;
namespace Director;
public static class Ink
{
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string,SolidColorBrush> brushes=new();
    public static SolidColorBrush B(string hex)
    {
        if (brushes.TryGetValue(hex, out var brush)) return brush;
        var c = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); c.Freeze(); brushes[hex] = c; return c;
    }
    public const string White = "#EDF5FB", Muted = "#9AB3C8", Aqua = "#57E4CA", Gold = "#FFD083", Panel = "#101F30", Back = "#0A1421", Box = "#1B3045";
    public static FormattedText Label(string text, double size, string color = White, bool heavy = false, double limit = 0)
    {
        var t = new FormattedText(text, CultureInfo.GetCultureInfo("zh-CN"), FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, heavy ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal),
            size, B(color), 1);
        if (limit > 0) { t.MaxTextWidth = limit; t.MaxLineCount = 1; t.Trimming = TextTrimming.CharacterEllipsis; }
        return t;
    }
    [ThreadStatic] static Dictionary<(string, double, string, double), FormattedText>? captions;
    internal static FormattedText PinLabel(string text, double size, string color, double limit)
    {
        var cache = captions ??= new();
        var key = (text, size, color, limit);
        if (cache.TryGetValue(key, out var found)) return found;
        if (cache.Count >= 2048) cache.Clear();
        return cache[key] = Label(text, size, color, true, limit);
    }
    public static void Text(DrawingContext dc, string value, double x, double y, double size, string color = White, bool heavy = false, double limit = 0)
    {
        dc.DrawText(Label(value, size, color, heavy, limit), new(x, y));
    }
    [ThreadStatic] static Dictionary<(string,double), Pen>? strokes;
    public static void Line(DrawingContext dc, Point a, Point b, string color, double width)
    {
        strokes ??= new();
        if (!strokes.TryGetValue((color,width),out var pen))
        {
            if (strokes.Count >= 512) strokes.Clear();
            pen = new Pen(B(color),width) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze(); strokes[(color,width)] = pen;
        }
        dc.DrawLine(pen,a,b);
    }
}
public sealed class CameraView(View view, double width, double height, double rotation, double pitch, double exaggerate, Elevation data, View? extent = null)
{
    // At oblique angles use a real perspective projection. Ease back to an
    // orthographic lens for plan work and very close/wide surveys. The upper
    // edge must stay below the horizon, including in tall/narrow windows.
    internal static double Lens(double metres, double aspect, double angle, double vertical)
    {
        if (angle>=48*Nav.Rad || metres<=2700 || metres>=350000) return 0;
        double tilt=Clamp((48-angle/Nav.Rad)/13,0,1);
        double zoom=Min(Clamp((metres-2700)/10000,0,1),Clamp((350000-metres)/180000,0,1));
        double aperture=Min(.44, .34*Tan(angle)/Max(.1,aspect));
        double k=Min(aperture*tilt*zoom,metres*Sin(angle)/(9000*vertical));
        return k<.017 ? 0 : k;
    }
    internal readonly double Aperture = Lens(view.Width,height/width,pitch,exaggerate);
    double InverseDistance => 2*Aperture/view.Width;
    public readonly double Scale = width / view.Width;
    public readonly double Z = data.Height(view.Center);
    internal Elevation? Fine { get; set; }
    internal Elevation Surface=>Fine??data;
    public readonly double SinR = Sin(rotation), CosR = Cos(rotation), SinP = Sin(pitch), CosP = Cos(pitch);
    public bool Three => pitch < PI / 2 - .0001;
    public Point Project(Geo p, double? alt = null)
    {
        double x = view.X(p), y = view.Y(p), h = Three ? ((alt ?? Surface.Height(p)) - Z) * exaggerate : 0;
        double forward=x*SinR+y*CosR;
        double k = Scale/Max(.02, 1+(forward*CosP-h*SinP)*InverseDistance);
        return new(width * .5 + k * (x * CosR - y * SinR), height * .5 - k * (forward * SinP + h * CosP));
    }
    public Geo From(double dx, double dy)
    {
        double x = dx / Scale, y = -dy / (Scale * SinP);
        double q = 1/Max(.02,1-y*CosP*InverseDistance);
        return view.Offset(q*(x * CosR + y * SinR),q*(y * CosR - x * SinR));
    }
    // Intersection with a plane at the supplied physical altitude. The
    // fixed-height ray is also used for oblique zoom and drag anchoring.
    internal Geo OnPlane(double dx,double dy,double altitude)
    {
        var flat=From(dx,dy);
        if(!Three)return flat;
        double h=(altitude-Z)*exaggerate/SinP;
        double scale=1-h*InverseDistance;
        return view.Offset(view.X(flat)*scale-h*SinR*CosP,view.Y(flat)*scale-h*CosR*CosP);
    }
    public Geo Unproject(Point p)
    {
        var pos = From(p.X - width * .5, p.Y - height * .5);
        if (!Three) return pos;
        // Walk the camera ray from the foreground to find the visible ground.
        // A ray is linear in true altitude. Use the same parametric line for
        // the frustum clip and the search for the foremost intersection.
        double e0=view.X(pos),n0=view.Y(pos);
        double parallax=InverseDistance*exaggerate/SinP;
        double m=exaggerate*CosP/SinP;
        double de=-SinR*m-e0*parallax, dn=-CosR*m-n0*parallax;
        var start = Max(9000, Z + 2200);
        if(parallax>0)start=Min(start,Z+.999/parallax);
        // Inland water and depressions in the DCS Syria theatre can be below MSL.
        double bottomLimit = Surface.Local == null ? 0 : -1000;
        // Intersect the ray with the actual displayed patch, especially when
        // zoomed into a narrow valley. Off-map ridges must not intercept a click.
        if ((Fine?.Region??extent) is {} limits)
        {
            double Clip(double origin, double rate)
            {
                if (Abs(rate) < 1e-9) return double.PositiveInfinity;
                double enter = Z + (-CopySign(limits.Width * .5, rate) - origin) / rate;
                bottomLimit = Max(bottomLimit, enter);
                return Z + (CopySign(limits.Width * .5, rate) - origin) / rate;
            }
            start = Min(start, Clip(limits.X(pos), de * Nav.XScale(limits.Center.Lat) / Nav.XScale(view.Center.Lat)));
            start = Min(start, Clip(limits.Y(pos), dn));
        }
        if (start < bottomLimit) return pos;
        double inc = Max(.4, (start - bottomLimit) / 400);
        Geo At(double altitude) => view.Offset(e0+de*(altitude-Z),n0+dn*(altitude-Z));
        for (double h = start; ; h = Max(bottomLimit, h - inc))
        {
            pos = At(h);
            if (Surface.Height(pos) < h) { if (h <= bottomLimit) return pos; continue; }
            double bottom = h, top = Min(start, h + inc);
            for (int i = 0; i < 11; i++)
            {
                double mid = (bottom + top) * .5;
                if (Surface.Height(At(mid)) >= mid) bottom = mid; else top = mid;
            }
            return At(bottom);
        }
    }
    internal void Camera(Terrain t, ProjectionCamera camera)
    {
        var dir = new Vector3D(SinR * CosP, CosR * CosP, -SinP);
        var up = new Vector3D(SinR * SinP, CosR * SinP, CosP);
        // Keep WPF's single-precision camera math near the origin. Subtracting
        // metre-sized directions at a range of many million metres loses yaw.
        var unit = 1 / t.Bounds.Width;
        var at = new Point3D(-view.X(t.Bounds.Center) * unit, -view.Y(t.Bounds.Center) * unit, Z * exaggerate * unit);
        double d = Aperture>0 ? unit/InverseDistance : 3 + 30000 * exaggerate * unit;
        camera.Position = at - dir * d; camera.LookDirection = dir * d; camera.UpDirection = up;
        if (camera is PerspectiveCamera lens) lens.FieldOfView = 2*Atan(Aperture)/Nav.Rad;
        else ((OrthographicCamera)camera).Width=view.Width*unit;
        camera.NearPlaneDistance = Min(.01,d*.015); camera.FarPlaneDistance = 2*d+2;
    }
}
public sealed partial class Chart(DrawingContext dc, CameraView camera, View view, double width, double height, double factor, Terrain terrain)
{
    readonly List<Rect> occupied = [];
    bool Inside(Point p) => p.X >= 0 && p.X < width && p.Y >= 0 && p.Y < height;
    public void Ground(string style, bool moving = false, bool overlayOnly = false)
    {
        var center = camera.Project(terrain.Bounds.Center);
        double size = terrain.Bounds.Width * camera.Scale;
        double horizontal = size * Nav.XScale(view.Center.Lat) / Nav.XScale(terrain.Bounds.Center.Lat);
        horizontal *= terrain.Texture.PixelWidth / (terrain.Texture.PixelWidth - 1.0);
        size *= terrain.Texture.PixelHeight / (terrain.Texture.PixelHeight - 1.0);
        if (!overlayOnly) dc.DrawImage(terrain.Flat, new(center.X - horizontal * .5, center.Y - size * .5, horizontal, size));
        if (moving) return;
        if (terrain.CityCount == 0) foreach (var h in terrain.Houses)
            {
                var p = camera.Project(h.At); if (!Inside(p)) continue;
                double w = Max(1, h.Width * camera.Scale), d = Max(1, h.Depth * camera.Scale);
                dc.PushTransform(new RotateTransform(h.Angle / Nav.Rad, p.X, p.Y));
                dc.DrawRectangle(Ink.B("#D6E8C99C"), w > 4 ? new Pen(Ink.B("#77402E21"), .85) : null, new(p.X - w * .5, p.Y - d * .5, w, d)); dc.Pop();
            }
        if (style != "grid") return;
        int zone = Nav.Zone(view.Center);
        double every = view.Width switch { < 12000 => 1000, < 60000 => 5000, < 130000 => 10000, < 390000 => 25000, _ => 100000 };
        var (x, y) = Nav.Utm(view.Center, zone);
        double d1 = view.Width * Max(1, height / width) * .9;
        var m = (zone * 6 - 183, 0d, view.Center.Lat < 0 ? 10000000d : 0d);
        for (int axis = 0; axis < 2; axis++)
        {
            double a0 = axis == 0 ? x : y, b0 = axis == 0 ? y : x;
            for (double a = Floor((a0 - d1) / every) * every; a < a0 + d1; a += every)
            {
                Point? prev = null; bool shown = false;
                for (int i = 0; i <= 42; i++)
                {
                    double b = b0 - d1 + i * 2 * d1 / 42;
                    var p = camera.Project(axis == 0 ? Nav.Unproject(a, b, m) : Nav.Unproject(b, a, m));
                    if (prev.HasValue) Ink.Line(dc, prev.Value, p, "#52E4F2FF", factor * .85);
                    if (Inside(p) && !shown) { Ink.Text(dc, $"{a / 1000:0}", p.X + 3, p.Y + 4, 10 * factor); shown = true; }
                    prev = p;
                }
            }
        }
    }
    public void Pin(Point p, string text, string color, bool nudge = false, bool offset = false)
    {
        if (!Inside(p)) return;
        if(factor==1)
        {
            if(nudge)PlaceName(p,text);
            else Badge(p,text,color,offset);
            return;
        }
        var label = Ink.PinLabel(text, 12 * factor, color, 220 * factor);
        var r = new Rect(p.X + 6 * factor, p.Y - 11 * factor, label.Width + 12 * factor, 23 * factor);
        if (r.Right >= width) r.X = p.X - r.Width - 7 * factor;
        if (offset)
        {
            var anchor = r.Y;
            for (int k = 0; k <= 12; k++)
            {
                r.Y = anchor + (k % 2 == 0 ? 1 : -1) * ((k + 1) / 2) * 33 * factor;
                if (r.Y < 6 || r.Bottom > height - 5 || occupied.Any(b => b.IntersectsWith(r)))
                {
                    if (k == 12) return;
                    continue;
                }
                if (k != 0) Ink.Line(dc, p, new(r.X > p.X ? r.X : r.Right, r.Y + r.Height * .5), color, 1);
                break;
            }
        }
        if (nudge)
        {
            if (r.Y < 5 || r.Bottom > height - 7 || r.X < 4 || CoversRoute(r) || occupied.Any(b => b.IntersectsWith(r) || b.Contains(p))) return;
            dc.DrawEllipse(Ink.B(color), new Pen(Ink.B(Ink.Back), factor), p, 3 * factor, 3 * factor);
        }
        dc.DrawRoundedRectangle(Ink.B("#CF0B1824"), null, r, 4 * factor, 4 * factor);
        dc.DrawText(label, new(r.X + 6 * factor, r.Y + 2.5 * factor)); r.Inflate(5 * factor, 4 * factor); occupied.Add(r);
    }
    public void Elevations(Spot[] candidates)
    {
        int count = 0;
        // Bridge approaches can be local maxima. Leave room to see the
        // join itself, especially when the camera is nearly parallel to it.
        var spans = terrain.Decks.Where(d=>d.Half*camera.Scale>1.25)
            .Select(d=>(a:camera.Project(d.A,d.HeightA), b:camera.Project(d.B,d.HeightB),
                margin:(d.Half+.6)*camera.Scale+4)).ToArray();
        bool OverDeck(Rect box)
        {
            foreach (var (a,b,pad) in spans)
            {
                var r=box; r.Inflate(pad,pad);
                if (Min(a.X,b.X)>r.Right || Max(a.X,b.X)<r.Left ||
                    Min(a.Y,b.Y)>r.Bottom || Max(a.Y,b.Y)<r.Top) continue;
                var v=b-a;
                double x=r.X+r.Width*.5-a.X, y=r.Y+r.Height*.5-a.Y;
                if (Abs(x*v.Y-y*v.X)*2 <= r.Width*Abs(v.Y)+r.Height*Abs(v.X)) return true;
            }
            return false;
        }
        foreach (var s in candidates)
        {
            var p = camera.Project(s.At, s.Height);
            if (p.X < 40 || p.X > width - 92 || p.Y < 80 || p.Y > height - 80) continue;
            var rect = new Rect(p.X - 10, p.Y - 11, 80, 23);
            bool offset=OverDeck(rect);
            if (offset)
            {
                bool found=false;
                for (int i=0; i<4; i++)
                {
                    double x=i<2 ? 0 : (i==2 ? -68 : 68);
                    double y=i<2 ? (i==0 ? -44 : 44) : 0;
                    rect=new Rect(p.X+x-40,p.Y+y-11,80,23);
                    if (rect.Left<4 || rect.Right>width-4 || OverDeck(rect) || occupied.Any(o=>o.IntersectsWith(rect))) continue;
                    found=true; break;
                }
                if (!found) continue;
            }
            var reserve = rect; reserve.Inflate(27, 35);
            if (occupied.Any(o => o.IntersectsWith(reserve))) continue;
            if (camera.Three)
            {
                var visible = camera.Unproject(p);
                if (Abs(visible.Lat - s.At.Lat) * Nav.M + Abs(visible.Lon - s.At.Lon) * Nav.XScale(s.At.Lat) > Max(8, view.Width / 500)) continue;
            }
            string color = s.High ? "#FFDE9F" : "#9BEBFF";
            if (offset)
            {
                var end = new Point(Clamp(p.X,rect.Left,rect.Right),Clamp(p.Y,rect.Top,rect.Bottom));
                Ink.Line(dc,p,end,"#B40A1922",2.5);
                Ink.Line(dc,p,end,color,1);
                dc.DrawEllipse(Ink.B(color),null,p,2,2);
            }
            dc.DrawRoundedRectangle(Ink.B("#AA0A1922"), null, rect, 5, 5);
            Ink.Text(dc, (s.High ? "▲ " : "▼ ") + $"{s.Height:0} m", rect.X+4, rect.Y+3, 11.5, color, true);
            occupied.Add(rect);
            if (++count >= Clamp((int)(width * height / 125000), 3, 22)) break;
        }
    }
    // A waypoint at the current unit position still needs its own readable number.
    internal void Number(Point p, string text, string color, bool leader = false, bool selected = false, DrawingContext? labels = null)
    {
        if (!Inside(p)) return;
        if(factor==1){Node(p,text,color,selected,leader);return;}
        var label = Ink.PinLabel(text, 11 * factor, selected ? Ink.Back : color, 0);
        var r = Max((selected ? 14 : 11) * factor, label.Width / 2 + 3 * factor);
        Point center = p;
        Rect rect = default;
        for (int i = leader ? 1 : 0; i <= 40; i++)
        {
            if (i > 0)
            {
                double angle = (i - 1) * PI / 4;
                double shift = (29 + 25 * ((i - 1) / 8)) * factor;
                center = new(p.X + Sin(angle) * shift, p.Y - Cos(angle) * shift);
            }
            rect = new(center.X-r,center.Y-r,2*r,2*r);
            if (rect.Left >= 0 && rect.Right <= width && rect.Top >= 0 && rect.Bottom <= height && !occupied.Any(b => b.IntersectsWith(rect))) break;
            if (i == 40) { center = p; rect = new(p.X-r,p.Y-r,2*r,2*r); }
        }
        if (center != p)
        {
            Ink.Line(dc,p,center,Ink.Back,3*factor); Ink.Line(dc,p,center,color,1.4*factor);
            dc.DrawEllipse(Ink.B(color),null,p,3*factor,3*factor);
        }
        labels ??= dc;
        labels.DrawEllipse(Ink.B(selected ? color : Ink.Back),new Pen(Ink.B(color),1.8*factor),center,r,r);
        labels.DrawText(label,new(center.X-label.Width/2,center.Y-label.Height/2));
        occupied.Add(rect);
    }
    internal void Runways(Gazetteer g, bool names, List<(Rect box,Airfield field)>? hits = null)
    {
        hits?.Clear();
        if (view.Width >= 850000) return;
        foreach (var field in g.Airports)
        {
            if (Abs(view.X(field.Center)) > view.Width + 7000 || Abs(view.Y(field.Center)) > 3*view.Width + 7000) continue;
            var center = camera.Project(field.Center);
            foreach (var r in field.Runways)
            {
                var a = camera.Project(r.Start); var b = camera.Project(r.End);
                if ((a-b).Length < 45*factor) continue;
                Tag(a,b,r.EndA); Tag(b,a,r.EndB);
            }
            if (Inside(center) && (names || view.Width < 30000))
            {
                int old = occupied.Count;
                if(factor==1)Badge(center,field.DisplayName,"#D7F0FF",true,airport:true);
                else Pin(center, "✈ " + field.DisplayName,"#CDF1FF",view.Width >= 50000, view.Width < 50000);
                if (occupied.Count > old) hits?.Add((occupied[^1],field));
            }
            void Tag(Point p, Point opposite, string number)
            {
                if (!Inside(p)) return;
                Vector dir = p-opposite; dir.Normalize();
                var label = Ink.PinLabel(number,12*factor,"#ECFBFF",0);
                double w = label.Width + 12*factor, h = 22*factor;
                if (width < w+6 || height < h+6) return;
                var origin = p+dir*(w*.5+9*factor);
                for (int i=0;i<13;i++)
                {
                    var q = origin + new Vector(-dir.Y,dir.X)*((i%2==0?1:-1)*((i+1)/2)*Max(w,h));
                    var rect = new Rect(Clamp(q.X-w/2,3,width-w-3),Clamp(q.Y-h/2,3,height-h-3),w,h);
                    if (factor==1 && !Free(rect) || factor!=1 && i < 12 && occupied.Any(b=>b.IntersectsWith(rect))) continue;
                    Ink.Line(dc,p,new(rect.X+w/2,rect.Y+h/2),"#CEEDFF",1.3*factor);
                    dc.DrawRoundedRectangle(Ink.B("#F2122A40"),new Pen(Ink.B("#A2D9EE"),factor),rect,4*factor,4*factor);
                    dc.DrawText(label,new(rect.Left+6*factor,rect.Y+(h-label.Height)/2));
                    occupied.Add(rect); hits?.Add((rect,field)); break;
                }
            }
        }
    }
    public void Towns(Gazetteer g, bool names, bool moving = false)
    {
        if (!names) return;
        if (factor==1) { LocalNames(g,moving); return; }
        foreach (var t in g.Towns)
        {
            if (Abs(view.X(t.At)) > view.Width * 1.6 || Abs(view.Y(t.At)) > view.Width * 2) continue;
            var p = camera.Project(t.At); if (!Inside(p)) continue;
            if (terrain.Data.Local != null && terrain.Data.ClassAt(t.At) == 0) continue;
            Pin(p, t.DisplayName, "#FFF0CD", true);
            if (occupied.Count > (moving ? 28 : 100)) break;
        }
    }
    public void Route(Flight g, int selected = -1, double? time = null)
    {
        if(factor==1){FlightRoute(g,selected,time);return;}
        double Alt(Waypoint w) => w.Agl ? w.Alt + terrain.Data.Height(w.Pos) : Max(terrain.Data.Height(w.Pos), w.Alt);
        var pts = g.Points.Select(w => camera.Project(w.Pos, Alt(w))).ToList();
        for (int i = 1; i < pts.Count; i++)
        {
            Ink.Line(dc, pts[i - 1], pts[i], "#BB061520", 5 * factor);
            Ink.Line(dc, pts[i - 1], pts[i], g.Color, 2.6 * factor);
        }
        // Departure and arrival can coincide. Draw every leader below every number.
        var numbers = new DrawingGroup();
        using (var labels = numbers.Open())
        {
            for (int i = 0; i < pts.Count; i++)
            {
                var p = pts[i];
                if (camera.Three) Ink.Line(dc, p, camera.Project(g.Points[i].Pos), "#9AF5FEFF", factor);
                Number(p, g.PointLabel(i), g.Color, selected: i == selected, labels: labels);
            }
        }
        dc.DrawDrawing(numbers);
        foreach (var m in g.Marks) Pin(camera.Project(new(m.Lat, m.Lon)), m.Label, Ink.White);
        if (time != null)
        {
            var w = Flight.At(g.Plan(), time.Value);
            var p = camera.Project(w.Pos, Alt(w));
            dc.DrawEllipse(Ink.B(g.Color), new Pen(Ink.B(Ink.White), 2 * factor), p, 6 * factor, 6 * factor);
            Pin(p, g.Name, g.Color, offset: true);
        }
    }
    public void ScaleBar(bool nautical=false)
    {
        double target = view.Width * .17/(nautical?1852:1), scale = Pow(10, Floor(Log10(target)));
        double d = scale * (target / scale >= 5 ? 5 : target / scale >= 2 ? 2 : 1);
        string label=nautical?$"{d:g} NM":d>=1000?$"{d/1000:g} km":$"{d:g} m";
        if(nautical)d*=1852;
        double x = 18 * factor, y = height - 19 * factor;
        Ink.Line(dc, new(x, y), new(x + camera.Scale * d, y), Ink.Back, 6 * factor);
        Ink.Line(dc, new(x, y), new(x + camera.Scale * d, y), Ink.White, 2 * factor);
        Pin(new(x - 4 * factor, y - 17 * factor), label, Ink.White);
    }
}
