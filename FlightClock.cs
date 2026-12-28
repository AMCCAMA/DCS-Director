namespace Director;

public partial record Mission
{
    public FlightWeather? Weather {get;set;}
    [JsonIgnore] public int ZoneMinutes=>Print.UtcMinutes??(Theatre.ToLowerInvariant() switch
    {
        "caucasus" or "persiangulf"=>240,
        "syria" or "kola"=>180,
        "marianaislands" or "marianaswwii"=>600,
        "nevada"=>-480,
        "afghanistan"=>270,
        "sinai" or "sinaimap"=>120,
        "falklands"=>-180,
        "germany" or "germanycw" or "germanycwar"=>60,
        _=>0
    });
    public static string ZoneName(int minutes)=>$"UTC{(minutes<0?"-":"+")}{Math.Abs(minutes)/60:00}:{Math.Abs(minutes)%60:00}";
    [JsonIgnore] public string ClockMode=>Print.Zulu?Ui.T("祖鲁 Z"):Ui.T("当地 L");
    double Epoch=>Clock-(Print.Zulu?ZoneMinutes*60:0);
    public string ClockAt(double seconds,bool suffix=false)
    {
        double value=Math.Round(Epoch+seconds);
        int day=(int)Math.Floor(value/86400);
        string offset=day==0?"":day.ToString("+0;-0",CultureInfo.InvariantCulture);
        return Nav.Time(value-86400d*day)+(suffix?(Print.Zulu?"Z":"L"):"")+offset;
    }
    // The mission stores elapsed seconds. A bare clock time refers to its next
    // occurrence after the preceding waypoint. Explicit day suffixes are absolute.
    public double FromClock(string input,double minimum)
    {
        var match=System.Text.RegularExpressions.Regex.Match(input.Trim(),
            @"^([0-9]{1,2}):([0-9]{2})(?::([0-9]{2})(?:\.([0-9]{1,6}))?)?\s*([ZzLl]?)\s*([+-][0-9]{1,4})?$");
        int Part(int n)=>match.Groups[n].Success?int.Parse(match.Groups[n].Value,CultureInfo.InvariantCulture):0;
        if(!match.Success||Part(1)>23||Part(2)>59||Part(3)>59)
            throw new IOException(Ui.T("请按时:分:秒输入，例如 16:25:30。跨日可加 +1。"));
        double time=Part(1)*3600+Part(2)*60+Part(3);
        if(match.Groups[4].Success)time+=double.Parse("0."+match.Groups[4].Value,CultureInfo.InvariantCulture);
        string letter=match.Groups[5].Value.ToUpperInvariant();
        bool zulu=letter==""?Print.Zulu:letter=="Z";
        double elapsed=time-Clock+(zulu?ZoneMinutes*60:0);
        if(match.Groups[6].Success)elapsed+=Part(6)*86400d;
        else elapsed+=Math.Ceiling((minimum-elapsed)/86400)*86400;
        if(elapsed<minimum||elapsed<0||elapsed>1e8)throw new IOException(Ui.T("时间早于任务起点或上一航点，请检查日期偏移。"));
        return elapsed;
    }
}
