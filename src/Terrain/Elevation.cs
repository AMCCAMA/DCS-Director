
using System.IO.Compression;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using static System.Math;
namespace Director;

internal static class HeightFilter
{
    // Hermite slopes on either side of each node agree. Limit slopes at extrema
    // so a ridge or a shoreline cannot overshoot the input range.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static double Slope(double left, double right)
    {
        if (left * right <= 0) return 0;
        return CopySign(Min(Abs((left + right) * .5), 2 * Min(Abs(left), Abs(right))), left);
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static double Interp(double a, double b, double c, double d, double t)
    {
        double delta = c - b, m = Slope(b - a, delta), n = Slope(delta, d - c);
        return b + t * (m + t * (3 * delta - 2 * m - n + t * (m + n - 2 * delta)));
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static double Row<T>(T[] v, int k, double t) where T : unmanaged, INumberBase<T> =>
        Interp(double.CreateChecked(v[k - 1]), double.CreateChecked(v[k]), double.CreateChecked(v[k + 1]), double.CreateChecked(v[k + 2]), t);

    // Evaluate the four monotone Hermite rows in parallel. The final
    // vertical interpolation and the bilinear border use the scalar path.
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static double Lattice(float[] v,int n,double x,double y)
    {
        int i=(int)x,j=(int)y;
        if(!Avx.IsSupported || i<1 || j<1 || i>=n-2 || j>=n-2)return Grid(v,n,n,x,y);
        int start=(j-1)*n+i-1;
        var a=Vector128.Create<float>(v.AsSpan(start,4));
        var b=Vector128.Create<float>(v.AsSpan(start+n,4));
        var c=Vector128.Create<float>(v.AsSpan(start+2*n,4));
        var d=Vector128.Create<float>(v.AsSpan(start+3*n,4));
        var ac=Sse.UnpackLow(a,c);
        var bd=Sse.UnpackLow(b,d);
        var ac2=Sse.UnpackHigh(a,c);
        var bd2=Sse.UnpackHigh(b,d);
        var l=Avx.ConvertToVector256Double(Sse.UnpackLow(ac,bd));
        var m=Avx.ConvertToVector256Double(Sse.UnpackHigh(ac,bd));
        var r=Avx.ConvertToVector256Double(Sse.UnpackLow(ac2,bd2));
        var e=Avx.ConvertToVector256Double(Sse.UnpackHigh(ac2,bd2));
        var delta=r-m;
        var u=Slopes(m-l,delta);
        var w=Slopes(delta,e-r);
        var t=Vector256.Create(x-i);
        var rows=m+t*(u+t*(3*delta-2*u-w+t*(u+w-2*delta)));
        return Interp(rows[0],rows[1],rows[2],rows[3],y-j);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static Vector256<double> Slopes(Vector256<double> left,Vector256<double> right)
    {
        var size=Avx.Min(Vector256.Abs((left+right)*.5),2*Avx.Min(Vector256.Abs(left),Vector256.Abs(right)));
        var signed=size | (left & Vector256.Create(-0d));
        return Vector256.AndNot(signed,Vector256.LessThanOrEqual(left*right,Vector256<double>.Zero));
    }

    public static double Grid<T>(T[] v, int w, int h, double x, double y) where T : unmanaged, INumberBase<T>
    {
        int i = Min(w - 2, (int)x), j = Min(h - 2, (int)y), k = j * w + i;
        x -= i; y -= j;
        if (i < 1 || j < 1 || i >= w - 2 || j >= h - 2)
            return (double.CreateChecked(v[k]) * (1 - x) + double.CreateChecked(v[k + 1]) * x) * (1 - y) +
                   (double.CreateChecked(v[k + w]) * (1 - x) + double.CreateChecked(v[k + w + 1]) * x) * y;
        return Interp(Row(v, k - w, x), Row(v, k, x), Row(v, k + w, x), Row(v, k + 2 * w, x), y);
    }
}
public sealed record Surface(Geo At, int Width, int N, float[] Values)
{
    readonly double xScale = Nav.XScale(At.Lat);
    public double Step => Width / (double)(N - 1);
    public bool Intersects(Geo p, double w) => Abs(p.Lat - At.Lat) * Nav.M <= (Width + w) * .5 && Abs(p.Lon - At.Lon) * xScale <= (Width + w * xScale / Nav.XScale(p.Lat)) * .5;
    public bool Covers(Geo p, double w) => Intersects(p, -w);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static double Fade(double d)
    {
        double t = Clamp(d / 8, 0, 1);
        return t * t * (3 - 2 * t);
    }
    public double Get(double lat, double lon) => Get(lat, lon, out _);
    public double Get(double lat, double lon, out double weight)
    {
        var x = ((lon - At.Lon) * xScale / Width + .5) * (N - 1);
        var y = ((At.Lat - lat) * Nav.M / Width + .5) * (N - 1);
        double a = Min(x, N - 1 - x), b = Min(y, N - 1 - y);
        weight = 0;
        if (a < -.00001 || b < -.00001) return double.NaN;
        weight = a >= 8 && b >= 8 ? 1 : Fade(a) * Fade(b);
        return HeightFilter.Grid(Values, N, N, x, y);
    }
}
public partial class Raster
{
    readonly int w, h;
    readonly double world, x0, y0;
    readonly short[] arr;
    public Raster(string path, bool high)
    {
        using var fs = File.OpenRead(path); using var br = new BinaryReader(fs);
        int z, x, y;
        if (high)
        {
            using var doc = JsonDocument.Parse(br.ReadBytes(128));
            int Get(string k) => doc.RootElement.GetProperty(k).GetInt32();
            z = Get("z"); x = Get("x"); y = Get("y"); w = Get("width"); h = Get("height");
            arr = new short[w * h]; Buffer.BlockCopy(br.ReadBytes(w * h * 2), 0, arr, 0, w * h * 2);
        }
        else
        {
            z = br.ReadInt32(); x = br.ReadInt32(); y = br.ReadInt32(); w = br.ReadInt32(); h = br.ReadInt32();
            arr = new short[w * h]; var buf = new byte[w * h]; using var zip = new ZLibStream(fs, CompressionMode.Decompress); zip.ReadExactly(buf);
            for (int i = 0; i < arr.Length; i++) arr[i] = (short)Round(buf[i] * buf[i] * .1);
        }
        int tile = high ? 512 : 256;
        world = tile * (1 << z); x0 = x * tile + .5; y0 = y * tile + .5;
    }
    internal View Extent()
    {
        double north = Nav.FromY(y0 / world), south = Nav.FromY((y0 + h - 1) / world);
        var centre = new Geo((north + south) * .5, ((x0 + (w - 1) * .5) / world - .5) * 360);
        double width = (w - 1) * 360 / world * Nav.XScale(centre.Lat);
        return new(centre, Ceiling(Max(width, (north - south) * Nav.M) * 1.06));
    }
    public double Get(double mercY, double lon)
    {
        double x = (.5 + lon / 360) * world - x0, y = mercY * world - y0;
        if (x < 0 || x >= w - 1 || y < 0 || y >= h - 1) return double.NaN;
        return HeightFilter.Grid(arr, w, h, x, y);
    }
}
public class Atlas
{
    public readonly string Region;
    public readonly Gazetteer Places;
    readonly List<Raster> fallback = [];
    readonly Dictionary<string, Entry> layers = new(StringComparer.OrdinalIgnoreCase);
    // Keep the directory index resident. Float samples are shared by active views
    // and may be collected once the last view referencing them has gone away.
    sealed class Entry(string path, Surface descriptor)
    {
        public Surface Meta = descriptor;
        WeakReference<Surface>? data;
        public Surface? Read()
        {
            if (data != null && data.TryGetTarget(out var hit)) return hit;
            try
            {
                using var fs = File.OpenRead(path);
                if (fs.Length != 24 + 4 * Meta.N * Meta.N) return null;
                fs.Position = 24;
                var samples = new float[Meta.N * Meta.N];
                fs.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()));
                var s = new Surface(Meta.At, Meta.Width, Meta.N, samples);
                data = new(s); return s;
            }
            catch (IOException) { return null; }
        }
    }
    public int Revision { get; private set; }
    internal readonly LocalGround? Ground;
    internal Task<Terrain?>? Panorama { get; private set; }
    internal Task<Terrain?>? OuterChart { get; private set; }
    internal Task<Terrain?>? SafetyChart { get; private set; }
    internal Terrain? CurrentChart
    {
        get
        {
            if (Panorama is { IsCompletedSuccessfully:true, Result:{ } full })
            {
                SafetyChart = null;
                return full;
            }
            return SafetyChart is { IsCompletedSuccessfully:true } backup ? backup.Result : null;
        }
    }
    Task<CityScene?>? cityIndex;
    internal void PrepareBuildings()
    {
        if (Ground != null && Places.Direct) cityIndex ??= Task.Run(() => Places.City);
    }
    CancellationTokenSource? panoramaWork;
    MapLight overviewLight;
    internal void PrepareChart(MapLight light=MapLight.Dusk)
    {
        if (Panorama!=null && light==overviewLight)return;
        bool opening=Panorama==null;
        overviewLight=light;
        panoramaWork?.Cancel();panoramaWork?.Dispose();
        panoramaWork=new();
        var token=panoramaWork.Token;
        // A user can scroll right out of a local patch before the large
        // measured overview has finished loading. Prepare a lightweight
        // geographic background using only the bundled offline map.
        if (fallback.Count > 0)
        {
            var raster = fallback[^1];
            Task<Terrain?> Preview(bool outer) => Task.Run<Terrain?>(() =>
            {
                try { return Terrain.OfflineBackground(this,raster,light,token,outer); }
                catch (OperationCanceledException) { return null; }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); return null; }
            });
            SafetyChart=Preview(false);
            OuterChart=Preview(true);
        }
        else if (Ground is { } installed)
        {
            // A source checkout has no bundled raster. Sample the installed
            // theatre once and retain the real no-data mask beyond its bounds.
            SafetyChart = OuterChart = Task.Run(async () =>
            {
                try
                {
                    if (await installed.Warm().WaitAsync(token) == null || token.IsCancellationRequested) return null;
                    return await Terrain.TryBuild(this, Terrain.OuterExtent(installed.Extent()), true,
                        "relief", false, 513, token, motion: true, light: light);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
                catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); return null; }
            });
        }
        Panorama = Task.Run(async () =>
        {
            try
            {
                // With no DCS installation, use the same labelled offline
                // overview as stationary views. Don't load every server grid.
                if (Ground == null)
                {
                    if (fallback.Count == 0) return null;
                    return await Terrain.TryBuild(this, fallback[^1].Extent(), true, "relief", false, 1025, token, true, true,light);
                }
                if (await Ground.Warm() == null) return null;
                // Leave the first few frames to the foreground terrain read.
                // Each light change also replaces the whole theatre. Prefer
                // the visible local sheet first. The lightweight background
                // above is already being prepared for immediate navigation.
                int delay=opening ? (SceneWorkers.Logical<=6 ? 360 : 65) :
                    (SceneWorkers.Logical<=6 ? 500 : 215);
                await Task.Delay(delay,token);
                // Reuse the installed theatre overview across projects, camera
                // modes, route edits and live snapshots. It is independent
                // of roads or buildings and contains no mission information.
                return await Terrain.TryBuild(this, Ground.Extent(), true, "relief", false, 1025, token, true,light:light);
            }
            catch (Exception e) { System.Diagnostics.Trace.WriteLine(e); return null; }
        });
    }
    internal readonly Task<RoadNetwork?> Roads;
    internal bool RoadsEnabled { get; private set; } = true;
    internal void EnableRoads(bool enabled) { if (enabled != RoadsEnabled) { RoadsEnabled = enabled; Revision++; } }
    readonly string folder;
    public static string Version()
    {
        foreach (var p in Gazetteer.Roots().OrderByDescending(p => File.Exists(Path.Combine(p, @"bin\DCS_server.exe"))))
        {
            foreach (var name in new[] { "DCS_server.exe", "DCS.exe" })
            {
                var exe = Path.Combine(p, "bin", name);
                if (File.Exists(exe)) return FileVersionInfo.GetVersionInfo(exe).FileVersion ?? "local";
            }
        }
        return "local";
    }
    public Atlas(string region)
    {
        Terrain.PreparePalette();
        Region = Gazetteer.Canonical(region);
        // Overlap the independent read-only indexes. The constructor still
        // returns a fully initialised gazetteer and numerical terrain index.
        var area = Region;
        var terrain = Task.Run(() =>
        {
            var ground = LocalGround.Open(area);
            if (ground != null) _ = ground.Warm();
            return ground;
        });
        Roads = Task.Run(() => RoadNetwork.Load(area));
        Places = new(area);
        int id = Array.IndexOf(Gazetteer.Maps, Region);
        void AddOffline(string name, bool high)
        {
            var path = Path.Combine(DirectorInfo.Assets, name);
            if (File.Exists(path)) fallback.Add(new Raster(path, high));
        }
        if (id == 0) { AddOffline("valley.bin", true); AddOffline("wide.bin", true); }
        if (id >= 0) AddOffline($"overview{id}.dat", false);
        folder = Path.Combine(DirectorInfo.Local, "Terrain", Version(), Region);
        Directory.CreateDirectory(folder);
        foreach (var f in new DirectoryInfo(folder).GetFiles("*.grid").OrderByDescending(f => f.LastWriteTimeUtc))
        {
            try
            {
                using var r = new BinaryReader(f.OpenRead());
                Geo p = new(r.ReadDouble(), r.ReadDouble()); int w = r.ReadInt32(), n = r.ReadInt32();
                if (n is not (129 or 257 or 385) || !p.Valid || w < 1000 || w > 360000 || f.Length != 24 + 4 * n * n) continue;
                layers[f.FullName] = new(f.FullName, new(p, w, n, []));
            }
            catch (IOException ex)
            {
                System.Diagnostics.Trace.TraceWarning(Ui.T("跳过不能读取的地形缓存 {0}。{1}"),f.Name,ex.Message);
            }
        }
        Ground = terrain.GetAwaiter().GetResult();
    }
    public void Save(Surface s)
    {
        string file = Path.Combine(folder, $"{s.At.Lat:F6}_{s.At.Lon:F6}_{s.Width}_{s.N}.grid");
        string tmp = file + "." + Guid.NewGuid() + ".tmp";
        using (var w = new BinaryWriter(File.Create(tmp)))
        {
            w.Write(s.At.Lat); w.Write(s.At.Lon); w.Write(s.Width); w.Write(s.N);
            w.Write(System.Runtime.InteropServices.MemoryMarshal.AsBytes(s.Values.AsSpan()));
        }
        lock (layers)
        {
            File.Move(tmp, file, true);
            layers[file] = new(file, new(s.At, s.Width, s.N, []));
            Revision++;
        }
    }
    public Elevation Slice(Geo center, double size, double maxStep = double.PositiveInfinity)
    {
        lock (layers)
        {
            var near = new List<Surface>();
            foreach (var e in layers.Values.Where(l => l.Meta.Step < maxStep && l.Meta.Intersects(center, size)).OrderBy(l => l.Meta.Step))
            {
                var s = e.Read(); if (s == null) continue;
                near.Add(s);
                if (s.Covers(center, size + 16 * s.Step)) break;
            }
            return new(near.ToArray(), fallback.ToArray(), center, size);
        }
    }
    // A screen-space guard band may be evaluated on a pointer callback.
    // Read only the already loaded coarse rasters, never a survey file.
    internal double TerrainHint(Geo p)
    {
        double y=Nav.MercY(p.Lat);
        foreach(var grid in fallback)
        {
            double h=grid.Get(y,p.Lon);
            if(double.IsFinite(h))return h;
        }
        return 0;
    }
    internal Elevation OfflineSlice(View v) => new([], fallback.ToArray(), v.Center, v.Width);
    public bool Ready(Geo center, int width, double step)
    {
        lock (layers) return layers.Values.Any(e => e.Meta.Step <= step * 1.01 && e.Meta.Covers(center, width - 1));
    }
    public IEnumerable<(Geo at, int width)> DetailedTiles(Geo center, double side)
    {
        // A 385² DCS request spans at least 1 km. Get as close as possible
        // to that pitch while preserving a collar and bounding a survey at 64 tiles.
        int count = Clamp((int)Ceiling(side / 900), 1, 8);
        double pitch = side / count;
        int width = Max(1000, (int)Ceiling(pitch * 1.105));
        var view = new View(center, side);
        var offsets = from i in Enumerable.Range(0, count)
                      from j in Enumerable.Range(0, count)
                      let x = i - (count - 1) * .5
                      let y = j - (count - 1) * .5
                      orderby x * x + y * y
                      select (x, y);
        foreach (var (x, y) in offsets)
        {
            var pos = view.Offset(pitch * x, pitch * y);
            if (!Ready(pos, width, width / 384.0)) yield return (pos, width);
        }
    }
    public async Task Refine(Server server, Geo at, double size, bool ultra, CancellationToken ct, bool force = false)
    {
        int w = Clamp((int)Ceiling(size), 1000, 360000);
        if (!ultra || w < 1990)
        {
            if (force || !Ready(at, w, w / 384.0)) Save(await server.Sample(Region, at, w, ct));
            return;
        }
        int half = Max(1000, (int)Ceiling(w * .53));
        foreach (int i in new[] { -1, 1 }) foreach (int j in new[] { -1, 1 })
            {
                Geo p = new(at.Lat + i * w * .25 / Nav.M, at.Lon + j * w * .25 / Nav.XScale(at.Lat));
                if (force || !Ready(p, half, half / 384.0)) Save(await server.Sample(Region, p, half, ct));
            }
    }
}
public sealed class Elevation
{
    internal GroundField? Local;
    internal View? Region;
    internal byte ClassAt(Geo g)
    {
        if (Local == null || Region == null) return 0;
        int n = Local.W - 1;
        var x = (int)Round((Region.X(g) / Region.Width + .5) * n);
        var y = (int)Round((.5 - Region.Y(g) / Region.Width) * n);
        return (uint)x <= n && (uint)y <= n ? (byte)(Local.Types[y * Local.W + x] & 15) : (byte)0;
    }
    public readonly Surface[] Dcs;
    readonly Raster[] offline;
    const int Side = 32;
    readonly Surface[][]? bins;
    readonly double x0, y0, sx, sy;

