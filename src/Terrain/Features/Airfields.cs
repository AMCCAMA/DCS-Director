using static System.Math;
namespace Director;

internal sealed record Strip(Geo A, Geo B, double Length, double Width, string Number)
{
    internal string EndA { get; init; } = "";
    internal string EndB { get; init; } = "";
    internal string Links { get; init; } = "";
    // Fractions in thousandths measured along the DCS axis. The simulator's
    // nominal length remains available separately from the visible pavement.
    internal int From { get; init; }
    internal int To { get; init; } = 1000;
    internal Geo At(double t) => new(A.Lat+(B.Lat-A.Lat)*t,A.Lon+(B.Lon-A.Lon)*t);
    internal Geo Start => From==0 ? A : At(From*.001);
    internal Geo End => To==1000 ? B : At(To*.001);
    internal double PavedLength => Length*(To-From)*.001;
    public Geo Center => new((A.Lat + B.Lat) / 2, (A.Lon + B.Lon) / 2);
}
internal sealed record Airfield(string Name, string Original, Strip[] Runways)
{
    internal int Id { get; init; }
    internal string Radio = "", Navigation = "";
    public string DisplayName => Ui.English && Original.Length > 0 ? Original : Name;
    public override string ToString() => Ui.English || Name == Original ? DisplayName : Name + "  ·  " + Original;
    internal Geo Center { get; } = new(Runways.Average(a => a.Center.Lat), Runways.Average(a => a.Center.Lon));
    internal View Fit()
    {
        var v = new View(Center, 1);
        double r = Runways.SelectMany(t => new[] { t.A, t.B }).Max(g => Sqrt(Pow(v.X(g), 2) + Pow(v.Y(g), 2)));
        return new(Center, Max(1800, 4.25 * r));
    }
    internal static Airfield[] Load(string region, Dictionary<string, string> translations, string? folder = null)
    {
        string path = Path.Combine(DirectorInfo.Assets, "Airfields.tsv");
        string ends = Path.Combine(DirectorInfo.Assets, "RunwayEnds.tsv");
        if (!File.Exists(path) || !File.Exists(ends)) return [];
        // Match on DCS grid coordinates: neither runway order nor the single
        // number returned by getRunways uniquely identifies parallel strips.
        var index = File.ReadLines(ends).Select(l => l.Split('\t'))
            .Where(r => r[0] == region).ToDictionary(r => (r[1], r[2], r[3]));
        string[] Metadata(string[] r) => index[(r[1], r[3], r[4])];
        var fields = File.ReadLines(path).Select(l => l.Split('\t')).Where(r => r.Length == 12 && r[0] == region).GroupBy(r => r[1])
            .Select(g => new Airfield(translations.GetValueOrDefault(g.Key, g.Key), g.Key,
                g.Select(r => new Strip(new(double.Parse(r[8]), double.Parse(r[9])), new(double.Parse(r[10]), double.Parse(r[11])),
                    double.Parse(r[5]), double.Parse(r[6]), r[2]) { EndA = Metadata(r)[5], EndB = Metadata(r)[6], Links = Metadata(r)[7],
                    From = Metadata(r).Length>9 ? int.Parse(Metadata(r)[8]) : 0,
                    To = Metadata(r).Length>9 ? int.Parse(Metadata(r)[9]) : 1000 }).ToArray())
                { Id = int.Parse(Metadata(g.First())[4]) }).OrderBy(a => a.Original).ToArray();
        if (folder != null && fields.Length > 0) AirportRadio.Read(folder, fields);
        return fields;
    }
    // Paint a chart symbol in physical runway coordinates onto the same
    // terrain texture used by the 3D viewport, flat map and printed kneeboard.
    internal static int Paint(IEnumerable<Airfield> fields, View v, int[] pixels, int n, GroundField? local, CancellationToken ct,bool moon=false)
    {
        double unit = v.Width / (n - 1);
        int count = 0;
        foreach (var strip in fields.SelectMany(a => a.Runways))
        {
            if(ct.IsCancellationRequested)return 0;
            var a = strip.Start; var b = strip.End;
            double x = v.X(a), y = v.Y(a), dx = v.X(b) - x, dy = v.Y(b) - y;
            double size = Sqrt(dx * dx + dy * dy);
            if (size < unit * 3) continue;
            double width = strip.Width * size / strip.PavedLength;
            int L(double q) => (int)Floor((q - width) / unit + n / 2);
            int R(double q) => (int)Ceiling((q + width) / unit + n / 2);
            int x0 = Max(0, L(Min(x, x + dx))), x1 = Min(n - 1, R(Max(x, x + dx)));
            int y0 = Max(0, L(Min(-y, -y - dy))), y1 = Min(n - 1, R(Max(-y, -y - dy)));
            if (x1 < x0 || y1 < y0) continue;
            count++;
            double ux = dx / size, uy = dy / size;
            double contrast = Min(1, width / (unit * 5));
            double BlendLine(double dist, double half) => Clamp(.5 + (half - Abs(dist)) / unit, 0, 1);
            for (int j = y0; j <= y1; j++)
            {
                double py = (n / 2 - j) * unit - y;
                for (int i = x0; i <= x1; i++)
                {
                    double px = (i - n / 2) * unit - x;
                    double along = px * ux + py * uy;
                    double fromEnd = Min(along, size - along);
                    double off = Abs(px * uy - py * ux);
                    double inside = BlendLine(off, Max(width * .5, unit * .56)) * Clamp(.5 + fromEnd / unit, 0, 1);
                    if (inside <= 0) continue;
                    int k = j * n + i;
                    if (local is { Regional: false } && unit < width * .26 && (local.Types[k] & GroundField.Pavement) == 0) continue;
                    double stripe = 0;
                    if (width > 2 * unit)
                    {
                        stripe = BlendLine(off - width * .46, Max(.65, .50 * unit));
                        if (fromEnd > 52 && ((along + 15) % 60) < 30) stripe = Max(stripe, BlendLine(off, Max(.7, .6 * unit)));
                        if (fromEnd > 7 && fromEnd < Min(size * .08, 36) && off > width * .055 && off < width * .414)
                            stripe = Max(stripe, width < 14 * unit ? .68 : BlendLine(off % (width * .088) - width * .044, width * .026));
                    }
                    int color=moon?Mix(0x1A2433,0x9BB3CF,contrast*stripe*.8):Mix(0x414b56,0xf0f3e9,contrast*stripe*.89);
                    pixels[k] = Mix(pixels[k], color, inside);
                }
            }
        }
        return count;
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static int Mix(int a, int b, double t) => Blend(a, b, (int)(Clamp(t, 0, 1) * 256));
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
    internal static int Blend(int a, int b, int k)
    {
        int m = 256 - k;
        return ((((a & 0xff00ff) * m + (b & 0xff00ff) * k) >> 8) & 0xff00ff) | ((((a & 0xff00) * m + (b & 0xff00) * k) >> 8) & 0xff00);
    }
}
