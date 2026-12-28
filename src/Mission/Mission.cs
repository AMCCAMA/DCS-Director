using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using static System.Math;
namespace Director;

public readonly record struct Geo(double Lat, double Lon)
{
    public bool Valid => double.IsFinite(Lat) && double.IsFinite(Lon) && Abs(Lat) <= 85 && Abs(Lon) <= 180;
    public override string ToString() => $"{Abs(Lat):F5}°{(Lat >= 0 ? "N" : "S")}  {Abs(Lon):F5}°{(Lon >= 0 ? "E" : "W")}";
}
public sealed record Unit(string Name, string Type, string Skill, Geo? Location = null, double? Height = null, double? Course = null)
{
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Stores {get;init;}
    public AircraftCard? Card {get;init;}
}
public record class Waypoint(double Lat, double Lon, string Name = "", double Alt = 0, double Speed = 70, bool Agl = false, double? Eta = null, string Remark = "", string Info = "", int? Number = null)
{
    public int? SourceIndex {get;init;}
    public SupportOrder? Order {get;init;}
    [JsonIgnore] public Geo Pos => new(Lat, Lon);
}
public sealed record Mark(double Lat, double Lon, string Label);
public sealed record Frame(double X, double Y, double Scale);
public sealed class Flight
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = Ui.T("新建航线");
    public string Category { get; set; } = "plane";
    public string Side { get; set; } = "custom";
    public string Country { get; set; } = "";
    public string Notes { get; set; } = "";
    public string Task {get;set;}="";
    public string Callsign {get;set;}="";
    public bool NumericCallsign {get;set;}
    public int CountryId {get;set;}=2;
    public string Tacan {get;set;}="";
    public string Contact {get;set;}="";
    public List<string> SupportIds {get;set;}=[];
    public string Departure {get;set;}="";
    public string Arrival {get;set;}="";
    public List<ShipBase> Decks {get;set;}=[];
    [JsonIgnore] public bool PlayerFlight=>Units.Any(u=>u.Skill is "Client" or "Player");
    [JsonIgnore] public bool BriefTarget=>!Support && Category is "plane" or "helicopter";
    [JsonIgnore] public bool Support => Category is "plane" or "helicopter" &&
        (Task is "Tanker" or "AWACS" or "Refueling" || Units.Any(u=>BriefData.Type(u.Type)?.Service is "awacs" or "tanker"));
    public string PointLabel(int i)=>(Points[i].Number??i).ToString("00");
    public string Color { get; set; } = "#48e9d4";
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public bool? UseMapTint { get; set; }
    public double Start { get; set; }
    public bool Late { get; set; }
    public Frame? Frame { get; set; }
    public List<Waypoint> Points { get; set; } = [];
    public List<Unit> Units { get; set; } = [];
    public List<Mark> Marks { get; set; } = [];
    [JsonIgnore] public bool Selected { get; set; }
    [JsonIgnore] public string Kind => Category switch { "plane" => Ui.T("固定翼"), "helicopter" => Ui.T("直升机"), "vehicle" => Ui.T("地面"), "ship" => Ui.T("舰船"), _ => Ui.T("静态") };
    [JsonIgnore] public string Team => Side switch { "blue" => Ui.T("蓝方"), "red" => Ui.T("红方"), "custom" => Ui.T("自建"), _ => Ui.T("中立") };
    [JsonIgnore] public string Caption => Ui.F($"{Team} · {Kind}   {Units.Count} 单位   {Points.Count} 点");
    [JsonIgnore] public string Search => Name + " " + string.Join(" ", Units.Select(u => u.Name + " " + u.Type));
    public override string ToString() => Name;
    public Leg[] Plan()
    {
        double t = Start, total = 0;
        var list = new Leg[Points.Count];
        for (int i = 0; i < Points.Count; i++)
        {
            var p = Points[i]; double dist = 0, bearing = 0;
            if (i > 0)
            {
                var a = Points[i - 1];
                (dist, bearing) = Nav.Inverse(a.Pos, p.Pos);
                total += dist;
                double v = a.Speed > 0 ? a.Speed : p.Speed > 0 ? p.Speed : Category switch { "plane" => 140, "helicopter" => 45, "ship" => 6, _ => 10 };
                t = p.Eta > t ? p.Eta.Value : t + dist / v;
            }
            list[i] = new(i, p, t, dist, total, bearing);
        }
        return list;
    }
    public static Waypoint At(Leg[] steps, double t)
    {
        if (t <= steps[0].T) return steps[0].P;
        int i = Array.FindIndex(steps, q => q.T > t);
        if (i < 1) return steps[^1].P;
        var a = steps[i - 1]; var b = steps[i]; var k = (t - a.T) / (b.T - a.T);
        double mix(double x, double y) => x + k * (y - x);
        return new(mix(a.P.Lat, b.P.Lat), mix(a.P.Lon, b.P.Lon), "", mix(a.P.Alt, b.P.Alt), a.P.Speed, k < .5 ? a.P.Agl : b.P.Agl);
    }
}
public record Leg(int Index, Waypoint P, double T, double Dist, double Total, double Heading)
{
    public string Label => $"{Index:00}   {(string.IsNullOrEmpty(P.Name) ? Ui.T("航路点") : P.Name)}";
    public string Summary => $"{Nav.Time(T)}    {P.Alt:0} m    {P.Speed * 3.6:0} km/h";
}
public partial record Mission(string Title, string Theatre, double Clock, List<Flight> Groups, Geo? BlueBull = null, Geo? RedBull = null)
{
    [JsonIgnore] public string? Source {get;set;}
    public string? SourceHash {get;set;}
    public SheetUnits Print {get;set;}=new();
}
public record Project(Mission Mission, string[] Selected, string Focus, string Style = "relief", string Format = "KneeStudio/1", bool Names = true, Dictionary<string, bool>? Layers = null);
public static class Files
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
    public static readonly string[] Colors = ["#48e9d4", "#ffc05b", "#99adff", "#ff879c", "#b5ef74", "#e9a6ff", "#6cd5ff", "#ffa47a"];
    public static Project Demo()
    {
        var a = new Flight
        {
            Name = Ui.T("云雀 01 · 山谷环飞"),
            Id = "a",
            Side = "blue",
            Units = [new(Ui.T("云雀 1"), "Cessna 208", "Client")],
            Points = [new(43.047, 42.727, Ui.T("米西提亚"), 1580, 80), new(43.024, 42.788, Ui.T("东谷"), 2420, 90), new(42.986, 42.778, Ui.T("山口"), 2760, 82), new(42.973, 42.669, Ui.T("河谷"), 2180, 80), new(43.012, 42.604, Ui.T("西岸"), 2340, 85), new(43.046, 42.706, Ui.T("回场"), 1620, 70)]
        };
        var b = new Flight
        {
            Name = Ui.T("海风 02 · 转场"),
            Id = "b", UseMapTint=true,
            Color = Colors[1],
            Side = "blue",
            Category = "helicopter",
            Units = [new(Ui.T("海风 1"), "Bell 206", "Client")],
            Points = [new(42.996, 42.602, Ui.T("出发"), 1800, 46), new(43.048, 42.721, Ui.T("中转"), 1850, 45), new(43.066, 42.801, Ui.T("到达"), 2250, 41)]
        };
        return new(new(Ui.T("高加索 · 山地航线练习"), "Caucasus", 28800, [a, b]), ["a", "b"], "a");
    }
    public static Project Open(string path)
    {
        if (!path.EndsWith(".miz", StringComparison.OrdinalIgnoreCase))
        {
            if (new FileInfo(path).Length > 64 * 1024 * 1024) throw new InvalidDataException(Ui.T("工程超过 64 MB"));
            var p = JsonSerializer.Deserialize<Project>(File.ReadAllBytes(path), Json) ?? throw new InvalidDataException();
            if (p.Format != "KneeStudio/1" || p.Mission.Groups.Count == 0 || p.Mission.Groups.Select(g => g.Id).Distinct().Count() != p.Mission.Groups.Count) throw new InvalidDataException(Ui.T("无法识别工程"));
            foreach (var g in p.Mission.Groups)
            {
                if (g.Points.Count == 0 || g.Points.Any(w => !w.Pos.Valid || w.Speed < 0 || w.Speed > 1e5 || Abs(w.Alt) > 1e6 || w.Eta > 1e8) || g.Start < 0 || g.Start > 1e8 || !Regex.IsMatch(g.Color, "^#[0-9a-fA-F]{6}$") || g.Marks.Any(m => !new Geo(m.Lat, m.Lon).Valid) || g.Frame is { } f && (!(f.Scale > 0) || f.X is < 0 or > 1 || f.Y is < 0 or > 1)) throw new InvalidDataException(Ui.T("无效航路"));
            }
            return p;
        }
        using var zip = ZipFile.OpenRead(path);
        return FromArchive(zip,path);
    }
    internal static Project FromArchive(ZipArchive zip,string path,MissionEdit? edit=null)
    {
        long budget = 64 * 1024 * 1024;
        string Read(string name)
        {
            var f = zip.Entries.FirstOrDefault(v => v.FullName.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (f == null) return "";
            if ((budget -= f.Length) < 0) throw new InvalidDataException(Ui.T("任务数据超过 64 MB"));
            using var stream = f.Open(); using var reader = new StreamReader(stream, edit==null?Encoding.UTF8:new UTF8Encoding(false,true)); return reader.ReadToEnd();
        }
        var raw=Read("mission");
        var mission = new LuaData(raw,edit!=null).Read("mission");
        if(edit!=null){edit.Text=raw;edit.Root=mission;}
        var dict = new Table();
        foreach (string language in new[] { "DEFAULT", "CN", "ZH_CN" })
        {
            var str = Read("l10n/" + language + "/dictionary");
            if (!string.IsNullOrWhiteSpace(str)) foreach (var (k, v) in new LuaData(str).Read("dictionary")) dict[k] = v;
        }
        string Name(Table t) { var key = t.Str("name").Trim(); return (dict.GetValueOrDefault(key) as string ?? key).Trim(); }
        var theatre = mission.Str("theatre", Read("theatre").Trim());
        var proj = Nav.Projection(theatre);
        Geo LL(Table p) => Nav.Unproject(p.Num("y"), p.Num("x"), proj);
        Geo? Bull(string side)
        {
            var t=mission.Sub("coalition").Sub(side).Sub("bullseye");
            return t.Placed && LL(t) is {Valid:true} pos ? pos : null;
        }
        var groups = new List<Flight>();
        foreach (var side in new[] { "blue", "red", "neutrals", "neutral", "custom" })
            foreach (var c in mission.Sub("coalition").Sub(side).Sub("country").Entries)
                foreach (var kind in new[] { "plane", "helicopter", "ship", "vehicle", "static" })
                    foreach (var g in c.Sub(kind).Sub("group").Entries)
                    {
                        var units = g.Sub("units").Entries.ToList();
                        var pts = g.Sub("route").Sub("points").Entries.Where(a => a.Placed).ToList();
                        if (pts.Count == 0) { var pos = units.FirstOrDefault(a => a.Placed) ?? g; if (!pos.Placed) continue; pts.Add(pos); }
                        var group = new Flight
                        {
                            Id = $"{side}-{g.Str("groupId", "x")}-{groups.Count}",
                            Name = Name(g),
                            Side = side,
                            Country = c.Str("name"), CountryId=(int)c.Num("id"),
                            Category = kind,
                            Late = g.Flag("lateActivation"),
                            Start = Max(0, g.Num("start_time") > 0 ? g.Num("start_time") : pts[0].Num("ETA"))
                        };
                        BriefData.ReadGroup(g,group,units.FirstOrDefault());
                        foreach (var u in units) group.Units.Add(new(Name(u), u.Str("type"), u.Str("skill"), u.Placed ? LL(u) : null,
                            u.ContainsKey("alt") && (kind=="plane"||kind=="helicopter")?u.Num("alt"):null,
                            u.ContainsKey("heading")?u.Num("heading")/Nav.Rad:null)
                        {
                            Card = kind is "plane" or "helicopter" ? BriefData.ReadCard(u) : null,
                            Stores = u.Sub("payload").Sub("pylons").Entries.Select(p=>p.Str("CLSID")).Where(id=>id!="").ToArray()
                        });
                        if (group.Name == "") group.Name = group.Units.FirstOrDefault()?.Name ?? group.Id;
                        var routeNumbers=g.Sub("route").Sub("points").Indexed.ToDictionary(a=>a.value,a=>a.index);
                        foreach (var p in pts)
                        {
                            var pos = LL(p);
                            if (!pos.Valid) throw new InvalidDataException(Ui.T("战区坐标越界"));
                            group.Points.Add(new(pos.Lat, pos.Lon, Name(p), p.Num("alt"), Max(0, p.Num("speed")), p.Str("alt_type") == "RADIO" || kind is "vehicle" or "static", group.Points.Count > 0 && p.Num("ETA") > 0 ? p.Num("ETA") : null,
                                "",BriefData.PointInfo(p),routeNumbers.TryGetValue(p,out var ordinal)?Max(0,ordinal-1):null){SourceIndex=ordinal>0?ordinal:null,Order=group.Support?BriefData.ReadSupportOrder(p):null});
                        }
                        if(kind=="ship")BriefData.ReadDecks(g,group);
                        if(group.BriefTarget)
                        {
                            group.Departure=BriefData.BaseKey(pts[0]);
                            if(pts.Count>1)group.Arrival=BriefData.BaseKey(pts[^1]);
                        }
                        edit?.Groups.Add(group.Id,g);
                        groups.Add(group);
                    }
        if (groups.Count == 0) throw new InvalidDataException(Ui.T("任务里没有可定位的编组"));
        groups = groups.OrderByDescending(g=>g.PlayerFlight && g.BriefTarget).ThenByDescending(g => (g.Points.Count > 1 ? 8 : 0) + (g.Units.Any(u => u.Skill is "Client" or "Player") ? 4 : 0) + (g.Side == "blue" ? 2 : 0) + (g.Category == "plane" ? 1 : 0)).ThenByDescending(g => g.Points.Count).ToList();
        for (int i = 0; i < groups.Count; i++) { groups[i].Color = Colors[i % Colors.Length]; groups[i].UseMapTint=true; }
        return new(new(Path.GetFileNameWithoutExtension(path), theatre, mission.Num("start_time"), groups,Bull("blue"),Bull("red")) {Source=Path.GetFullPath(path),SourceHash=MissionEdit.Hash(raw),Weather=FlightWeather.Read(mission.Sub("weather"))}, [groups[0].Id], groups[0].Id);
    }
}
internal class Table : Dictionary<string, object?>
{
    internal LuaSource? Source;
    static readonly Table EmptyTable = new();
    public Table Sub(string k) => this.GetValueOrDefault(k) as Table ?? EmptyTable;
    public string Str(string k, string d = "") => this.GetValueOrDefault(k)?.ToString() ?? d;
    public double Num(string k) => this.GetValueOrDefault(k) is double x ? x : 0;
    public IEnumerable<(int index,Table value)> Indexed=>this.Where(kv=>int.TryParse(kv.Key,out _) && kv.Value is Table)
        .Select(kv=>(index:int.Parse(kv.Key),value:(Table)kv.Value!)).OrderBy(x=>x.index);
    public bool Placed => this.GetValueOrDefault("x") is double && this.GetValueOrDefault("y") is double;
    public bool Flag(string k) => this.GetValueOrDefault(k) is true;
    public IEnumerable<Table> Entries => this.OrderBy(kv => int.TryParse(kv.Key, out var n) ? n : int.MaxValue).Select(kv => kv.Value).OfType<Table>();
}
// Data-only grammar. No Lua interpreter or extraction of archive paths.
internal sealed class LuaData(string input,bool track=false)
{
    int pos, entries;
    char C => pos < input.Length ? input[pos] : '\0';
    bool Starts(string s) => input.AsSpan(pos).StartsWith(s, StringComparison.Ordinal);
    Exception Bad() => new InvalidDataException(Ui.F($"第 {pos} 个字符附近出现不支持的任务语法"));
    bool Long(out string s)
    {
        s = ""; if (C != '[') return false; int p = pos + 1;
        while (p < input.Length && input[p] == '=') p++;
        if (p >= input.Length || input[p] != '[') return false;
        var end = "]" + new string('=', p - pos - 1) + "]"; pos = p + 1;
        int q = input.IndexOf(end, pos, StringComparison.Ordinal); if (q < 0) throw Bad();
        s = input[pos..q].TrimStart('\r', '\n'); pos = q + end.Length; return true;
    }
    void Skip()
    {
        while (true)
        {
            while (char.IsWhiteSpace(C)) pos++;
            if (!Starts("--")) return;
            pos += 2;
            if (!Long(out _)) { while (C != '\0' && C != '\n') pos++; }
        }
    }
    bool Eat(char c) { Skip(); if (C != c) return false; pos++; return true; }
    void Take(char c) { if (!Eat(c)) throw Bad(); }
    string Id() { Skip(); var start = pos; while (char.IsLetterOrDigit(C) || C == '_') pos++; if (start == pos) throw Bad(); return input[start..pos]; }
    object? Value(int d)
    {
        Skip(); if (d > 96 || ++entries > 3000000) throw Bad();
        if (Eat('{'))
        {
            Table t = new(); int i = 1;
            if(track)t.Source=new LuaSource(pos-1);
            while (!Eat('}'))
            {
                int start=pos;
                string? key = null;
                if (C == '[' && pos + 1 < input.Length && input[pos + 1] is not ('[' or '='))
                {
                    pos++; key = Value(d + 1)?.ToString() ?? throw Bad(); Take(']'); Take('=');
                }
                else if (char.IsLetter(C) || C == '_')
                {
                    int prev = pos; key = Id(); if (!Eat('=')) { pos = prev; key = null; }
                }
                bool implicitKey=key==null;
                key ??= (i++).ToString();
                Skip();
                int from=pos;
                if(track && t.ContainsKey(key))throw new InvalidDataException(Ui.F($"任务含重复字段 {key}，无法安全同步"));
                var value=t[key]=Value(d+1);
                int to=pos;
                if (!Eat(',') && !Eat(';') && C != '}') throw Bad();
                t.Source?.Fields.Add(new(key,start,from,to,pos,value,implicitKey));
            }
            if(t.Source!=null)t.Source.End=pos;
            return t;
        }
        if (Long(out var str)) return str;
        if (C is '"' or '\'')
        {
            var quote = C; pos++; var sb = new StringBuilder();
            while (pos < input.Length)
            {
                var ch = input[pos++]; if (ch == quote) return sb.ToString();
                if (ch == '\\' && pos < input.Length)
                {
                    ch = input[pos++];
                    if (char.IsAsciiDigit(ch)) { int n = ch - '0'; for (int k = 1; k < 3 && char.IsAsciiDigit(C); k++) n = n * 10 + input[pos++] - '0'; ch = (char)n; }
                    else if (ch == 'x' && pos + 2 <= input.Length) { ch = (char)Convert.ToByte(input.Substring(pos, 2), 16); pos += 2; }
                    else if (ch == '\r' && C == '\n') { pos++; ch = '\n'; }
                    else ch = ch switch { 'n' => '\n', 'r' => '\r', 't' => '\t', 'b' => '\b', _ => ch };
                }
                sb.Append(ch);
            }
            throw Bad();
        }
        if (Starts("0x") || Starts("0X")) { pos += 2; return (double)Convert.ToInt64(Id(), 16); }
        if (char.IsAsciiDigit(C) || C is '-' or '+' or '.')
        {
            int s = pos; while (char.IsAsciiDigit(C) || C is '-' or '+' or 'e' or 'E' or '.') pos++;
            if (double.TryParse(input.AsSpan(s, pos - s), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v)) return v;
            throw Bad();
        }
        return Id() switch { "true" => true, "false" => false, "nil" => null, _ => throw Bad() };
    }
    public Table Read(string name)
    {
        Skip(); if (C != '{') { var id = Id(); if (id == "local") id = Id(); if (id == name) Take('='); else if (id != "return") throw Bad(); }
        var table = Value(0) as Table ?? throw Bad(); Eat(';'); Skip(); if (pos != input.Length) throw Bad(); return table;
    }
}
