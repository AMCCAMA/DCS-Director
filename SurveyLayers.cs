using static System.Math;
using static Director.Ink;
namespace Director;
public readonly record struct Spot(Geo At, double Height, double Priority, bool High);

public static class SpotHeights
{
    public static Spot[] Select(View view, int n, float[] h)
    {
        int step = Max(1, (n - 1) / 144);
        var choices = new List<Spot>();
        int radius = step * 6;
        double scale = view.Width / (n - 1);
        int[] dirs = [radius, n * radius, (n + 1) * radius, (n - 1) * radius];
        for (int j = radius; j < n - radius; j += step) for (int i = radius; i < n - radius; i += step)
            {
                int k = j * n + i;
                double z = h[k];
                if (z <= 1) continue;
                double crest = 0, trough = 0, curve = 0;
                foreach (int d in dirs)
                {
                    double a = z - h[k - d], b = z - h[k + d]; curve += a + b;
                    crest = Max(crest, Min(a, b)); trough = Max(trough, Min(-a, -b));
                }
                bool high = curve > 0;
                double score = (high ? crest : trough) + Abs(curve) * .11;
                if (score < Max(6, view.Width * .003)) continue;
                // Only keep local maxima/minima along a cross-section. These are
                // sampled high and low points, not names or surveyed summits.
                if (!dirs.Any(d => high ? h[k] >= h[k - d / 6] && h[k] >= h[k + d / 6] : h[k] <= h[k - d / 6] && h[k] <= h[k + d / 6])) continue;
                choices.Add(new(view.Offset((i - n / 2) * scale, (n / 2 - j) * scale), z, score, high));
            }
        var result = new List<Spot>();
        double min = view.Width * .071;
        foreach (var s in choices.OrderByDescending(s => s.Priority))
        {
            if (result.Any(t => Abs(t.At.Lat - s.At.Lat) * Nav.M < min && Abs(t.At.Lon - s.At.Lon) * Nav.XScale(view.Center.Lat) < min * 1.25)) continue;
            result.Add(s); if (result.Count == 64) break;
        }
        return result.ToArray();
    }
}

public sealed class Profile
{
    public Geo? A, B;
    readonly Geo[] pts = new Geo[769];
    readonly double[] heights = new double[769];
    double dist, lo, hi;
    int cursor = 384;
    Rect box;
    internal Rect Bounds => box;
    public void Clear() { A = B = null; box = Rect.Empty; }
    public void Add(Geo p, Elevation data)
    {
        if (!A.HasValue || B.HasValue) { Clear(); A = p; return; }
        if (Nav.Inverse(A.Value, p).Item1 < 1) return;
        B = p; cursor = 384; Rebuild(data);
    }
    public void Rebuild(Elevation data)
    {
        if (A is not Geo a || B is not Geo b) return;
        dist = Nav.Inverse(a, b).Item1;
        for (int i = 0; i < pts.Length; i++)
        {
            double t = i / (double)(pts.Length - 1);
            pts[i] = new Geo(a.Lat + (b.Lat - a.Lat) * t, a.Lon + (b.Lon - a.Lon) * t);
            heights[i] = data.Height(pts[i]);
        }
        lo = heights.Min(); hi = heights.Max();
    }
    public bool Track(Point p)
    {
        if (!B.HasValue || !box.Contains(p)) return false;
        cursor = Clamp((int)Round((p.X - box.X - 17) / (box.Width - 34) * (pts.Length - 1)), 0, pts.Length - 1);
        return true;
    }
    static void Dot(DrawingContext dc, Point p, string name)
    {
        dc.DrawEllipse(Ink.B("#0863F8"),new Pen(Ink.B("#FFFFFF"),2),p,14,14);
        Text(dc,name,p.X-5,p.Y-10,14,"#FFFFFF",true);
    }
    public void Draw(DrawingContext dc, CameraView cam, double w, double h, double bottom=0)
    {
        if (A is not Geo a) return;
        if (B is not Geo b) { Dot(dc, cam.Project(a), "A"); return; }
        var line = new StreamGeometry();
        using (var g = line.Open())
        {
            g.BeginFigure(cam.Project(pts[0], heights[0]), false, false);
            for (int i = 1; i < pts.Length; i++) g.LineTo(cam.Project(pts[i], heights[i]), true, true);
        }
        dc.DrawGeometry(null, new Pen(Ink.B("#FCFFFFFF"), 6), line);
        dc.DrawGeometry(null, new Pen(Ink.B("#0965F8"), 3.4), line);
        Dot(dc, cam.Project(a), "A"); Dot(dc, cam.Project(b), "B");
        dc.DrawEllipse(Ink.B("#0965F8"), new Pen(Ink.B("#FFFFFF"), 3), cam.Project(pts[cursor], heights[cursor]), 7, 7);
        double panel = Min(w - 190, 1040);
        if (panel < 245 || h < 260) return;
        box = new(Min((w - panel) / 2, w - panel - 68), h - 189 - bottom, panel, 176);
        dc.DrawRoundedRectangle(Ink.B("#FCFFFFFF"),new Pen(Ink.B("#E5EDF5"),1),box,20,20);
        double l = box.Left + 17, r = box.Right - 17, y = box.Top;
        string label = panel < 535
            ? Ui.F($"剖面   A → B   {dist / 1000:0.00} km   ·   高差 {hi - lo:0.0} m")
            : Ui.F($"地形剖面     A → B   {dist / 1000:0.00} km    ·    低 {lo:0.0} m    高 {hi:0.0} m    ·    高差 {hi - lo:0.0} m");
        Text(dc,label,l+4,y+13,15,"#10223E",true,panel-110);
        Text(dc,Ui.T("Esc  退出"),r-64,y+15,13,"#52657F");
        double X(int i) => l + (r - l) * i / (pts.Length - 1);
        double Y(int i) => y + 132 - (heights[i] - lo) / Max(hi - lo, 1) * 73;
        for (int i = 0; i <= 4; i++) Line(dc, new(l, y + 59 + i * 18.25), new(r, y + 59 + i * 18.25), "#D0DBEA", 1);
        var profile = new StreamGeometry();
        using (var g = profile.Open())
        {
            g.BeginFigure(new(l, y + 133), true, true);
            for (int i = 0; i < pts.Length; i++) g.LineTo(new(X(i), Y(i)), true, true);
            g.LineTo(new(r, y + 133), true, true);
        }
        dc.DrawGeometry(new LinearGradientBrush(Ink.B("#9EBADEFF").Color,Ink.B("#18C5E2FF").Color,90),new Pen(Ink.B("#1069E7"),1.8),profile);
        Line(dc,new(X(cursor),y+48),new(X(cursor),y+135),"#1F5CDF",1.5);
        dc.DrawEllipse(Ink.B("#0965F8"),new Pen(Ink.B("#FFFFFF"),2),new(X(cursor),Y(cursor)),6,6);
        Text(dc, Ui.F($"距 A   {dist * cursor / (pts.Length - 1) / 1000:F2} km     海拔   {heights[cursor]:F1} m     {pts[cursor]}"), l+4,y+142,14,"#18497E",false,panel-42);
    }
}
