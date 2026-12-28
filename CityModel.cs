using System.Buffers;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Media.Media3D;
using System.Windows.Media.Imaging;
using static System.Math;
using static Director.CityScene;

namespace Director;

// Local model references are resolved only for the current theatre. For each
// visible instance the cartographic renderer uses the dimensions, roof planes
// and walls of the installed geometry. Game materials and textures are not read.
internal sealed partial class CityModel
{
    sealed record Level(string File, long Points, int Nodes, long Faces, int Triangles);
    // Per model level, immutable once read. Keep a bounded set across neighbouring
    // terrain patches. Identity keys prevent stale data after changing DCS folders.
    sealed record Sample(Vector3D[] xyz, int[] indices);
    static readonly Dictionary<Level,Sample> decoded = new(ReferenceEqualityComparer.Instance);
    static readonly Queue<Level> order = new();
    static long retained;
    static void Keep(Level level, Sample sample)
    {
        const int capacity = 12 * 1024 * 1024;
        static long Bytes(Level l) => l.Nodes * 24L + l.Triangles * 12L;
        lock (decoded)
        {
            if (Bytes(level) > capacity || !decoded.TryAdd(level, sample)) return;
            order.Enqueue(level);
            retained += Bytes(level);
            while (retained > capacity)
            {
                var first = order.Dequeue(); decoded.Remove(first); retained -= Bytes(first);
            }
        }
    }
    readonly List<Level> levels = [];
    static readonly Regex extra = new(@"house|cottage|hotel|building|apartment|office|residential|stadium|cathedral|chapel|church|mosque|hospital|museum|university|school|theatr|market|mall_|_mall|shopping|shop_|factory|skyscraper|industrial_shed|_home|tower|_palace|city_hall|cinema|temple|burj|bank_", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex ignore = new(@"@|destroy|crash|crush|wreck|damage|military|bunker|shelter|barrack|hangar|_wall|fence|greenhouse|light_|lighthouse|_light|crane|water_tower|power|radar|antenna|ladder|barrier|airfield|airbase|_sign|_afb|^afb|^wire", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static bool Include(string name, string group) => !ignore.IsMatch(name) &&
        (group is "blockbuildings" or "blockobjects" or "commercial" or "dubai_objects" or "dubai_unique" || extra.IsMatch(name));
    public static Dictionary<string, CityModel> Catalog(string folder, string[] names)
    {
        var known = names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new Dictionary<string, CityModel>(StringComparer.OrdinalIgnoreCase);
        string root = Path.Combine(folder, "Models");
        if (!Directory.Exists(root)) return result;
        foreach (var path in Directory.EnumerateFiles(root, "*.ref", SearchOption.AllDirectories))
        {
            var group = Path.GetFileNameWithoutExtension(path).ToLowerInvariant();
            if (group is not ("blockbuildings" or "blockobjects" or "caucasusobjects" or "caucasusafbbuildings_new" or "commercial" or "industrial" or "industrial2" or "misc" or "misc2" or "environment" or "original" or "original_small" or "small" or "arabian_unique" or "dubai_objects" or "dubai_unique" or "unique_guam" or "unique_rota" or "unique_saipan" or "unique_tinian")) continue;
            try
            {
                using var f = File.OpenRead(path);
                var b = Index(f, "landscape4::lReferenceFile"u8, 6);
                var declarations = new List<(int start, string name)>();
                for (int pos = 70; pos < b.Length - 16;)
                {
                    int a = b.AsSpan(pos).IndexOf("\x0b\0\0\0"u8);
                    if (a < 0) break;
                    int i = pos + a; pos = i + 4;
                    if (i + 10 >= b.Length) break;
                    int len = I(b, i + 4);
                    if (len <= 0 || len > 220 || i + len + 45 >= b.Length || b[i + 8 + len] != 0) continue;
                    var bytes = b.AsSpan(i + 8, len);
                    if (bytes.IndexOfAnyInRange((byte)0, (byte)31) >= 0) continue;
                    declarations.Add((i, Encoding.UTF8.GetString(bytes)));
                }
                for (int d = 0; d < declarations.Count; d++)
                {
                    var (i, name) = declarations[d];
                    if (!known.Contains(name) || !Include(name, group)) continue;
                    int end = d + 1 < declarations.Count ? declarations[d + 1].start : b.Length;
                    int j = b.AsSpan(i, end - i).IndexOf("\x01\0\0\0P\x02\0\x0c\0"u8);
                    if (j < 0) continue;
                    int p = i + j + 4;
                    int m = b.AsSpan(p, end - p).IndexOf("TRI\x06\0\x0c\0"u8);
                    if (m < 0) continue;
                    int t = p + m;
                    if (t + 27 > end) continue;
                    int plen = I(b, p + 9), flen = I(b, t + 11);
                    if (plen < 60 || plen % 12 != 0 || flen % 12 != 0 || plen > 12000000 || flen > 24000000 || flen < 48) continue;
                    long points = Pointer(b, p + 17, f.Length, plen), faces = Pointer(b, t + 19, f.Length, flen);
                    if (!result.TryGetValue(name, out var shape)) result[name] = shape = new();
                    shape.levels.Add(new(path, points, plen / 12, faces, flen / 12));
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException) { System.Diagnostics.Trace.WriteLine(e); }
        }
        foreach (var model in result.Values) model.levels.Sort((a, b) => a.Triangles.CompareTo(b.Triangles));
        return result;
    }
    internal int Cost => levels[0].Triangles;
    public static (int visible, int faces) Draw(Model3DGroup? group, View v, CityScene scene, IEnumerable<Building> houses, UrbanRelief relief, CancellationToken ct, UrbanRelief? plan = null, int budget = 520000, bool matchExisting = false, Action<GeometryModel3D>? cityReady = null)
    {
        var visible = houses.Where(h => h.Native != null).OrderBy(h => Pow(v.X(h.At), 2) + Pow(v.Y(h.At), 2)).ToArray();
        if (visible.Length == 0) return (0, 0);
        int total = 0, placed = 0;
        int floor = visible.Sum(h => h.Native!.Value.Shape.Cost);
        var open = new Dictionary<string, SceneRecords.Reader>();
        var samples = new Dictionary<Level, Sample>();
        var vertices = new List<Point3D>();
        var indices = new List<int>();
        var uv = new List<Point>();
        try
        {
            foreach (var house in visible)
            {
                if(ct.IsCancellationRequested)return default;
                var s = house.Native!.Value;
                var shape = s.Shape;
                floor -= shape.Cost;
                if (total > budget) break;
                double size = Max(Max(house.Width, house.Depth), house.Height) * 1800 / v.Width;
                int share = Max(0, budget - total - floor);
                int limit = Min(share, size switch { > 100 => 26000, > 55 => 6500, > 28 => 1700, > 14 => 420, _ => 110 });
                if (group == null && !matchExisting) limit = Min(limit, 400);
                var level = shape.levels.LastOrDefault(t => t.Triangles <= limit) ?? shape.levels[0];
                if (!samples.TryGetValue(level, out var sample))
                {
                    lock (decoded) if (decoded.TryGetValue(level, out sample)) samples[level] = sample;
                }
                if (sample == null)
                {
                    if (!open.TryGetValue(level.File, out var file)) open[level.File] = file = scene.Records.Open(level.File);
                    var pos = new Vector3D[level.Nodes]; var tri = new int[level.Triangles * 3];
                    var src = new byte[level.Nodes * 12];
                    file.Position = level.Points; file.ReadExactly(src);
                    file.Position = level.Faces; file.ReadExactly(System.Runtime.InteropServices.MemoryMarshal.AsBytes(tri.AsSpan()));
                    for (int i = 0; i < pos.Length; i++) pos[i] = V(src, i * 12);
                    if (tri.Any(i => (uint)i >= pos.Length) || pos.Any(t => !double.IsFinite(t.X + t.Y + t.Z) || t.LengthSquared > 1e8)) continue;
                    samples[level] = sample = new(pos,tri);
                    Keep(level,sample);
                }
                var (x, y, z) = scene.Frame(s, house.At, v);
                var origin = new Point3D(v.X(house.At), v.Y(house.At), s.Alt);
                relief.Settlement(s, origin, x, z);
                int start = vertices.Count;
                foreach (var a in sample.xyz) vertices.Add(origin + x * a.X + y * a.Y + z * a.Z);
                // Separate cartographic roof/wall colours at sharp boundaries.
                // The normals in the game material are not needed for the chart.
                int shade = (s.Name.Aggregate(0, (val, c) => unchecked(val * 31 + c)) & 7);
                // One consistent, low-contrast material at every scale. Use only
                // the actual roof/wall boundaries. Do not invent facade features.
                int count = group == null ? 0 : sample.xyz.Length;
                int[] roof = MapScratch<int>.Pool.Rent(count);
                Array.Fill(roof,-1,0,count);
                var wallColor = new Point((shade + .5) / 8, .75);
                var roofColor = new Point((shade + .5) / 8, .25);
                if (group != null) for (int i = 0; i < count; i++) uv.Add(wallColor);
                for (int j = 0; j < sample.indices.Length; j += 3)
                {
                    int a = sample.indices[j], b = sample.indices[j + 1], c = sample.indices[j + 2];
                    var normal = Vector3D.CrossProduct(sample.xyz[b] - sample.xyz[a], sample.xyz[c] - sample.xyz[a]);
                    if (normal.LengthSquared < 1e-14) continue;
                    bool top = normal.Y > 0 && normal.Y * normal.Y > .13 * normal.LengthSquared;
                    relief.Face(vertices[start + a], vertices[start + b], vertices[start + c], s.Alt, top);
                    if (top) plan?.Face(vertices[start + a], vertices[start + b], vertices[start + c], s.Alt, true);
                    if (group == null) continue;
                    int Id(int index)
                    {
                        if (!top) return start + index;
                        if (roof[index] < 0)
                        {
                            roof[index] = vertices.Count;
                            vertices.Add(vertices[start + index]);
                            uv.Add(roofColor);
                        }
                        return roof[index];
                    }
                    indices.Add(Id(a)); indices.Add(Id(b)); indices.Add(Id(c));
                }
                MapScratch<int>.Pool.Return(roof);
                total += level.Triangles; placed++;
                if (group == null) { vertices.Clear(); uv.Clear(); } else if (vertices.Count >= 32000) Flush();
            }
            Flush();
        }
        finally { foreach (var f in open.Values) f.Dispose(); }
        return (placed, total);
        void Flush()
        {
            if (indices.Count == 0) return;
            var mesh = new MeshGeometry3D { Positions = new Point3DCollection(vertices), TextureCoordinates = new PointCollection(uv), TriangleIndices = new Int32Collection(indices) };
            var model = new GeometryModel3D(mesh, palette.Value);
            model.Freeze();
            group!.Children.Add(model);
            cityReady?.Invoke(model);
            vertices.Clear(); uv.Clear(); indices.Clear();
        }
    }
    static readonly int[] colors = [
        0x967c6b,0x8c756b,0x797f82,0xa18b72,0x74787b,0x87817c,0x9c7967,0x87908f,
        0xbdb8ab,0xb9b6ae,0xc2c1b7,0xc9c2b3,0xb3babb,0xbcbab3,0xc3b8a8,0xb5bfbf];
    internal static int Colour(Point uv)=>colors[Clamp((int)(uv.X*8),0,7)+(uv.Y>=.5?8:0)];
    static readonly Lazy<Material> palette = new(() =>
    {
        var tex = BitmapSource.Create(8, 2, 96, 96, PixelFormats.Bgr32, null, colors, 32);
        var mat = new DiffuseMaterial(new ImageBrush(tex)); mat.Freeze(); return mat;
    });
}
