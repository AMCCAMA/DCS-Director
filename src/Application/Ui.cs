namespace Director;

// Translate application-owned text only. Mission data, identifiers and interpolated
// arguments never go through the dictionary. DCS and file formats stay invariant.
internal static partial class Ui
{
    internal static bool English { get; private set; }
    static string? preferences;

    internal static string T(string text) =>
        English && EnglishText.TryGetValue(text, out var value) ? value : text;

    internal static string F(FormattableString text) =>
        string.Format(CultureInfo.CurrentCulture, T(text.Format), text.GetArguments());

    internal static void Initialize(bool review, string[] args)
    {
        preferences = review ? null : Path.Combine(DirectorInfo.Local, "language.txt");
        Apply(review ? args.Contains("--english") || args.FirstOrDefault() == "--language-qa" : Read(preferences!));
    }

    internal static bool Read(string path)
    {
        try { return File.Exists(path) && File.ReadAllText(path).Trim() == "en"; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning(e.Message);
            return false;
        }
    }

    internal static void Save(string path, bool english)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, english ? "en" : "zh-CN");
        File.Move(temp, path, true);
    }

    internal static void SetLanguage(bool english)
    {
        Apply(english);
        if (preferences != null) Save(preferences, English);
    }

    static void Apply(bool english)
    {
        English = english;
        var resources = Application.Current.Resources;
        foreach (var (key, text) in Labels) resources[key] = T(text);
    }
}
