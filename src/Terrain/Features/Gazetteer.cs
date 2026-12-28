using System.IO.Compression;
using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;
using static System.Math;

namespace Director;
public record Town(string Original, string Name, Geo At, bool Matched)
{
    public string DisplayName => Ui.English && Original.Length > 0 ? Original : Name;
    public override string ToString() => Ui.English || Name == Original ? DisplayName : Name + "  ·  " + Original;
    public bool Contains(string query) => Name.Contains(query, StringComparison.OrdinalIgnoreCase) || Original.Contains(query, StringComparison.OrdinalIgnoreCase);
}
public record struct Building(Geo At, double Width, double Depth, double Height, double Angle)
{
    internal CityScene.Instance? Native { get; init; }
    internal bool Contains(Geo g)
    {
        double east = (g.Lon - At.Lon) * Nav.XScale(At.Lat), north = (g.Lat - At.Lat) * Nav.M;
        double x = east * Sin(Angle) + north * Cos(Angle), z = east * Cos(Angle) - north * Sin(Angle);
        if (Native is { } data) { x /= data.X.Length; z /= data.Z.Length; }
        return Native is { } s ? x >= s.Min.X && x <= s.Max.X && z >= s.Min.Z && z <= s.Max.Z : Abs(x) < Depth * .5 && Abs(z) < Width * .5;
    }
}

