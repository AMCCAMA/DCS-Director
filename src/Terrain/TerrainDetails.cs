namespace Director;

// A cached tile outlives the language that was active while it was built.
// Keep the facts needed for credits and sampling independent of the caption.
internal sealed record TerrainDetails(int Dcs, int Missing, int Count, double Best, double Worst,
    bool? Regional, double? Spacing, bool Roads, bool Bridges, bool PartialRoads, int Runways,
    int ContourInterval, Terrain.Imagery Satellite)
{
    internal bool Overview => Missing != Count && (Regional ?? (Dcs + Missing < Count));

    internal string Describe()
    {
        string source;
        if (Missing == Count) source = Ui.T("已超出 DCS 地图范围");
        else if (Regional.HasValue)
            source = Ui.F($"DCS {(Regional.Value ? Ui.T("区域概览") : Ui.T("本机地表"))} · 水系 · 栅格 {Spacing:0.#} m");
        else
        {
            string range = Worst - Best < .05 ? $"{Best:0.#}" : $"{Best:0.#}–{Worst:0.#}";
            source = Dcs > 0 ? Ui.F($"DCS {Dcs * 100.0 / Count:0.#}% · 采样 {range} m") +
                (Overview ? Ui.T(" + 概览") : "") : Ui.T("离线概览 · Mapzen");
            source += Ui.T(" · 无 DCS 水系");
        }
        if (Roads) source += Ui.T(" · 路网");
        if (Bridges) source += Ui.T(" · 桥面");
        if (PartialRoads) source += Ui.T(" · 路网不完整");
        if (Runways > 0) source += Ui.T(" · 跑道 ") + Runways;
        if (ContourInterval > 0) source += Ui.F($" · 等高距 {ContourInterval} m");
        if (Missing > 0 && Missing < Count) source += Ui.T(" · 部分无数据");
        return source + (Satellite switch
        {
            Terrain.Imagery.Missing => Ui.T(" · 影像不可用"),
            Terrain.Imagery.Partial => Ui.T(" · 影像不完整"),
            Terrain.Imagery.Complete => " · Esri",
            _ => ""
        });
    }
}
