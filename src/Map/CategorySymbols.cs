using System.Windows.Media.Imaging;

namespace Director;

// Source-only builds use five original category marks. Keep them outside the
// model catalog: they must never imply a positive type or weapon match.
internal static class CategorySymbols
{
    internal const string Source = "generated-category";
    static UnitSymbol Mark(string kind) => new("", kind, "@" + kind, Source);
    static readonly UnitSymbol Plane = Mark("air"), Helicopter = Mark("helo"),
        Ship = Mark("ship"), Static = Mark("static"), Ground = Mark("ground");

    internal static UnitSymbol Resolve(string kind) => kind switch
    {
        "air" or "plane" => Plane,
        "helo" or "helicopter" => Helicopter,
        "ship" => Ship,
        "static" => Static,
        _ => Ground
    };

    // Tint samples a 160 x 160 straight-alpha BGRA profile at twice the icon resolution.
    internal static BitmapSource Draw(string kind)
    {
        var shape = Geometry.Parse(kind switch
        {
            "air" => "M80,10 L92,59 148,92 148,105 91,89 87,123 105,138 105,146 80,140 55,146 55,138 73,123 69,89 12,105 12,92 68,59 Z",
            "helo" => "M14,43 H117 V50 H74 V64 H95 Q130,64 143,96 H72 L51,74 H29 L19,59 H43 L52,65 H64 V50 H14 Z M68,102 H76 V111 H111 V102 H119 V111 H137 V119 H57 V111 H68 Z",
            "ship" => "M9,83 H151 L126,108 H32 Z M42,77 V57 H72 V39 H81 V57 H101 V68 H117 V77 Z",
            "static" => "M80,20 L140,80 80,140 20,80 Z M80,48 L48,80 80,112 112,80 Z",
            _ => "M18,68 H41 V48 H99 V68 H120 L141,88 V103 H18 Z M34,109 H59 V121 H34 Z M102,109 H127 V121 H102 Z"
        });
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawGeometry(Brushes.SlateGray, null, shape);
        var image = new RenderTargetBitmap(160, 160, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        return new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
    }
}
