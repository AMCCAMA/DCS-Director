using System.Windows.Media.Imaging;

namespace Director;

// The optional local artwork stays outside the public source tree.
internal static class ApplicationArtwork
{
    internal static BitmapSource? Icon { get; } = Load("director.ico");
    internal static BitmapSource? Header { get; } = Load("PolarisB2.png") ?? Icon;
    internal static BitmapSource? Badge { get; } = Load("PolarisWing.png");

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
}
