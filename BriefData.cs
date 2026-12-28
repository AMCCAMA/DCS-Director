using System.IO.Compression;

namespace Director;

public sealed class SheetUnits
{
    public bool Zulu {get;set;}
    public int? UtcMinutes {get;set;}
    public bool Feet {get;set;}
    public bool Knots {get;set;}
    public bool Nautical {get;set;}
    public string Distance(double m)=>Nautical?$"{m/1852:0.##} NM":$"{m/1000:0.##} km";
    public string Speed(double mps)=>Knots?$"{mps*3.6/1.852:0.#}":$"{mps*3.6:0.#}";
    public string Level(double m)=>Feet?$"{m/.3048:0}":$"{m:0}";
}

public record RadioPreset(int Radio,int Channel,double Frequency,string Mode="",string Label="",string Device="",bool Default=false);
public record StoreInfo(string Picture,string Category,double? Weight,int Count,string Name)
{
    public string Family=>Category switch
    {
        "AIR-TO-AIR"=>Ui.T("空空导弹"),"MISSILES"=>Ui.T("空地导弹"),"ROCKETS"=>Ui.T("火箭弹"),"BOMBS"=>Ui.T("炸弹"),
        "PODS"=>Ui.T("吊舱"),"FUEL TANKS"=>Ui.T("副油箱"),"TORPEDOES"=>Ui.T("鱼雷"),"CLEAN"=>Ui.T("空挂"),_=>Ui.T("其他")
    };
}
public class AircraftCard
{
    public SortedDictionary<int,string> Stations {get;set;}=[];
    public List<RadioPreset> Channels {get;set;}=[];
    public double? Fuel {get;set;}
    public double? Chaff {get;set;}
    public double? Flare {get;set;}
    public double? Gun {get;set;}
    public double? Empty {get;set;}
    public string? Preset {get;set;}
    public double? PayloadMass()
    {
        double mass=0;
        foreach(var clsid in Stations.Values)
        {
            if(BriefData.Info(clsid).Weight is not double kg)return null;
            mass+=kg;
        }
        return mass;
    }
    public double? Gross()=>Empty+Fuel+PayloadMass();
    public static string Kg(double? v)=>v.HasValue?$"{v:N1} kg":Ui.T("未提供");
    public string Key()=>JsonSerializer.Serialize(this,Files.Json);
}
public sealed record ShipBase(string Key,string Type,string Name,Geo Position,double Heading,string Contact,string Tacan,string Icls);
internal static class BriefData
{
    static readonly Lazy<UnitCatalog> Reference=new(()=>{
        using var source=typeof(BriefData).Assembly.GetManifestResourceStream("Director.Aircraft.gz");
        if(source==null)return new UnitCatalog();
        using var gzip=new GZipStream(source,CompressionMode.Decompress);
        using var reader=new StreamReader(gzip);
        return UnitCatalog.Parse(reader.ReadToEnd(),"brief");
    });
    public static UnitType? Type(string model)=>Reference.Value.ByType.GetValueOrDefault(model);
    internal static IEnumerable<UnitType> Aircraft=>Reference.Value.Units.Values;
    public static StoreInfo Info(string id,UnitType? type=null)=>type?.Metadata.GetValueOrDefault(id) ??
        Reference.Value.StoreData.GetValueOrDefault(id) ?? new("","",null,0,id);
    public static string StoreName(UnitType? model,int station,string id)
    {
        var label=model?.Slots.GetValueOrDefault(station)?.FirstOrDefault(s=>s.Clsid==id)?.DisplayLabel;
        return !string.IsNullOrWhiteSpace(label) && label!=id ? label : Info(id,model).Name is {Length:>0} name?name:id;
    }
    public static double Mhz(double n)=>n>=100000?n/1e6:n;
    static double? Maybe(Table t,string k)=>double.TryParse(t.Str(k),NumberStyles.Float,CultureInfo.InvariantCulture,out double n)&&double.IsFinite(n)?n:null;
    public static AircraftCard Card(Unit u)
    {
        if(u.Card!=null)return u.Card;
        var model=Type(u.Type);
        var fallback=new AircraftCard {Empty=model?.EmptyMass,Channels=model?.Defaults.ToList()??[]};
        // Older projects kept only a flat list. Do not guess which stations they came from.
        if(u.Stores is {Length:>0})for(int i=0;i<u.Stores.Length;i++)fallback.Stations[-(i+1)]=u.Stores[i];
        return fallback;
    }
    public static AircraftCard ReadCard(Table unit)
    {
        var db=Type(unit.Str("type"));
        var p=unit.Sub("payload");
        var card=new AircraftCard{Fuel=Maybe(p,"fuel"),Gun=Maybe(p,"gun"),Chaff=Maybe(p,"chaff"),Flare=Maybe(p,"flare"),
            Empty=db?.EmptyMass, Preset=p.Str("name")};
        foreach(var (slot,w) in p.Sub("pylons").Indexed)
        {
            var id=w.Str("CLSID");
            if(id!="" && id!="<CLEAN>")card.Stations[slot]=id;
        }
        var radios=unit.Sub("Radio");
        if(radios.Count==0)radios=unit.Sub("radio");
        foreach(var (number,radio) in radios.Indexed)
        {
            var channels=radio.Sub("channels");
            foreach(var key in channels.Keys.Where(k=>int.TryParse(k,out _)).OrderBy(int.Parse))
            {
                if(Maybe(channels,key) is not double value)continue;
                var channel=int.Parse(key);
                var item=db?.Defaults.FirstOrDefault(x=>x.Radio==number && x.Channel==channel);
                var modulation=radio.Sub("modulations").Str(key);
                card.Channels.Add(new(number,channel,Mhz(value),modulation switch{"0"=>"AM","1"=>"FM",_=>modulation},
                    radio.Sub("channelsNames").Str(key),radio.Str("name",item?.Device??radio.Str("id"))));
            }
        }
        if(card.Channels.Count==0 && db!=null)card.Channels.AddRange(db.Defaults);
        return card;
    }
    static IEnumerable<Table> Tasks(Table node)
    {
        if(node.GetValueOrDefault("enabled") is false)yield break;
        if(node.ContainsKey("id"))yield return node;
        foreach(var v in node.Values.OfType<Table>())foreach(var t in Tasks(v))yield return t;
    }
    public static string BaseKey(Table point)
    {
        if(point.Num("linkUnit")>0)return "ship:"+point.Str("linkUnit");
        if(point.Num("helipadId")>0)return "ship:"+point.Str("helipadId");
        return point.Num("airdromeId")>0?"air:"+point.Str("airdromeId"):"";
    }
    internal static void ReadDecks(Table data,Flight group)
    {
        var units=data.Sub("units").Entries.ToList();
        var actions=Tasks(data.Sub("route")).Concat(Tasks(data.Sub("tasks"))).ToArray();
        for(int i=0;i<units.Count;i++)
        {
            var u=units[i];var model=u.Str("type");
            var id=u.Num("unitId");
            var orders=actions.Where(a=>a.Sub("params").Num("unitId")==id || i==0&&!a.Sub("params").ContainsKey("unitId")).ToArray();
            var icls=orders.FirstOrDefault(a=>a.Str("id")=="ActivateICLS")?.Sub("params");
            if(id<=0 || group.Units[i].Location is not Geo pos ||
                (icls==null && !model.StartsWith("CVN_",StringComparison.OrdinalIgnoreCase) &&
                model is not ("Stennis" or "LHA_Tarawa" or "VINSON" or "CV_1143_5" or "KUZNECOW" or "Forrestal" or "hms_invincible" or "Essex")))continue;
            var beacon=orders.FirstOrDefault(a=>a.Str("id")=="ActivateBeacon" && a.Sub("params").Num("channel")>0)?.Sub("params");
            var radio=orders.FirstOrDefault(a=>a.Str("id")=="SetFrequency")?.Sub("params")??(u.Num("frequency")>0?u:data);
            string contact=radio.Num("frequency")>0?$"{Mhz(radio.Num("frequency")):0.######} MHz "+(radio.Num("modulation")==1?"FM":"AM"):"";
            string tacan=beacon==null?"":$"{beacon.Str("channel")}{beacon.Str("modeChannel")}  {beacon.Str("callsign")}".Trim();
            group.Decks.Add(new("ship:"+u.Str("unitId"),model,group.Units[i].Name,pos,
                (360+u.Num("heading")/Nav.Rad)%360,contact,tacan,icls?.Num("channel")>0?"CH "+icls.Str("channel"):""));
        }
    }
    public static void ReadGroup(Table data,Flight group,Table? lead)
    {
        group.Task=data.Str("task");
        group.NumericCallsign=lead?.GetValueOrDefault("callsign") is double;
        if(lead!=null)group.Callsign=lead.Sub("callsign").Str("name",lead.GetValueOrDefault("callsign") is double?lead.Str("callsign"):"");
        static string Frequency(double f,string mod)=>$"{Mhz(f):0.######} MHz"+(mod=="1"?" FM":mod=="0"?" AM":"");
        if(Maybe(data,"frequency") is double freq && freq>0)group.Contact=Frequency(freq,data.Str("modulation"));
        var startup=data.Sub("route").Sub("points").Entries.FirstOrDefault();
        var initial=Tasks(startup?.Sub("task")??new Table()).ToHashSet();
        foreach(var t in Tasks(data.Sub("route")).Concat(Tasks(data.Sub("tasks"))))
        {
            var p=t.Sub("params");
            switch(t.Str("id"))
            {
                case "AWACS":case "Tanker":group.Task=t.Str("id");break;
                case "ActivateBeacon" when p.Num("channel")>0 && group.Tacan=="":
                    group.Tacan=$"{p.Num("channel"):0}{p.Str("modeChannel")}  {p.Str("callsign")}".Trim();break;
                case "SetFrequency" when p.Num("frequency")>0 && (initial.Contains(t)||group.Contact==""):
                    group.Contact=Frequency(p.Num("frequency"),p.Str("modulation"));break;
            }
        }
    }
    internal static SupportOrder? ReadSupportOrder(Table p)
    {
        var tasks=Tasks(p.Sub("task")).ToArray();
        var orbit=tasks.FirstOrDefault(t=>t.Str("id")=="Orbit")?.Sub("params");
        var jump=tasks.FirstOrDefault(t=>t.Str("id")=="SwitchWaypoint")?.Sub("params");
        if(orbit==null && jump==null)return null;
        return new((int)(jump?.Num("goToWaypointIndex")??0),orbit?.Str("pattern")??"",
            orbit?.Num("altitude"),orbit?.Num("legLength"),orbit?.Num("width"));
    }
    public static string PointInfo(Table p)
    {
        var action=p.Str("action",p.Str("type"));
        var type=action switch {"Turning Point"=>"转弯点","Fly Over Point"=>"飞越点","From Parking Area"=>"冷机起飞",
            "From Parking Area Hot"=>"热机起飞","From Runway"=>"跑道起飞","Landing"=>"着陆","LandingReFuAr"=>"着陆补给",_=>action};
        var actions=Tasks(p.Sub("task")).Select(x=>x.Str("id") switch
        {
            "Orbit"=>"盘旋","AWACS"=>"预警","Tanker"=>"加油","Bombing"=>"轰炸","AttackGroup"=>"攻击编组","Land"=>"着陆",
            "EngageTargets"=>"搜索目标","Refueling"=>"受油",_=>""
        }).Where(s=>s!="").Distinct().Take(2);
        return string.Join(" · ",new[]{type}.Concat(actions).Where(s=>s!=""));
    }
}
