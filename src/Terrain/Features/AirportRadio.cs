using System.Text.RegularExpressions;
namespace Director;

// Read only the literal fields in DCS's radio tables. Never execute terrain Lua.
internal static class AirportRadio
{
    static string Value(string block, string pattern) => Regex.Match(block, pattern).Groups[1].Value;
    static string Frequency(string hz)
    {
        if (!double.TryParse(hz, CultureInfo.InvariantCulture, out var n) || n <= 0) return "";
        return n < 1000000 ? $"{n / 1000:0.##} kHz" : $"{n / 1000000:0.000##} MHz";
    }
    internal static void Read(string root, Airfield[] fields)
    {
        var byId = fields.ToDictionary(a => a.Id);
        foreach (var kind in new[] { "Radio", "Beacons" })
        {
            string source;
            try { source = File.ReadAllText(Path.Combine(root, kind + ".lua")); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var block in Regex.Split(source, @"(?m)^[ \t]*\{[ \t]*\r?$"))
            {
                var id = Regex.Match(block, """(?:beaconId|radioId)\s*=\s*['"](airfield(\d+)_\d+)['"]""");
                if (!int.TryParse(id.Groups[2].Value, out var n) || !byId.TryGetValue(n, out var field)) continue;
                if (kind == "Radio")
                {
                    var calls = Regex.Matches(block, "_\\(\"([^\"]+)\"\\)").Select(m => m.Groups[1].Value).Distinct();
                    var bands = Regex.Matches(block, @"\[(\w+)\]\s*=\s*\{\s*MODULATIONTYPE_(\w+),\s*([\d.]+)")
                        .Select(m => $"{m.Groups[1].Value.Replace('_',' ')}   {Frequency(m.Groups[3].Value)}   {m.Groups[2].Value}");
                    var roles = Value(block, @"role\s*=\s*\{([^}]*)").Replace("\"", "").Replace("ground",Ui.T("地面")).Replace("tower",Ui.T("塔台")).Replace("approach",Ui.T("进近"));
                    if (bands.Any()) field.Radio += string.Join(" / ", calls) + "   " + roles + "\n" + string.Join("\n", bands) + "\n";
                    continue;
                }
                string type = Value(block, @"type\s*=\s*BEACON_TYPE_(\w+)");
                if (type == "") continue;
                var callsign = Value(block, """callsign\s*=\s*['"]([^'"]+)""");
                var freq = Frequency(Value(block, @"frequency\s*=\s*([\d.]+)"));
                var chan = Value(block, @"channel\s*=\s*(\d+)");
                var link = field.Runways.SelectMany(r => r.Links.Split(',')).FirstOrDefault(x => x.StartsWith(id.Groups[1].Value + "="));
                string runway = link != null ? link.Split('=')[1] + "  " : "";
                // A localizer lies beyond the departure end, a glide slope near
                // the approach end. Use geometry only for unambiguous matches.
                if (link == null && (type.Contains("LOCALIZER") || type.Contains("GLIDESLOPE")) &&
                    double.TryParse(Value(block, @"latitude\s*=\s*([-\d.]+)"), out var lat) &&
                    double.TryParse(Value(block, @"longitude\s*=\s*([-\d.]+)"), out var lon))
                {
                    var beacon = new Geo(lat, lon);
                    bool loc = type.Contains("LOCALIZER");
                    var ends = field.Runways.SelectMany(r => new[] { (r.A, loc ? r.EndB : r.EndA), (r.B, loc ? r.EndA : r.EndB) })
                        .Select(p => (d: Nav.Inverse(p.Item1, beacon).Item1, number: p.Item2)).OrderBy(p => p.d).ToArray();
                    if (ends[0].d < 1300 && ends[1].d > ends[0].d + 80) runway = "≈" + ends[0].number + "  ";
                }
                string name = type.Replace("LOCALIZER",Ui.T("航向")).Replace("GLIDESLOPE",Ui.T("下滑")).Replace("AIRPORT_HOMER",Ui.T("归航台")).Replace('_',' ');
                field.Navigation += $"{runway}{name}   {callsign}   " + (chan.Length > 0 ? $"CH {chan}   " : "") + freq + "\n";
            }
        }
    }
    internal static string Describe(Airfield field, Elevation? data,bool grid=true)
    {
        string Course(Geo a, Geo b) => $"{Math.Round(Nav.Inverse(a,b).Item2,1) % 360:000.0}°";
        string Position(Geo p)=>grid?"\n"+Nav.Coordinates(p):p.ToString();
        var runways = field.Runways.Select(r =>
            $"{r.EndA} / {r.EndB}      {r.Length:0} × {r.Width:0} m" +
            (r.From>0 || r.To<1000 ? Ui.F($"\n铺装约 {r.PavedLength:0} m · 标号按铺装边缘定位") : "") +
            $"\n{r.EndA}   {Course(r.A,r.B)}   {Position(r.Start)}\n{r.EndB}   {Course(r.B,r.A)}   {Position(r.End)}");
        var p = field.Center;
        string altitude = "";
        if (data != null)
        {
            var z = data.Sample(p.Lat, p.Lon, Nav.MercY(p.Lat), out var step);
            if (step > 0) altitude = Ui.F($"\n中心地面约 {z:0} m  /  {z / .3048:0} ft");
        }
        var missing = new[] { "TACAN", "ILS" }.Where(t => !field.Navigation.Contains(t) && !(t == "TACAN" && field.Navigation.Contains("VORTAC")));
        string extra = missing.Any() ? "\n" + string.Join("、",missing) + Ui.T(" 未读取到关联台站") : "";
        string text = Ui.F($"{field}   ·   ID {field.Id}\n{(grid?Nav.Coordinates(p):p.ToString())}{altitude}\n\n跑道   /   标称尺寸 · 真航向 · 图示端点\n") +
            string.Join("\n\n", runways) + Ui.T("\n\n通信   /   DCS Radio\n") + (field.Radio.Length > 0 ? field.Radio.Trim() : Ui.T("未读取到通信资料")) +
            Ui.T("\n\n导航   /   DCS Beacons\n") + field.Navigation.Trim() + extra;
        return text.Contains('≈') ? text + Ui.T("\n\n≈ 表示由台站位置或跑道轴线推算") : text;
    }
}
