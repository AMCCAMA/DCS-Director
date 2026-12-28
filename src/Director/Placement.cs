using System.Globalization;
using static System.Math;
namespace Director;

public record Nation(int Id, string Name, string English, string Side)
{
    public override string ToString() => (Side == "blue" ? Ui.T("蓝方") : Side == "red" ? Ui.T("红方") : Ui.T("中立")) + " · " + (Ui.English && English.Length > 0 ? English : Name + (Name == English ? "" : " / " + English));
}
public record Store(int Index, string Clsid, string Label, string Required, string Forbidden)
{
    public string DisplayLabel => Clsid.StartsWith("{INV-SMOKE-", StringComparison.Ordinal) ? Ui.T(Label) : Label;
    public override string ToString() => DisplayLabel;
}
public class UnitType(int id, string kind, string model, string name, double capacity, string attributes)
{
    public int Id => id;
    public string Kind => kind;
    public string Model => model;
    public string Name => name;
    public bool Flying => Kind is "air" or "helo";
    public double Capacity => capacity;
    public double? EmptyMass,MaxMass;
    public List<RadioPreset> Defaults {get;}=[];
    public Dictionary<string,StoreInfo> Metadata {get;internal set;}=new();
    public string Attributes => attributes;
    public double Threat { get; init; }
    public bool Tacan { get; init; }
    public bool Eplrs {get;init;}
    public HashSet<int> Tasks {get;init;}=[];
    public Dictionary<int,RadioName[]> Callsigns {get;}=[];
    public RadioName[] Names(int country)
    {
        if (country is 0 or 1 or 17 or 18 or 19 or 24 or 27 or 67 or 68 or 78)return [];
        if (Callsigns.TryGetValue(country,out var own) || Callsigns.TryGetValue(2,out own))return own;
        string[] defaults=Service switch
        {
            "awacs"=>["Overlord","Magic","Wizard","Focus","Darkstar"],
            "tanker"=>["Texaco","Arco","Shell"],
            _=>["Enfield","Springfield","Uzi","Colt","Dodge","Ford","Chevy","Pontiac"]
        };
        return defaults.Select((n,i)=>new RadioName(i+1,n)).ToArray();
    }
    bool Has(string tag) => Attributes.Split(',').Contains(tag);
    public string Service => Kind=="ship" ? (Has("Aircraft Carriers") || Has("AircraftCarrier") || Tacan ? "carrier" : "")
        : !Flying ? "" : Has("AWACS") ? "awacs" : Has("Tankers") ? "tanker" : "";
    public HashSet<int> Countries = new();
    public SortedDictionary<int, List<Store>> Slots = new();
    public override string ToString() => Name == Model ? Model : Name + " · " + Model;
    public string Validate(Dictionary<int, Store> selected)
    {
        if(StationConflict(selected) is {} error)throw new IOException(error);
        return selected.Count == 0 ? "-" : string.Join('.', selected.OrderBy(x => x.Key).Select(x => $"{x.Key}x{x.Value.Index}"));
    }
    internal string? StationConflict(Dictionary<int,Store> selected,bool preserveImported=false)
    {
        foreach (var (slot, item) in selected.OrderBy(p=>p.Key))
        {
            // Imported stores unknown to this catalog still occupy a station.
            // Never let an unknown index through the live placement protocol.
            if(preserveImported && item.Index<0)continue;
            if (!Slots.TryGetValue(slot, out var options) || !options.Contains(item)) return Ui.F($"挂点 {slot} 与当前机型不匹配");
            foreach (bool need in new[] { true, false })
            {
                foreach (string rule in (need ? item.Required : item.Forbidden).Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    var a = rule.Split('=', 2);
                    if (a.Length != 2 || !int.TryParse(a[0], out int other)) return Ui.T("挂点限制格式错误");
                    var names = a[1].Split('|');
                    // CAT2 keeps an empty RHS for a required clear station.
                    // <CLEAN> is omitted by the catalog. Module-specific
                    // identifiers such as <CLEAN-200.5> remain explicit choices.
                    bool empty=names.Contains("") || names.Contains("<CLEAN>");
                    bool match = selected.TryGetValue(other, out var target)
                        ? a[1]=="*" || names.Contains(target.Clsid)
                        : need && empty;
                    if (match == need) continue;
                    if(need && names.All(id=>id is "" or "<CLEAN>"))
                        return Ui.F($"挂点 {slot:00} 已选挂载要求挂点 {other:00} 保持空挂。");
                    string Label(string id)
                    {
                        if(id is "" or "<CLEAN>")return Ui.T("空挂");
                        var name=Slots.GetValueOrDefault(other)?.Find(x=>x.Clsid==id)?.DisplayLabel;
                        return string.IsNullOrWhiteSpace(name)?id:name;
                    }
                    var labels=names.Select(Label).Distinct().Take(2);
                    return Ui.F($"挂点 {slot} {(need ? Ui.T("需要") : Ui.T("禁止"))} {other} 号挂点搭配 ") + (a[1] == "*" ? Ui.T("任何挂载") : string.Join(" / ", labels));
                }
            }
        }
        return null;
    }
}
public sealed class UnitCatalog
{
    public readonly List<Nation> Nations = [];
    internal readonly Dictionary<string,StoreInfo> StoreData=new();
    public readonly Dictionary<int, UnitType> Units = [];
    public readonly Dictionary<string, UnitType> ByType = new(StringComparer.Ordinal);
    public static UnitCatalog Parse(string raw, string session)
    {
        var c = new UnitCatalog();
        var lines = raw.Split('\n');
        var head = lines[0].TrimEnd('\r').Split('\t');
        if (head.Length < 2 || head[1] != session) throw new IOException(Ui.T("目录与当前任务不匹配"));
        if (head[0] != "CAT2") throw new IOException(Ui.T("主机目录读取失败 · ") + string.Join(" ", head.Skip(2)));
        Dictionary<int, string> sides = [];
        foreach (var line in lines.Skip(1))
        {
            var a = line.TrimEnd('\r').Split('\t');
            if (a.Length < 2) continue;
            var key = int.Parse(a[1], CultureInfo.InvariantCulture);
            switch (a[0])
            {
                case "B": sides[key] = a[2]; break;
                case "N": c.Nations.Add(new(key, a[2], a[3], sides.GetValueOrDefault(key, "neutral"))); break;
                case "U":
                    var type = new UnitType(key, a[2], a[3], a[4], double.Parse(a[5], CultureInfo.InvariantCulture), a[7])
                    {
                        Metadata=c.StoreData,
                        Threat = a.Length>10 && int.TryParse(a[10],out int m) ? m : 0,
                        Tacan = a.Length>11 && a[11]=="1",
                        Eplrs=a.Length>12 && a[12]=="1",
                        Tasks=a.Length>13?a[13].Split(',',StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToHashSet():[]
                    };
                    foreach (var value in a[6].Split(',', StringSplitOptions.RemoveEmptyEntries)) type.Countries.Add(int.Parse(value));
                    c.Units.Add(key, type); c.ByType.Add(a[3], type); break;
                case "M":
                    if(a.Length>=4 && c.Units.TryGetValue(key,out var frame))
                    {
                        frame.EmptyMass=double.TryParse(a[2],out var empty)&&empty>0 ? empty:null;
                        frame.MaxMass=double.TryParse(a[3],out var maxMass)&&maxMass>0 ? maxMass:null;
                    }
                    break;
                case "R":
                    if(a.Length>=8 && c.Units.TryGetValue(key,out var radioType) && double.TryParse(a[4],out var hz))
                        radioType.Defaults.Add(new(int.Parse(a[2]),int.Parse(a[3]),BriefData.Mhz(hz),a[7]=="1"?"FM":a[7]=="0"?"AM":"",a[6],a[5],true));
                    break;
                case "W":
                    if(a.Length>=8)c.StoreData[a[2]]=new(a[3],a[4],double.TryParse(a[5],out var weight)?weight:null,int.TryParse(a[6],out var count)?count:0,a[7]);
                    break;
                case "K":
                    var names=a[3].Split(';').Select(part=>part.Split('=',2)).Select(pair=>new RadioName(int.Parse(pair[0]),pair[1])).OrderBy(v=>v.Index).ToArray();
                    foreach(var country in a[2].Split(','))c.Units[key].Callsigns[int.Parse(country)]=names;
                    break;
                case "P":
                    var u = c.Units[key]; int slot = int.Parse(a[2]);
                    if (!u.Slots.TryGetValue(slot, out var list)) u.Slots[slot] = list = [];
                    list.Add(new(list.Count + 1, a[3], a[4], a[5], a[6])); break;
            }
        }
        if (c.Units.Count == 0 || c.Nations.Count == 0) throw new IOException(Ui.T("主机目录为空"));
        return c;
    }
}
public record OrderTarget(string Key, string Label)
{
    public override string ToString()=>Label;
    public static OrderTarget For(Group g, Member m, bool group) => group ?
        new($"g{g.Id}x{g.Native}", Ui.T("组 · ") + g.Name) : new($"u{g.Id}x{g.Native}x{m.Id}", Ui.T("单位 · ") + m.Name);
    public (Group group, Member member)? Find(Snapshot s)
    {
        var a = Key[1..].Split('x');
        if (a.Length < 2 || !s.Groups.TryGetValue(a[0], out var g) || g.Native != a[1]) return null;
        var m = Key[0] == 'g' ? g.Members.FirstOrDefault() : g.Members.FirstOrDefault(x => a.Length == 3 && x.Id == a[2]);
        return m == null ? null : (g, m);
    }
    public static string Encode(IReadOnlyList<OrderTarget> items, Snapshot snap, string? side)
    {
        if (items.Count is 0 or > 50) throw new IOException(Ui.T("请添加 1 至 50 个目标"));
        if (items.DistinctBy(x => x.Key).Count() != items.Count) throw new IOException(Ui.T("目标重复"));
        foreach (var target in items)
        {
            var hit = target.Find(snap) ?? throw new IOException(target.Label + Ui.T(" 已离场，请移除"));
            if (side != null && (hit.group.Side == side || hit.group.Side == "neutral" || side == "neutral")) throw new IOException(Ui.T("只能攻击敌对目标 · ") + target.Label);
        }
        return string.Join('.', items.Select(x => x.Key));
    }
}
public record CurrentOrder(string Role, string Move, double Speed, string Queue, int Index, string Status);
public sealed class DraftUnit(Geo at, double alt)
{
    public Geo At = at;
    public double Alt = alt;
}
public sealed class Deployment
{
    public required string Session;
    public required Nation Country;
    public required UnitType Type;
    public double Speed, Heading, Fuel;
    public string Role = "idle", Move = "off";
    public bool Agl;
    public CrewSettings Crew = new();
    public Dictionary<int, Store> Stores = [];
    public List<OrderTarget> Targets = [];
    public List<DraftUnit> Members = [];
    public List<DraftUnit> Waypoints=[];
    public string? NextAltitude;
    public string? Receipt;
    public bool Pending;
    public bool Frozen => Pending || Receipt != null;
    public void Populate(Geo at, int count, double altitude)
    {
        if (count < 1 || count > (Type.Flying ? 4 : 50)) throw new IOException(Ui.T("编组数量超限"));
        double spacing = Type.Kind switch { "air" => 160, "helo" => 90, "ship" => 800, _ => 26 };
        double yaw = Heading * Nav.Rad;
        for (int i = 0; i < count; i++)
        {
            double side = (i % 2 == 0 ? -1 : 1) * ((i + 1) / 2) * spacing;
            double forward = -((i + 1) / 2) * spacing;
            if (!Type.Flying && Move == "road") { side = 0; forward = -i * spacing; }
            var p = new View(at, 1).Offset(forward * Sin(yaw) + side * Cos(yaw), forward * Cos(yaw) - side * Sin(yaw));
            Members.Add(new(p, Type.Flying ? altitude : 0));
        }
    }
    public string ToCommand(Snapshot s)
    {
        if (s.Session != Session || s.Protocol != 2) throw new IOException(Ui.T("请重新连接当前任务的新版主机插件"));
        if (Frozen || Members.Count < 1 || Members.Count > (Type.Flying ? 4 : 50)) throw new IOException(Ui.T("此编组已提交或数量超限"));
        if(Waypoints.Count>0 && (!s.Placement2 || !Type.Flying || Role!="idle" || Waypoints.Count>24))
            throw new IOException(Ui.T("预设航路需要新版主机插件和普通飞行任务"));
        if(Waypoints.Any(w=>!w.At.Valid || !double.IsFinite(w.Alt) || w.Alt>15000 || w.Alt<(Agl?(Type.Kind=="helo"?30:100):0)))
            throw new IOException(Ui.T("请检查预设航点位置及高度"));
        var settings = s.Orders3 ? Crew.Encode(Type) + (s.Operations?Crew.Operations(Type,Country.Id,Members.Count,Role):"") + " " : "";
        if (!s.Orders3 && (Role=="support" || Crew.Skill!="High" || Type.Service!=""))
            throw new IOException(Ui.T("请先升级主机插件，旧版无法应用等级与电台配置"));
        var assignments = Type.Validate(Stores);
        var targets = Role == "target" ? OrderTarget.Encode(Targets, s, Country.Side) : "-";
        var positions = string.Join(" ", Members.Select(m => FormattableString.Invariant($"{m.At.Lat:F7} {m.At.Lon:F7} {m.Alt:F2}")));
        if(Waypoints.Count>0)positions+=" way "+string.Join(" ",Waypoints.Select(p=>FormattableString.Invariant($"{p.At.Lat:F7} {p.At.Lon:F7} {p.Alt:F2}")));
        double speed=Type.Kind=="ground" && Role!="target"?0:Speed;
        return FormattableString.Invariant($"place {Country.Id} {Type.Id} {speed:0.######} {Members.Count} {(Agl ? "A" : "M")} {Fuel:0} {Heading:0.##} {Role} {Move} {assignments} {targets} {settings}{positions}");
    }
}