public sealed class Gazetteer
{
    public static readonly string[] Maps = ["Caucasus", "Syria", "MarianaIslands", "PersianGulf", "MarianasWWII"];
    static readonly string Config = Path.Combine(DirectorInfo.Local, "dcs-path.txt");
    public static string Custom => DcsInstallations.Read(Config);
    public static void Configure(string path)
    {
        if (!DcsInstallations.Valid(path)) throw new IOException(Ui.T("请选择含 Mods\\terrains 的 DCS 安装根目录"));
        File.WriteAllText(Config, path);
    }
    public static IEnumerable<string> Roots() => DcsInstallations.Roots(Custom);
    internal static string Folder(string region) => region switch
    {
        "GermanyCW" => "GermanyColdWar", "SinaiMap" => "Sinai", _ => region
    };
    // Prefer the theatre's named network. Never substitute a different
    // theatre or choose arbitrarily between multiple networks.
    internal static IEnumerable<string> TerrainFiles(string region, string subdir, string extension)
    {
        string folder = Folder(region);
        if (string.IsNullOrWhiteSpace(folder) || folder.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || folder is "." or "..") yield break;
        foreach (var root in Roots())
        {
            var dir = Path.Combine(root, "Mods","terrains",folder,subdir);
            if (!Directory.Exists(dir)) continue;
            var named = Path.Combine(dir,folder+extension);
            if (File.Exists(named)) { yield return named; continue; }
            var files = Directory.EnumerateFiles(dir,"*"+extension).Take(2).ToArray();
            if (files.Length==1) yield return files[0];
        }
    }
    static Dictionary<string, string> ReadMo(string path)
    {
        var data = File.ReadAllBytes(path);
        var magic = BinaryPrimitives.ReadUInt32LittleEndian(data);
        if (magic != 0x950412de && magic != 0xde120495) throw new InvalidDataException(Ui.T("MO 文件头错误"));
        int Num(int i) => magic == 0x950412de ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(i)) : BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(i));
        string Get(int i) => Encoding.UTF8.GetString(data, Num(i + 4), Num(i)).Split('\0')[0];
        int n = Num(8), a = Num(12), b = Num(16);
        if (n < 0 || n > data.Length / 16) throw new InvalidDataException(Ui.T("MO 目录损坏"));
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < n; i++)
        {
            var key = Get(checked(a + i * 8)); var val = Get(checked(b + i * 8));
            if (key.Length > 0 && !string.IsNullOrWhiteSpace(val)) result[key] = val;
        }
        return result;
    }
    internal readonly Airfield[] Airports;
    public readonly List<Town> Towns = [];
    readonly Dictionary<int, (int offset, int length)> blocks = [];
    readonly string tiles;
    public readonly string LanguageFile = "";
    public readonly string NamesFile = "";
    public readonly string Region;
    readonly Lazy<CityScene?> city;
    internal CityScene? City => city.Value;
    internal CityScene? LoadedCity => city.IsValueCreated?city.Value:null;
    internal string CityIssue = "";
    internal bool Direct => Maps.Take(4).Contains(Region) || Region=="MarianasWWII" && Roots().Any(p=>File.Exists(Path.Combine(p,"Mods","terrains",Region,"Scenes",Region+".scn5")));
    public int Translated => Towns.Count(x => x.Matched);
    internal static string Canonical(string theatre)
    {
        var name = Maps.FirstOrDefault(m => m.Equals(theatre, StringComparison.OrdinalIgnoreCase)) ?? theatre;
        if (!Regex.IsMatch(name, @"^[a-zA-Z0-9_-]{1,50}$")) throw new InvalidDataException(Ui.T("地图代号无效"));
        return name;
    }
    public Gazetteer(string theatre)
    {
        Region = Canonical(theatre);
        city = new Lazy<CityScene?>(() =>
        {
            if (!Direct) return null;
            try { return CityScene.Open(Region); }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException or OverflowException)
            {
                CityIssue = e.Message; return null;
            }
        });
        tiles = Path.Combine(DirectorInfo.Assets, Region + ".tiles");
        var folder = Folder(Region);
        var roots = Roots().Select(p => Path.Combine(p, @"Mods\terrains", folder))
            .Where(p => File.Exists(Path.Combine(p, "Map", folder + ".gn4")) || File.Exists(Path.Combine(p, @"Map\towns.lua"))).Take(1).ToArray();
        var names = new Dictionary<string, string>();
        foreach (var dir in roots)
        {
            var mo = Path.Combine(dir, @"l10n\cn\LC_MESSAGES\messages.mo");
            if (!File.Exists(mo)) continue;
            try { names = ReadMo(mo); LanguageFile = mo; break; } catch (Exception ex) { System.Diagnostics.Trace.WriteLine(ex); }
        }
        Airports = Airfield.Load(Region, names, roots.FirstOrDefault());
        void Add(string key, Geo at, bool translated)
        {
            string? value = null;
            var match = translated && names.TryGetValue(key, out value);
            if (at.Valid) Towns.Add(new(key, match ? value! : key, at, match));
        }
        var gn = roots.Select(p => Path.Combine(p, "Map", folder + ".gn4")).FirstOrDefault(File.Exists);
        if (gn != null)
        {
            try
            {
                var projection = Nav.Projection(Region);
                var b = File.ReadAllBytes(gn);
                if (b.Length < 93 || !b.AsSpan(36).StartsWith("landscape4::lGeoNamesFile"u8) || BitConverter.ToInt32(b, 61) != 2) throw new InvalidDataException(Ui.T("不支持该地名格式"));
                int count = BitConverter.ToInt32(b, 89), offset = checked((int)BitConverter.ToInt64(b, 8));
                if (count < 0 || 93L + 54L * count > offset || offset > b.Length) throw new InvalidDataException();
                for (int j = 0; j < count; j++)
                {
                    int i = 93 + 54 * j;
                    if (BitConverter.ToInt32(b, i + 42) != 10) continue;
                    int length = checked((int)BitConverter.ToInt64(b, i + 28));
                    int pos = checked(offset + (int)(BitConverter.ToInt64(b, i + 36) & 0xffffffffffffL));
                    string key = Encoding.UTF8.GetString(b, pos, length).TrimEnd('\0');
                    if (key.Length > 0) Add(key, Nav.Unproject(BitConverter.ToDouble(b, i + 20), BitConverter.ToDouble(b, i + 4), projection), BitConverter.ToInt32(b, i + 50) == 1);
                }
                NamesFile = gn;
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or OverflowException or InvalidDataException) { Towns.Clear(); }
        }
        var lua = roots.Select(p => Path.Combine(p, @"Map\towns.lua")).FirstOrDefault(File.Exists);
        if (lua != null && Towns.Count == 0)
        {
            NamesFile = lua;
            var rx = new Regex("""latitude\s*=\s*([-\d.]+)\s*,\s*longitude\s*=\s*([-\d.]+)\s*,\s*display_name\s*=\s*(_?)\s*\(?\s*"([^"]+)""");
            foreach (var row in File.ReadLines(lua))
            {
                var m = rx.Match(row);
                if (m.Success && double.TryParse(m.Groups[1].Value, out var lat) && double.TryParse(m.Groups[2].Value, out var lon)) Add(m.Groups[4].Value, new(lat, lon), m.Groups[3].Value == "_");
            }
        }
        if (Direct) return;
        var path = Path.Combine(DirectorInfo.Assets, Region + ".json");
        if (!File.Exists(path) || !File.Exists(tiles)) return;
        using var doc = JsonDocument.Parse(File.ReadAllBytes(path)); var root = doc.RootElement;
        foreach (var b in root.GetProperty("blocks").EnumerateObject()) blocks[int.Parse(b.Name)] = (b.Value[0].GetInt32(), b.Value[1].GetInt32());
    }
    public List<Building> Scene(Geo center, double width, CancellationToken cancel)
    {
        if (Direct) return width > CityScene.Extent ? [] : City?.Query(new View(center, width), cancel) ?? [];
        var list = new List<Building>();
        if (width > CityScene.Extent || blocks.Count == 0) return list;
        const double size = 33554432;
        double scale = Nav.XScale(center.Lat), dx = width * .5 / scale, dy = width * .5 / Nav.M;
        int X(double x) => (int)((x / 360 + .5) * 4096);
        int Y(double y) => (int)(Nav.MercY(y) * 4096);
        using var f = File.OpenRead(tiles);
        double Length(int value) => Pow((value & 31) / 1.8, 2);
        for (int x = X(center.Lon - dx); x <= X(center.Lon + dx); x++)
            for (int y = Y(center.Lat + dy); y <= Y(center.Lat - dy); y++)
            {
                cancel.ThrowIfCancellationRequested();
                if (!blocks.TryGetValue(x * 4096 + y, out var info)) continue;
                f.Position = info.offset;
                using var raw = new MemoryStream(); using (var z = new ZLibStream(f, CompressionMode.Decompress, true)) z.CopyTo(raw);
                var b = raw.GetBuffer();
                for (int i = 0; i + 7 <= raw.Length; i += 7)
                {
                    double lon = ((x * 8192 + b[i] + 256 * b[i + 1]) / size - .5) * 360;
                    if (Abs(lon - center.Lon) > dx) continue;
                    double lat = Nav.FromY((y * 8192 + b[i + 2] + 256 * b[i + 3]) / size);
                    if (Abs(lat - center.Lat) > dy) continue;
                    int v = b[i + 4] + 256 * b[i + 5];
                    list.Add(new(new(lat, lon), Length(v >> 5), Length(v), Length(v >> 10), b[i + 6] * PI / 128));
                }
            }
        // The legacy, non-SCN5 charts have no native geometry. Preserve
        // large footprints and distribute the remainder across the sheet.
        const int limit=16000;
        if(list.Count>limit)
        {
            double Rank(Building b)
            {
                int seed=unchecked((int)(b.At.Lat*1e6)*147163+(int)(b.At.Lon*1e6)*19349663);
                return Max(b.Height*1.55,Max(b.Width,b.Depth))*(.65+(seed&1023)/1462d);
            }
            return list.OrderByDescending(Rank).Take(limit).ToList();
        }
        return list;
    }
}
