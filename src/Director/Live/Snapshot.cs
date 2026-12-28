namespace Director;

public class Snapshot
{
    public string Session = "", Title = "", Theatre = "";
    public bool Placement2;
    public int Protocol;
    public bool Orders3, WeaponFeed, Operations, Roster, DirectorTools, DirectorV2;
    public List<string> Online = [];
    public bool LaserFeedback;
    public record Laser(string Token, OrderTarget Target, Geo? Point)
    {
        public string Tracking { get; init; } = "legacy";
        public Geo? Spot { get; init; }
        public double? SpotAltitude { get; init; }
        public bool Confirmed => Tracking == "tracked" && Spot != null;
    }
    public Dictionary<string,Laser> Lasers = [];
    public Geo? Bullseye;
    public Geo? BlueBull, RedBull;
    public Dictionary<string, CurrentOrder> Orders = [];
    public long Frame;
    public double Seconds;
    public bool Paused;
    public int Joining;
    public string Performance="";
    public Dictionary<string, Group> Groups = [];
    public Dictionary<string, Template> Templates = [];
    // Poll creates a fresh snapshot. Compare only fields that affect list
    // order, search, icons or labels. Movement alone never rebuilds the list.
    internal bool SameRoster(Snapshot? prior)
    {
        if(prior==null || prior.Title!=Title || prior.Groups.Count!=Groups.Count)return false;
        var before=prior.Groups.Values.GetEnumerator();
        foreach(var group in Groups.Values)
        {
            if(!before.MoveNext())return false;
            var old=before.Current;
            if(group.Id!=old.Id || group.Native!=old.Native || group.Model!=old.Model ||
                group.Side!=old.Side || group.Kind!=old.Kind || group.Name!=old.Name ||
                group.Members.Count!=old.Members.Count)return false;
            for(int i=0;i<group.Members.Count;i++)
            {
                var a=group.Members[i];
                var b=old.Members[i];
                if(a.Id!=b.Id || a.Name!=b.Name || a.Model!=b.Model ||
                    a.Player!=b.Player || a.PlayerName!=b.PlayerName)return false;
            }
        }
        return true;
    }

    public static Snapshot Read(string state)
    {
        var s = new Snapshot();
        var seats=new List<(string Id,string Name,string Unit)>();
        // Group and unit records dominate each simulator frame. Parse numeric
        // fields directly, copying only values that live beyond this line.
        Span<Range> fields=stackalloc Range[24];
        var input=state.AsSpan();
        foreach(var row in input.Split('\n'))
        {
            var line=input[row].TrimEnd('\r');
            if(line.StartsWith("U\t") || line.StartsWith("V\t"))
            {
                int count=line.Split(fields,'\t');
                var record=new Record(line,fields[..count]);
                if(line[0]=='U')s.AddGroup(record);
                else s.AddMember(record);
                continue;
            }
            var a = line.ToString().Split('\t');
            double D(int i) => double.Parse(a[i]);
            switch (a[0])
            {
                case "FEATURE": s.Orders3 = a.Contains("orders3"); s.WeaponFeed = a.Contains("weapons1"); s.Operations=a.Contains("ops2"); s.Roster=a.Contains("roster2"); break;
                case "TOOLS": s.LaserFeedback=a.Contains("laser3"); s.Placement2=a.Contains("placement2"); s.DirectorV2=a.Contains("director2"); s.DirectorTools=s.DirectorV2||a.Contains("director1"); break;
                case "LASER":
                {
                    var laser = new Laser(a[2],new(a[3],a[3]),a.Length>=6 && a[3]=="point" ? new Geo(D(4),D(5)) : null)
                        { Tracking = a.Length >= 7 ? a[6] : "legacy" };
                    if (a.Length >= 10 && double.TryParse(a[7], out var lat) && double.TryParse(a[8], out var lon) &&
                        double.TryParse(a[9], out var alt) && double.IsFinite(alt) && new Geo(lat,lon).Valid)
                        laser = laser with { Spot = new Geo(lat,lon), SpotAltitude = alt };
                    s.Lasers[a[1]] = laser;
                    break;
                }
                case "ONLINE": if(a.Length>1)s.Online.Add(a[1].Trim()); break;
                case "G": s.Protocol = int.Parse(a[1]); break;
                case "C": s.Bullseye = new Geo(D(1), D(2)); break;
                case "BULL":
                    var reference=new Geo(D(2),D(3));
                    if(reference.Valid){if(a[1]=="blue")s.BlueBull=reference;else if(a[1]=="red")s.RedBull=reference;}
                    break;
                case "O": s.Orders[a[1]] = new(a[2], a[3], D(4), a[5], int.Parse(a[6]), a[7]); break;
                case "E": throw new IOException(Ui.HostText(a[1]));
                case "S": s.Session = a[1]; s.Paused = a[2] == "1"; s.Title = a[3]; break;
                case "H": s.Theatre = a[1]; break;
                case "Q": s.Frame = long.Parse(a[1]); s.Seconds = D(2); break;
                case "PERF":
                    if(a.Length>=4 && double.TryParse(a[1],out var frame) && double.TryParse(a[2],out var hook)
                        && int.TryParse(a[3],out var latency))
                        s.Performance=Ui.F($"主机最大帧间隔 {frame:0.#} ms   ·   插件峰值 {hook:0.#} ms")+(latency>=0?Ui.F($"   ·   最高延迟 {latency} ms"):"");
                    break;
                case "J": s.Joining = int.Parse(a[1]); break;
                case "CREW":
                    if(a.Length>=3 && !string.IsNullOrWhiteSpace(a[2]))
                    {
                        seats.Add((a[1],a[2].Trim(),a.Length>3?a[3]:""));
                    }
                    break;
                case "T": s.Templates.Add(a[1], new(a[1], a[2], a[3], a[4])); break;
                case "P": s.Templates[a[1]].Info = a[2] + " " + a[3] + "  " + a[4] + " kg"; break;
                case "D": s.Templates[a[1]].DisplaySmoke[int.Parse(a[2])] = a[3]; break;
            }
        }
        if(seats.Count>0)s.ApplySeats(seats);
        if (s.Session == "" || s.Theatre == "" || s.Frame < 1) throw new IOException(Ui.T("等待完整快照"));
        return s;
    }

