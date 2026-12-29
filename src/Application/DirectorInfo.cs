using System.Reflection;
namespace Director;

// Files, configuration and UI labels share the same installation identity.
// Reading a path does not require the WPF application or its startup code.
internal static class DirectorInfo
{
    public const string DisplayName = "DCS Director";
    public static string DisplayVersion { get; } =
        typeof(DirectorInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;
    public static string Assets { get; } = Path.Combine(AppContext.BaseDirectory, "Assets");
    public static string Local { get; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DCS Director");
}
