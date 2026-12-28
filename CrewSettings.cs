using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

public sealed record RadioName(int Index,string Name)
{
    public override string ToString()=>Name;
}
public sealed record CrewSettings
{
    public string Skill="High", Frequency="251.000", Modulation="AM", Channel="1", Band="X", Ident="TKR";
    public bool Beacon,Link=true,Clockwise=true;
    public int Call,Flight,Member=1;
    public string Pattern="circle",Leg="30",Radius="10",Bearing="0";
    public static bool Orbits(string mode)=>mode is "orbit" or "support" or "awacs" or "tanker";
    public string OrbitCode()
    {
        if(Pattern=="circle")return "circle";
        int Read(string input,double min,double max,int scale,string label)
        {
            if(!double.TryParse(input,NumberStyles.Float,CultureInfo.InvariantCulture,out var n) || !double.IsFinite(n) || n<min || n>max)
                throw new IOException(Ui.F($"{label}范围 {min}–{max}"));
            return (int)Math.Round(n*scale);
        }
        int len=Pattern=="radius"?0:Read(Leg,.1,148,1000,Ui.T("航段长度 km"));
        int width=Pattern=="race"?0:Read(Radius,.1,46.25,2000,Ui.T("转弯半径 km"));
        int hd=Pattern=="radius"?0:Read(Bearing,0,360,1,Ui.T("航向 °"));
        return $"{Pattern}x{len}x{width}x{hd}x{(Clockwise?1:0)}";
    }
    public string Operations(UnitType type,int country,int count,string role)
    {
        var names=type.Flying?type.Names(country):[];
        int index=names.Length==0?0:Call==0?names[0].Index:Call;
        if(names.Length>0 && (names.All(x=>x.Index!=index) || Flight is <0 or >9 || Member<1 || Member+count>10))
            throw new IOException(Ui.T("请检查呼号和机号，编组成员的机号必须在 1–9 之间"));
        return $".ops{index}x{Flight}x{Member}x{(type.Eplrs && Link?1:0)}x{(Orbits(role)?OrbitCode():"circle")}";
    }
    public static CrewSettings Default(UnitType? type) => type?.Service switch
    {
        "awacs" => new() { Ident="AWC", Frequency="255.000", Channel="22" },
        "carrier" => new() { Ident="CVN", Frequency="127.500", Channel="71" },
        _ => new()
    };
    internal string Encode(UnitType type)
    {
        if (Skill is not ("Average" or "Good" or "High" or "Excellent" or "Random")) throw new IOException(Ui.T("AI 等级无效"));
        if (type.Service=="") return $"cfg.{Skill}.0.0.0.X.OFF";
        if (!decimal.TryParse(Frequency.Trim(),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var mhz)
            || mhz is <30 or >399.975m || mhz*1000000%1!=0)
            throw new IOException(Ui.T("请填写有效的联系频率，范围 30–399.975 MHz"));
        int ch=0;
        string code=Beacon?Ident.Trim().ToUpperInvariant():"OFF";
        if (Beacon && (!int.TryParse(Channel,out ch) || ch is <1 or >126 || Band is not ("X" or "Y")
            || code.Length is <1 or >3 || !code.All(char.IsAsciiLetterOrDigit)))
            throw new IOException(Ui.T("TACAN 频道为 1–126，识别码须为 1–3 位英文字母或数字"));
        return $"cfg.{Skill}.{(int)(mhz*1000000)}.{(Modulation=="FM"?1:0)}.{ch}.{Band}.{code}";
    }
}
public partial class Main
{
    CrewSettings crew=new();
    CrewSettings orderOrbit=new();
    IEnumerable<string> PlacementRoles(UnitType t)=>AvailableRoles(t,t.Kind,true);
    IEnumerable<string> AvailableRoles(UnitType? type,string category,bool placing=false)
    {
        var air=category is "air" or "helo";
        foreach(var r in Roles.Take(air?4:3))yield return r;
        if(server.Current?.Operations!=true)
        {
            if(placing && type?.Service is "awacs" or "tanker")yield return "support";
            yield break;
        }
        if(type==null) yield break;
        if(air)
        {
            if(type.Service is "awacs" or "tanker")yield return type.Service;
            foreach(var (id,key) in new[]{(11,"cap"),(31,"cas"),(29,"sead"),(30,"antiship")})
                if(type.Tasks.Contains(id))yield return key;
        }
        if(category=="ship" && type.Attributes.Contains("Armed") || category=="ground" && ReferenceRanges.Sam(type.Model,type))
        {
            yield return "intercept";
            yield return "airhold";
        }
    }
    void OrbitFields(string role,CrewSettings cfg)
    {
        if(server.Current?.Operations!=true || !CrewSettings.Orbits(role))return;
        Options(Ui.T("盘旋方式"),["circle","radius","race","anchor"],cfg.Pattern,x=>{cfg.Pattern=x;LiveEditor();});
        if(cfg.Pattern is "race" or "anchor")
            Row(Entry(Ui.T("单程距离 km"),cfg.Leg,v=>cfg.Leg=v),Entry(Ui.T("航向 °"),cfg.Bearing,v=>cfg.Bearing=v));
        if(cfg.Pattern is "anchor" or "radius")
            Row(Entry(Ui.T("转弯半径 km"),cfg.Radius,v=>cfg.Radius=v),Caption(Ui.T("方向"),
                Choice([Ui.T("顺时针"),Ui.T("逆时针")],cfg.Clockwise?Ui.T("顺时针"):Ui.T("逆时针"),v=>cfg.Clockwise=v==Ui.T("顺时针"))));
        if(cfg.Pattern=="radius")Add(Hint(Ui.T("使用零直段的锚定盘旋，实际转弯半径受速度和机动能力限制。")));
    }
    void CrewFields(UnitType type,CrewSettings cfg,int country)
    {
        if(server.Current?.Orders3!=true) return;
        string[] keys=["Average","Good","High","Excellent","Random"];
        string[] labels=[Ui.T("新手 · Average"),Ui.T("熟练 · Good"),Ui.T("老兵 · High"),Ui.T("王牌 · Excellent"),Ui.T("随机 · Random")];
        Row(Caption(Ui.T("AI 水平 · 整组"),Choice(labels,labels[Array.IndexOf(keys,cfg.Skill)],v=>cfg.Skill=keys[Array.IndexOf(labels,v)])));
        if (server.Current.Operations)
        {
            if(type.Eplrs)Toggle(Ui.T("EPLRS 定位增强"),cfg.Link,b=>cfg.Link=b);
            if(type.Flying)
            {
                var names=type.Names(country);
                if(names.Length==0)Add(Hint(Ui.T("该国使用数字呼号，按 DCS 规则自动分配。")));
                else
                {
                    var current=names.FirstOrDefault(n=>n.Index==cfg.Call)??names[0];
                    var digits=Enumerable.Range(1,9).Select(i=>i.ToString()).ToList();
                    var flight=Choice(digits.Prepend(Ui.T("自动")),cfg.Flight==0?Ui.T("自动"):cfg.Flight.ToString(),v=>cfg.Flight=v==Ui.T("自动")?0:int.Parse(v));
                    var member=Choice(digits,cfg.Member.ToString(),v=>cfg.Member=int.Parse(v));
                    Add(Columns((1.65,Caption(Ui.T("无线电呼号"),Choice(names,current,c=>cfg.Call=c.Index))),(1,Caption(Ui.T("编队号"),flight)),(.85,Caption(Ui.T("机号"),member))));
                }
            }
        }
        if (type.Service=="") return;
        Add(Rule(7));
        Add(Heading(type.Service switch { "tanker"=>Ui.T("加油机通信"),"awacs"=>Ui.T("预警机通信"),_=>Ui.T("舰载通信") }));
        Row(Entry(Ui.T("联系频率 MHz"),cfg.Frequency,v=>cfg.Frequency=v),Caption(Ui.T("调制"),Choice(["AM","FM"],cfg.Modulation,v=>cfg.Modulation=v)));
        Toggle(Ui.T("启用 TACAN 信标"),cfg.Beacon,b=>{cfg.Beacon=b;LiveEditor();});
        if (cfg.Beacon)
        {
            Row(Entry(Ui.T("频道 1–126"),cfg.Channel,v=>cfg.Channel=v),Caption(Ui.T("波段"),Choice(["X","Y"],cfg.Band,v=>cfg.Band=v)),Entry(Ui.T("识别码"),cfg.Ident,v=>cfg.Ident=v));
            Add(Hint(Ui.T("每组由领队发射。请避开现有频道，实际可用性取决于 DCS 机型与电台。")));
        }
    }
}
