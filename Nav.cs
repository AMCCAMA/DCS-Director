using static System.Math;
namespace Director;

public static class Nav
{
    public const double Rad = PI / 180, M = 111320;
    public static double XScale(double lat) => M * Cos(Rad * lat);
    public static double MercY(double lat) => .5 - Asinh(Tan(lat * Rad)) / (2 * PI);
    public static double FromY(double y) => Atan(Sinh((.5 - y) * 2 * PI)) / Rad;
    public static string Time(double t) { var sec = (long)Round(t); return $"{sec / 3600:00}:{sec / 60 % 60:00}:{sec % 60:00}"; }
    public static (int cm, double e, double n) Projection(string theatre) => theatre.ToLowerInvariant().Replace("_", "").Replace(" ", "").Replace("-", "") switch
    {
        "caucasus" => (33, -99517, -4998115),
        "syria" => (39, 282801, -3879866),
        "marianaislands" or "marianaswwii" => (147, 238418, -1491840),
        "persiangulf" => (57, 75756, -2894933),
        "nevada" => (-117, -193996.81, -4410028.064),
        "normandy" => (-3, -195526, -5484813),
        "thechannel" => (3, 99376, -5636889),
        "sinaimap" or "sinai" => (33, 169222, -3325313),
        "falklands" => (-57, 147640, 5815417),
        "kola" => (21, -62702, -7543625),
        "afghanistan" => (63, -300150, -3759657),
        "germanycwar" or "germanycw" or "germany" => (21, 35427.62, -6061633.128),
        _ => throw new InvalidDataException(Ui.F($"缺少 {theatre} 投影，未导入以免地图错位"))
    };
    const double A = 6378137, F = 1 / 298.257223563, E2 = F * (2 - F), N = F / (2 - F), N2 = N * N, N3 = N * N2, N4 = N2 * N2;
    const double R = .9996 * A / (1 + N) * (1 + N2 / 4 + N4 / 64);
    static readonly double E = Sqrt(E2);
    static readonly double[] Alpha = [N / 2 - 2 * N2 / 3 + 5 * N3 / 16 + 41 * N4 / 180, 13 * N2 / 48 - 3 * N3 / 5 + 557 * N4 / 1440, 61 * N3 / 240 - 103 * N4 / 140, 49561 * N4 / 161280];
    static readonly double[] Beta = [N / 2 - 2 * N2 / 3 + 37 * N3 / 96 - N4 / 360, N2 / 48 + N3 / 15 - 437 * N4 / 1440, 17 * N3 / 480 - 37 * N4 / 840, 4397 * N4 / 161280];
    public static Geo Unproject(double east, double north, (int cm, double e, double n) m)
    {
        double u = (north - m.n) / R, v = (east - m.e) / R, x = u, y = v;
        for (int i = 0; i < Beta.Length; i++) { int k = 2 * (i + 1); x -= Beta[i] * Sin(k * u) * Cosh(k * v); y -= Beta[i] * Cos(k * u) * Sinh(k * v); }
        double lam = Atan2(Sinh(y), Cos(x)), psi = Asinh(Sin(x) / Sqrt(Sinh(y) * Sinh(y) + Cos(x) * Cos(x))), lat = Atan(Sinh(psi));
        for (int i = 0; i < 7; i++) lat = Atan(Sinh(psi + E * Atanh(E * Sin(lat))));
        return new(lat / Rad, m.cm + lam / Rad);
    }
    public static int Zone(Geo p)
    {
        if (p.Lat >= 56 && p.Lat < 64 && p.Lon >= 3 && p.Lon < 12) return 32;
        if (p.Lat >= 72 && p.Lat < 84 && p.Lon >= 0 && p.Lon < 42) return p.Lon < 9 ? 31 : p.Lon < 21 ? 33 : p.Lon < 33 ? 35 : 37;
        return Clamp((int)Floor((p.Lon + 180) / 6) + 1, 1, 60);
    }
    public static (double x, double y) Utm(Geo p, int zone)
    {
        var (east,north)=Forward(p,zone*6-183);
        return (500000+east,(p.Lat<0?10000000:0)+north);
    }
    internal static (double x,double y) MissionXY(Geo p,string theatre)
    {
        var m=Projection(theatre);
        var (east,north)=Forward(p,m.cm);
        return (north+m.n,east+m.e);
    }
    static (double east,double north) Forward(Geo p,int meridian)
    {
        double lat = p.Lat * Rad, dl = (p.Lon - meridian) * Rad, t = Sinh(Asinh(Tan(lat)) - E * Atanh(E * Sin(lat)));
        double u = Atan2(t, Cos(dl)), v = Asinh(Sin(dl) / Sqrt(t * t + Cos(dl) * Cos(dl))), x = u, y = v;
        for (int i = 0; i < Alpha.Length; i++) { var k = 2 * (i + 1); x += Alpha[i] * Sin(k * u) * Cosh(k * v); y += Alpha[i] * Cos(k * u) * Sinh(k * v); }
        return (R*y,R*x);
    }
    // Round the whole angle first so 59.995 seconds carries into minutes/degrees.
    public static string Dms(Geo p,bool hundredths)
    {
        string Axis(double angle,char positive,char negative)
        {
            int scale=hundredths?100:1;
            int ticks=(int)Round(Abs(angle)*3600*scale,MidpointRounding.AwayFromZero);
            int degrees=ticks/(3600*scale),minutes=ticks/(60*scale)%60,seconds=ticks/scale%60;
            char hemisphere=angle<0?negative:positive;
            return hundredths ? $"{hemisphere}{degrees:00}-{minutes:00}-{seconds:00}.{ticks%100:00}"
                : $"{degrees:00}°{minutes:00}'{seconds:00}\"{hemisphere}";
        }
        return $"{Axis(p.Lat,'N','S')}  {Axis(p.Lon,'E','W')}";
    }
    public static string Coordinates(Geo p)=>$"{p}\n{Dms(p,true)}\n{Dms(p,false)}\nMGRS   {Grid(p)}";
    public static string Grid(Geo p)
    {
        if (p.Lat is < -80 or > 84) return "—";
        var z = Zone(p); var (e, n) = Utm(p, z);
        int a = (int)Floor(e + 1e-6), b = (int)Floor(n + 1e-6);
        const string letters = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        char band = "CDEFGHJKLMNPQRSTUVWXX"[(int)Min(20, Floor((p.Lat + 80) / 8))];
        return $"{z}{band} {letters[(z - 1) % 3 * 8 + Clamp(a / 100000 - 1, 0, 7)]}{letters[(b / 100000 + (z % 2 == 0 ? 5 : 0)) % 20]} {a % 100000 / 10:0000} {b % 100000 / 10:0000}";
    }
    // Vincenty inverse on the WGS84 ellipsoid.
    public static (double, double) Inverse(Geo a, Geo b)
    {
        var u = Atan((1 - F) * Tan(a.Lat * Rad)); var v = Atan((1 - F) * Tan(b.Lat * Rad));
        double su = Sin(u), cu = Cos(u), sv = Sin(v), cv = Cos(v), l = (b.Lon - a.Lon) * Rad, lon = l, c2 = 0, ss = 0, cs = 0, c2m = 0, sigma = 0, h = 0;
        for (int i = 0; i < 30; i++)
        {
            var x = cv * Sin(lon); var y = cu * sv - su * cv * Cos(lon);
            ss = Sqrt(x * x + y * y); if (ss < 1e-15) return (0, 0);
            h = Atan2(x, y); cs = su * sv + cu * cv * Cos(lon); sigma = Atan2(ss, cs);
            double sa = cu * cv * Sin(lon) / ss; c2 = 1 - sa * sa; c2m = c2 < 1e-12 ? 0 : cs - 2 * su * sv / c2;
            double c = F * c2 / 16 * (4 + F * (4 - 3 * c2)), prev = lon;
            lon = l + (1 - c) * F * sa * (sigma + c * ss * (c2m + c * cs * (2 * c2m * c2m - 1)));
            if (Abs(lon - prev) < 1e-12) break;
        }
        double q = c2 * E2 / (1 - E2), aa = 1 + q / 16384 * (4096 + q * (-768 + q * (320 - 175 * q))), bb = q / 1024 * (256 + q * (-128 + q * (74 - 47 * q)));
        double d = bb * ss * (c2m + bb / 4 * (cs * (-1 + 2 * c2m * c2m) - bb / 6 * c2m * (-3 + 4 * ss * ss) * (-3 + 4 * c2m * c2m)));
        return (A * (1 - F) * aa * (sigma - d), (h / Rad + 360) % 360);
    }
}
