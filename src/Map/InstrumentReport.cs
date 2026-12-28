using System.Windows.Documents;
using static Director.Ink;
namespace Director;

// Keep the same complete text for copying. Structured blocks share the labels
// and raw measurements with kneeboard and server instrumentation.
public sealed class InstrumentReport : StackPanel
{
    public string Text { get; private set; } = "";
    const string Navy = "#10223E", Slate = "#52657F", Blue = "#0964F4";
    static TextBlock Line(string s, double font = 14, bool bold = false, string color = Slate)
    {
        var text = WorkspaceWidgets.LabelText(s, font, bold, color);
        text.Margin = new(3, 4, 3, 4); text.TextWrapping = TextWrapping.Wrap;
        text.TextTrimming = TextTrimming.None; return text;
    }
    internal void Show(string value, bool airport)
    {
        Text = value; Children.Clear();
        var parts = value.Split("\n\n", StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0) Children.Add(WorkspaceWidgets.Rule(10));
            string[] rows = parts[i].Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (rows.Length == 0) continue;
            if (!airport)
            {
                if (rows.Length == 1) { Children.Add(Line(rows[0], 13)); continue; }
                Children.Add(Line(rows[0], 15, true, Navy));
                foreach (string row in rows.Skip(1))
                {
                    var split = row.IndexOf("°T", StringComparison.Ordinal);
                    if (split < 0) { Children.Add(Line(row, 14)); continue; }
                    var bearing = Line(row[..(split + 2)], 19, true, Blue); bearing.Width = 78;
                    var reading = Line(row[(split + 2)..].Trim(), 14, true, Navy);
                    var line = new DockPanel(); line.Children.Add(bearing); line.Children.Add(reading); Children.Add(line);
                }
                continue;
            }
            if (i == 0)
            {
                Children.Add(Line(rows[0], 18, true, Navy));
                foreach (var row in rows.Skip(1)) Children.Add(Line(row, 13.5));
                continue;
            }
            foreach (string row in rows)
            {
                int split = row.IndexOf("   /   ", StringComparison.Ordinal);
                if (split >= 0)
                {
                    var heading = Line(row[..split], 16.5, true, Navy);
                    var note = Line(row[(split + 7)..], 12.5, false, Slate);
                    Children.Add(WorkspaceWidgets.Beside(heading, note)); continue;
                }
                if (row.Contains(" × "))
                {
                    Children.Add(Line(row, 15, true, Blue)); continue;
                }
                if (row.Contains(" MHz") || row.Contains(" kHz"))
                {
                    string[] cells = row.Split("   ", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var key = Line(cells[0], 13.5);
                    var detail = Line(string.Join("   ", cells.Skip(1)), 13.5, true, Navy);
                    detail.TextAlignment = TextAlignment.Right;
                    if (cells.Length > 1) Children.Add(WorkspaceWidgets.Columns((1, key), (1.75, detail)));
                    else Children.Add(key);
                    continue;
                }
                Children.Add(Line(row, 13.4));
            }
        }
        if (!airport) Children.Add(Line(Ui.T("按住 Shift 点选地面，按 Esc 退出测距。"), 12.5));
    }
}
