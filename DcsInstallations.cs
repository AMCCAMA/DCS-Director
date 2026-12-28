using Microsoft.Win32;
using System.Text.RegularExpressions;

namespace Director;

// Only inspect known install locations, never recurse through the user's drives.
internal static class DcsInstallations
{
    static bool Unavailable(Exception e) => e is IOException or UnauthorizedAccessException
        or ArgumentException or System.Security.SecurityException or NotSupportedException;

    internal static bool Valid(string? folder) => !string.IsNullOrWhiteSpace(folder) &&
        Path.IsPathFullyQualified(folder) && Directory.Exists(Path.Combine(folder, "Mods", "terrains"));

    internal static string Read(string file)
    {
        try { return File.Exists(file) ? File.ReadAllText(file).Trim() : ""; }
        catch (Exception e) when (Unavailable(e)) { return ""; }
    }

    static string? RegistryPath(string key, string value)
    {
        try { return Registry.GetValue(key, value, null) as string; }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    static IEnumerable<string?> Candidates()
    {
        foreach (var prefix in new[] { @"HKEY_CURRENT_USER\Software", @"HKEY_LOCAL_MACHINE\Software",
            @"HKEY_LOCAL_MACHINE\Software\WOW6432Node" })
            foreach (var variant in new[] { "DCS World", "DCS World OpenBeta", "DCS World Server", "DCS World OpenBeta Server" })
                yield return RegistryPath(prefix + @"\Eagle Dynamics\" + variant, "Path");

        var steam = RegistryPath(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath")
            ?? RegistryPath(@"HKEY_LOCAL_MACHINE\Software\WOW6432Node\Valve\Steam", "InstallPath");
        if (steam != null && Local(steam))
            foreach (var root in SteamRoots(steam)) yield return root;

        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        yield return Path.Combine(programs, @"Eagle Dynamics\DCS World");
        yield return Path.Combine(programs, @"Eagle Dynamics\DCS World Server");
        using var portable = typeof(DcsInstallations).Assembly.GetManifestResourceStream("Director.InstallRoots.txt");
        if (portable == null) yield break;
        using var lines = new StreamReader(portable);
        while (lines.ReadLine() is { } path)
            if (Local(path.Trim())) yield return path.Trim();
    }

    static bool Local(string path) => path.Length >= 3 && char.IsAsciiLetter(path[0]) &&
        path[1] == ':' && path[2] is '\\' or '/';

    internal static IEnumerable<string> SteamRoots(string steam)
    {
        var vdf = Read(Path.Combine(steam, "steamapps", "libraryfolders.vdf"));
        var libraries = Regex.Matches(vdf, """(?im)^\s*"path"\s*"([^"\r\n]+)"\s*$""")
            .Select(m => m.Groups[1].Value.Replace(@"\\", @"\")).Prepend(steam);
        foreach (var library in libraries.Where(Local).Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var name in new[] { "DCSWorld", "DCS World" })
                yield return Path.Combine(library, "steamapps", "common", name);
    }

    static readonly Lazy<string[]> installed = new(() => Candidates().Where(p => p != null && Local(p))
        .Select(p => Path.TrimEndingDirectorySeparator(p!.Replace('/', '\\')))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray());

    internal static IEnumerable<string> Roots(string custom) =>
        installed.Value.Prepend(custom).Where(Valid).Distinct(StringComparer.OrdinalIgnoreCase);

    internal static string[] Theatres(string path)
    {
        try
        {
            return Directory.EnumerateDirectories(Path.Combine(path, "Mods", "terrains"))
                .Where(dir => Directory.Exists(Path.Combine(dir, "Surface")) || Directory.Exists(Path.Combine(dir, "Scenes")))
                .Select(dir => Path.GetFileName(dir)).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (Exception e) when (Unavailable(e)) { return []; }
    }
}
