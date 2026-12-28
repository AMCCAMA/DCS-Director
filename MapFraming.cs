using static System.Math;
namespace Director;

// Camera bookmarks only. They never place a unit or alter the flight plan.
internal sealed record LandscapeView(string Name, string Region, Geo Center, double Span, int Yaw, int Pitch, string Label)
{
    internal static readonly LandscapeView[] All =
    [
        new("ridge", "Caucasus", new(42.942, 42.183), 22300, 322, 31, "高加索山脊"),
        new("valley", "Caucasus", new(42.735, 42.066), 30500, 4, 30, "恩古里河谷"),
        new("mountains", "Syria", new(34.161, 36.191), 38700, 22, 34, "叙利亚山地"),
        new("river", "Syria", new(35.918, 38.319), 57000, 0, 35, "幼发拉底河"),
        new("hajar", "PersianGulf", new(25.567, 56.175), 32000, 322, 32, "哈杰尔山脉"),
        new("delta", "PersianGulf", new(25.24, 55.304), 19900, 33, 34, "迪拜河口"),
        new("guam", "MarianaIslands", new(13.375, 144.702), 20400, 15, 33, "关岛"),
        new("saipan", "MarianaIslands", new(15.185, 145.714), 20100, 331, 38, "塞班岛"),
        new("saipan44", "MarianasWWII", new(15.185, 145.714), 20100, 331, 38, "塞班岛 · 二战"),
        new("guam44", "MarianasWWII", new(13.375, 144.702), 20400, 15, 33, "关岛 · 二战")
    ];
    internal static LandscapeView[] In(string? region) => All.Where(c => c.Region == region).ToArray();
}

public sealed partial class MapPane
{
    internal Rect WorkArea
    {
        get
        {
            var p = WorkspaceInsets;
            double w = Max(1, ActualWidth), h = Max(1, ActualHeight);
            return w - p.Left - p.Right < 180 || h - p.Top - p.Bottom < 150
                ? new(0, 0, w, h) : new(p.Left, p.Top, w - p.Left - p.Right, h - p.Top - p.Bottom);
        }
    }
    internal void FitMarkers(IEnumerable<Geo> points) =>
        FrameMarkers(points.Select(p => (p, 0d, true)).ToArray());
    internal void LocateAt(View view, double altitude = 0, bool agl = true)
        => FrameMarkers([(view.Center, altitude, agl)], minimum: view.Width);
    // Frame the projected symbols in the part of the map between the floating
    // panels. Do this only on an explicit locate / fit. Free camera motion,
    // measurement hit testing and print framing must not inherit this offset.
    internal void FrameMarkers((Geo at, double alt, bool agl)[] points, Geo[]? taskPoints = null, double minimum = 3200)
    {
        var rect = WorkArea;
        var flat = View.Fit(points.Select(p => p.at), rect.Width / rect.Height);
        if (points.Length == 0 || ActualWidth <= 1 || ActualHeight <= 1 || Atlas == null)
        {
            Go(flat, taskPoints: taskPoints); return;
        }
        double w = ActualWidth, h = ActualHeight;
        double pitch = Depth ? 36 * Nav.Rad : PI / 2;
        double span = Max(minimum, points.Length > 1 ? flat.Width * w / rect.Width : 0);
        var seed = flat with { Width = Min(span, 1700000) };
        // Never read uncached server tiles on the UI thread.
        var data = Scene?.Data ?? Atlas.Slice(flat.Center, flat.Width, 0);
        var markers = points.Select(p =>
        {
            double z = Depth ? data.Height(p.at) : 0;
            return (p.at, alt: p.agl ? p.alt + z : Max(z, p.alt), z);
        }).ToArray();
        var aim = new Point(rect.X + rect.Width * .5, rect.Y + rect.Height * .5);
        double targetW = Max(80, rect.Width - Max(100, rect.Width * .17));
        double targetH = Max(80, rect.Height - Max(100, rect.Height * .18));
        var best = seed;
        double cost = double.MaxValue;
        for (int n = 0; n < 9; n++)
        {
            var cam = new CameraView(seed, w, h, 0, pitch, Vertical, data);
            Rect bounds = Rect.Empty;
            foreach (var mark in markers)
            {
                bounds.Union(cam.Project(mark.at, mark.alt));
                if (Depth) bounds.Union(cam.Project(mark.at, mark.z));
            }
            var mid = new Point(bounds.X + bounds.Width * .5, bounds.Y + bounds.Height * .5);
            double ratio = Max(bounds.Width / targetW, bounds.Height / targetH);
            var error = mid - aim;
            double value = error.Length + Max(0, ratio - 1) * w + Max(0, 1 - ratio) * 50;
            if (value < cost) { cost = value; best = seed; }
            double size = Clamp(seed.Width * Clamp(ratio, .5, 2.5), minimum, 1700000);
            if (error.Length < .8 && Abs(size - seed.Width) < seed.Width * .002) break;
            // Screen north is up. Positive Y error requires looking south.
            var center = seed.Offset((error.X * (seed.Width / w) - (size - seed.Width) * (aim.X - w * .5) / w) * .93,
                (-error.Y * (seed.Width / w) + (size - seed.Width) * (aim.Y - h * .5) / w) * .93 / Sin(pitch));
            seed = new(center, size);
        }
        Go(best, taskPoints: taskPoints);
    }
}
