using static Director.Ink;
namespace Director;

public sealed record FlightWeather(double? Qnh,double? Temperature,double? WindTo,double? WindSpeed,
    double? Visibility,double? CloudBase,string Clouds,string Precipitation,bool Fog,bool Dust,bool Dynamic)
{
    internal static FlightWeather? Read(Table weather)
    {
        if(weather.Count==0)return null;
        double? N(Table table,string key)=>table.GetValueOrDefault(key) is double value?value:null;
        var wind=weather.Sub("wind").Sub("atGround");
        var clouds=weather.Sub("clouds");
        var fog=weather.Flag("enable_fog");
        var dust=weather.Flag("enable_dust");
        var visibility=N(weather.Sub("visibility"),"distance");
        var preset=clouds.Str("preset");
        string rain=clouds.Str("iprecptns") switch{"1"=>"雨","2"=>"雷雨","3"=>"雪","4"=>"暴雪",_=>""};
        if(preset.StartsWith("Rainy",StringComparison.OrdinalIgnoreCase))rain="降水";
        string sky=preset!=""?preset:N(clouds,"density") is double n?n==0?"晴":$"云量 {n:0}/10":"—";
        return new(N(weather,"qnh"),N(weather.Sub("season"),"temperature"),N(wind,"dir"),N(wind,"speed"),
            visibility,N(clouds,"base"),sky,rain,fog,dust,weather.Num("atmosphere_type")!=0)
            {FogVisibility=N(weather.Sub("fog"),"visibility"),FogThickness=N(weather.Sub("fog"),"thickness"),DustVisibility=N(weather,"dust_density")};
    }
    public double? FogVisibility {get;init;}
    public double? FogThickness {get;init;}
    public double? DustVisibility {get;init;}
    internal static async Task<double?> RunwayAltitude(Atlas atlas,Airfield field,CancellationToken ct)
    {
        var center=field.Runways.MaxBy(r=>r.Length)!.Center;
        if(atlas.Ground!=null)
        {
            try
            {
                var sample=await atlas.Ground.Read(new View(center,400),33,ct);
                ct.ThrowIfCancellationRequested();
                if(sample!=null && sample.Try(16*33+16,out double z,out _))return z;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){ }
        }
        var value=atlas.Slice(center,500).Sample(center.Lat,center.Lon,Nav.MercY(center.Lat),out var step);
        return step>0?value:null;
    }
    internal static string Pressure(double? hpa)=>hpa is >0?$"{hpa:0.0} hPa   {hpa/33.8638867:0.00} inHg":"—";
    internal string Wind=>Dynamic?Ui.T("动态"):WindSpeed is 0?Ui.T("静风"):WindSpeed is double speed&&WindTo is double to?
        $"{(Math.Round(to)+180)%360:000}°   {speed:0.#} m/s   {speed*3.6/1.852:0.#} kt":"—";
    internal string Sky(SheetUnits units)
    {
        string visibility=Visibility is double distance?units.Distance(distance):"—";
        var extra=new List<string>();
        if(Fog)extra.Add(FogVisibility is double fog?Ui.F($"雾中 {units.Distance(fog)}"):Ui.T("有雾"));
        if(Dust)extra.Add(DustVisibility is double dust?Ui.F($"沙尘 {units.Distance(dust)}"):Ui.T("沙尘"));
        string cloud=CloudBase is double b && Clouds!="晴"?Ui.T("   云底 ")+units.Level(b)+(units.Feet?" ft":" m"):"";
        var sky = Ui.English && Clouds.StartsWith("云量 ",StringComparison.Ordinal) ? "Cloud " + Clouds[3..] :
            Clouds == "晴" ? Ui.T("晴") : Clouds;
        return Ui.F($"{sky}  {Ui.T(Precipitation)}{cloud}     /     能见度 {visibility}    ")+string.Join("   ",extra);
    }
    internal string Describe(SheetUnits units,double? elevation)
    {
        string height=elevation.HasValue?units.Level(elevation.Value)+(units.Feet?" ft":" m"):Ui.T("未提供");
        string temp=(Temperature-.0065*elevation??Temperature) is double t?$"{t:0.#} °C":"—";
        return Ui.F($"任务天气   /   场高 {height}\n海压 QNH    {Pressure(Qnh*1.333223874)}\n场压 QFE ≈  {Pressure(FieldPressure(elevation))}")+
            Ui.F($"\n{(elevation==null?Ui.T("海平面温度"):Ui.T("场温 ≈"))}    {temp}\n地面风（来向）    {Wind}\n{Sky(units)}");
    }
    public double? FieldPressure(double? metres)
    {
        if(Dynamic||metres==null||Qnh is not >0)return null;
        // DCS mission pressure is given in mmHg. Estimate the field value using
        // the lapse rate and the runway elevation, not the altitude of the aircraft.
        var ratio=1-.0065*metres.Value/(273.15+(Temperature??15));
        return ratio>0?Qnh*1.333223874*Math.Pow(ratio,5.25588):null;
    }
}

public partial record Book
{
    void DrawWeather(DrawingContext dc,double? elevation,bool sea)
    {
        var w=Mission.Weather;
        dc.DrawRoundedRectangle(B("#173345"),null,new(60,1502,1416,237),18,18);
        void T(string s,double x,double y,double size,double width,string color=White,bool heavy=false)=>
            Text(dc,s,x,y,size,color,heavy,width);
        T(Ui.T("任务天气   /   WX"),90,1516,26,310,Aqua,true);
        if(w==null){T(Ui.T("未读取到任务天气，旧工程请重新导入原任务。"),90,1590,30,1300);return;}
        var note=w.Dynamic?Ui.T("动态气象，需在游戏中确认实时场压与风况"):sea?Ui.T("按海平面估算，未计舰速与甲板高度"):Ui.T("场压与场温按场高估算，地面风为来向");
        string height=elevation.HasValue?Mission.Print.Level(elevation.Value)+(Mission.Print.Feet?" ft":" m"):Ui.T("未提供");
        T(Ui.F($"场高 {height}    ·    {note}"),410,1518,23,1041,Muted);
        void Stat(int x,int width,string title,string value)
        {
            T(title,x,1565,23,width,Muted);T(value,x,1604,29,width,White,true);
        }

        Stat(90,378,Ui.T("海压 QNH"),FlightWeather.Pressure(w.Qnh*1.333223874));
        Stat(476,379,Ui.T("场压 QFE ≈"),FlightWeather.Pressure(w.FieldPressure(elevation)));
        var temp=w.Temperature-.0065*elevation;
        Stat(868,188,temp==null?Ui.T("海平面温度"):Ui.T("场温 ≈"),(temp??w.Temperature) is double t?$"{t:0.#} °C":"—");
        Stat(1071,390,Ui.T("地面风"),w.Wind);
        T(w.Sky(Mission.Print),90,1673,27,1350);
    }
}
