using System.Windows.Media.Imaging;

namespace Director;

// The optional local artwork stays outside the public source tree.
internal static class ApplicationArtwork
{
    internal static BitmapSource? Icon { get; } = Load("director.ico");
    internal static BitmapSource Header { get; } = Load("PolarisB2.png") ?? Compass(96);
    internal static BitmapSource Badge { get; } = Load("PolarisWing.png") ?? Compass(336);

    static BitmapSource? Load(string name)
    {
        var path = Path.Combine(DirectorInfo.Assets, name);
        if (!File.Exists(path)) return null;
        try
        {
            using var stream = File.OpenRead(path);
            var image = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or FileFormatException)
        {
            System.Diagnostics.Trace.TraceWarning("Unable to load {0}. {1}", name, ex.Message);
            return null;
        }
    }

    static BitmapSource Compass(int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(size / 100d, size / 100d));
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(27, 48, 107)), null, new Point(50, 50), 47, 47);
            dc.DrawEllipse(null, new Pen(Brushes.LightSkyBlue, 2), new Point(50, 50), 34, 34);
            dc.DrawGeometry(Brushes.White, null, Geometry.Parse("M50,10 L72,74 50,61 28,74 Z"));
            dc.DrawGeometry(Brushes.LightSkyBlue, null, Geometry.Parse("M50,10 L72,74 50,61 Z"));
            dc.Pop();
        }
        var image = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }
}