    public Elevation(Surface[] layers, Raster[] fallback, Geo center, double width)
    {
        Dcs = layers; offline = fallback;
        if (layers.Length <= 5) return;
        sx = Side * Nav.XScale(center.Lat) / width; sy = Side * Nav.M / width;
        x0 = center.Lon - Side * .5 / sx; y0 = center.Lat - Side * .5 / sy;
        var slots = new List<Surface>?[Side * Side];
        foreach (var s in layers)
        {
            double dx = s.Width * .5 / Nav.XScale(s.At.Lat), dy = s.Width * .5 / Nav.M;
            int xL = Max(0, (int)Floor((s.At.Lon - dx - x0) * sx)), xH = Min(Side - 1, (int)((s.At.Lon + dx - x0) * sx));
            int yL = Max(0, (int)Floor((s.At.Lat - dy - y0) * sy)), yH = Min(Side - 1, (int)((s.At.Lat + dy - y0) * sy));
            for (int y = yL; y <= yH; y++) for (int x = xL; x <= xH; x++) (slots[y * Side + x] ??= []).Add(s);
        }
        bins = slots.Select(a => a?.ToArray() ?? Array.Empty<Surface>()).ToArray();
    }
    public double Height(Geo g) => Sample(g.Lat, g.Lon, Nav.MercY(g.Lat), out _);
    public double Sample(double lat, double lon, double mercY, out double step)
    {
        if (Local != null && Region != null)
        {
            var field = Local; int n = field.W - 1;
            double x = ((lon - Region.Center.Lon) * Nav.XScale(Region.Center.Lat) / Region.Width + .5) * n;
            double y = ((Region.Center.Lat - lat) * Nav.M / Region.Width + .5) * n;
            if (x >= 0 && x <= n && y >= 0 && y <= n)
            {
                var category = field.Types[(int)Round(y) * field.W + (int)Round(x)] & 15;
                if (category == 0) { step = 0; return 0; }
                if (category == GroundField.Land && Dcs.Length > 0)
                {
                    var refined = CachedSample(lat, lon, mercY, out var gap, true);
                    if (gap > 0 && gap < field.Spacing) { step = gap; return refined; }
                }
                step = field.Spacing;
                return HeightFilter.Grid(field.Heights, field.W, field.W, x, y);
            }
        }
        return CachedSample(lat, lon, mercY, out step, false);
    }
    double CachedSample(double lat, double lon, double mercY, out double step, bool onlyGame)
    {
        var candidates = Dcs;
        if (bins != null)
        {
            int x = (int)((lon - x0) * sx), y = (int)((lat - y0) * sy);
            if ((uint)x < Side && (uint)y < Side) candidates = bins[y * Side + x];
        }
        // Feather only the outer collar of a tile. For overlapping equal levels,
        // normalize the weights before considering the lower-resolution layer.
        double remain = 1, acc = 0, weighted = 0, total = 0, level = 0, last = double.NaN;
        step = 0;
        foreach (var s in candidates)
        {
            if (total > 0 && s.Step > level * 1.01)
            {
                double weight = Min(1, total);
                acc += remain * weight * (weighted / total);
                remain *= 1 - weight;
                if (remain < 1e-8) return acc;
                total = weighted = 0;
            }
            double h = s.Get(lat, lon, out double alpha);
            if (double.IsNaN(h)) continue;
            last = h;
            if (alpha == 1 && total == 0)
            {
                if (step == 0 || remain > .5) step = s.Step;
                return acc + remain * h;
            }
            if (alpha <= 0) continue;
            if (total == 0) level = s.Step;
            if (step == 0 || remain * alpha > .5) step = s.Step;
            weighted += alpha * h; total += alpha;
        }
        if (total > 0)
        {
            if (offline.Length == 0 || total >= 1) return acc + remain * (weighted / total);
            acc += remain * weighted; remain *= 1 - total;
        }
        if (onlyGame && remain > .00001) { step = 0; return 0; }
        foreach (var r in offline)
        {
            var h = r.Get(mercY, lon);
            if (!double.IsNaN(h))
            {
                if (remain > .5) step = -1;
                return acc + remain * h;
            }
        }
        if (!double.IsNaN(last)) return acc + remain * last;
        step = 0; return 0;
    }
}