    readonly ref struct Record
    {
        readonly ReadOnlySpan<char> line;
        readonly ReadOnlySpan<Range> fields;
        public Record(ReadOnlySpan<char> line,ReadOnlySpan<Range> fields)
        {
            this.line=line;
            this.fields=fields;
        }

        public int Count=>fields.Length;
        public ReadOnlySpan<char> this[int index]=>line[fields[index]];
        public string Text(int index)=>this[index].ToString();
        public double Number(int index)=>double.Parse(this[index]);
    }

    void AddGroup(Record row)
    {
        var route=new List<Geo>();
        if(!row[14].SequenceEqual("-"))
        {
            var values=row[14].Split(',');
            while(values.MoveNext())
            {
                var lat=row[14][values.Current];
                if(!values.MoveNext())break;
                route.Add(new(double.Parse(lat),double.Parse(row[14][values.Current])));
            }
        }
        string id=row.Text(1),kind=row.Text(3);
        var levels=row.Count>19 && !row[19].SequenceEqual("-") && kind is "air" or "helo"
            ?row.Text(19).Split(','):[];
        Groups.Add(id,new(id,row.Text(2),kind,row.Text(4),row.Text(5),new(row.Number(7),row.Number(8)),
            row.Text(12),row.Text(16),row.Text(17),route)
        {
            Levels=levels.Length==route.Count?Array.ConvertAll(levels,RouteHeight.Read):[]
        });
    }

    void AddMember(Record row)
    {
        bool player=row[5].SequenceEqual("1");
        var members=Groups.GetAlternateLookup<ReadOnlySpan<char>>()[row[1]].Members;
        members.Add(new(row.Text(2),row.Text(3),row.Text(4),player,new(row.Number(6),row.Number(7)),
            row.Number(8),row.Number(9),row.Number(10),row[12].SequenceEqual("-")?"":Ui.F($"油量 {row.Number(12):0%}"),
            row[14].SequenceEqual("-")?"":row.Text(14))
        {
            PlayerName=row.Count>21 && player?row[21].Trim().ToString():"",
            Life=row.Count>20?row.Number(20):row.Number(11),
            InitialLife=row.Count>18 && double.TryParse(row[18],out var hp) && hp>0?hp:null,
            Callsign=row.Count>19?row.Text(19):"",
            Threat=row.Count>15?row.Number(15):0,
            Ammo=row.Count>16 && int.TryParse(row[16],out int count)?count:null,
            Weapons=row.Count>17 && !row[17].IsEmpty?row.Text(17).Split(',',StringSplitOptions.RemoveEmptyEntries):[]
        });
    }

    void ApplySeats(List<(string Id,string Name,string Unit)> seats)
    {
        // Rebuild per frame so released seats never retain an occupant. Only
        // index requested names/IDs and retain the first match in mission order.
        var byName=new Dictionary<string,Member?>(StringComparer.Ordinal);
        var byId=new Dictionary<string,Member?>(StringComparer.Ordinal);
        foreach(var seat in seats)
        {
            if(seat.Unit.Length>0)byName.TryAdd(seat.Unit,null);
            byId.TryAdd(seat.Id,null);
        }
        foreach(var group in Groups.Values)
        {
            if(group.Kind=="static")continue;
            foreach(var unit in group.Members)
            {
                if(byName.TryGetValue(unit.Name,out var name) && name==null)byName[unit.Name]=unit;
                if(byId.TryGetValue(unit.Id,out var id) && id==null)byId[unit.Id]=unit;
            }
        }
        var crew=new Dictionary<string,List<string>>();
        foreach(var seat in seats)
        {
            var unit=byName.GetValueOrDefault(seat.Unit)??byId[seat.Id];
            if(unit==null){Online.Add(seat.Name);continue;}
            if(!crew.TryGetValue(unit.Id,out var names))crew[unit.Id]=names=[];
            names.Add(seat.Name);
        }
        foreach(var group in Groups.Values)
            for(int i=0;i<group.Members.Count;i++)
            {
                var member=group.Members[i];
                if(crew.TryGetValue(member.Id,out var names))
                    group.Members[i]=member with { Player=true,PlayerName=string.Join("、",names.Prepend(member.PlayerName).Where(n=>n!="").Distinct()) };
            }
    }
}
