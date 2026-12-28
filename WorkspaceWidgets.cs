using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using static Director.Ink;

namespace Director;

// Stateless visual factories shared by the shell, sheets and editors.
// No connection, mission, map or main-window lifetime is captured here.
internal static class WorkspaceWidgets
{
    internal const string Navy = "#10223E", Slate = "#52657F", Stroke = "#D4DFEB", Blue = "#0964F4", Ice = "#E1EFFF",
        Hot = "#BC3239", Rose = "#FFF0F0", Paper = "#FFFFFF", Clear = "#00000000", Green = "#007D64", Amber = "#9F5700";

    internal static TextBlock LabelText(string value, double size = 14, bool bold = false, string? color = null)
    {
        var text = new TextBlock
        {
            Text = value,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            FontSize = size
        };
        if (color != null) text.Foreground = B(color);
        return text;
    }
    internal static FrameworkElement Pair(string title, string sub)
    {
        var p = new StackPanel();
        p.Children.Add(LabelText(title, 15, true));
        var t = LabelText(sub, 12.5, false, Slate);
        t.Margin = new(0, 3, 0, 0); p.Children.Add(t); return p;
    }
    internal static void Accent(Button b,bool on)
    {
        b.Background=B(on?Ice:Clear);
        b.Foreground=B(on?Blue:Navy);
    }
    internal static Button Btn(string label, Action on, bool main = false)
    {
        var b = new Button { Content = label };
        if (main) b.SetResourceReference(FrameworkElement.StyleProperty, "Primary");
        b.Click += (_, _) => on();
        return b;
    }
    internal static Button IconBtn(string label, string glyph, Action on, bool primary = false)
    {
        var b = Btn(label, on, primary);
        b.Tag = glyph;
        return b;
    }
    internal static Button Link(string label, Action on, string? glyph = null)
    {
        var b = Btn(label, on);
        b.SetResourceReference(FrameworkElement.StyleProperty, "Link");
        b.Tag = glyph;
        return b;
    }
    internal static Button Destructive(Button b, bool immediate = false)
    {
        b.Background = B(immediate ? Hot : Rose);
        b.Foreground = B(immediate ? Paper : Hot);
        b.BorderThickness = new(0);
        return b;
    }
    internal static TextBlock Heading(string value) => new() { Text = value, Foreground = B(Navy), FontWeight = FontWeights.SemiBold, FontSize = 17, Margin = new(3, 9, 3, 7), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    internal static TextBlock Hint(string value) => new() { Text = value, Foreground = B(Slate), FontSize = 13, Margin = new(3, 4, 3, 5), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    internal static Border Rule(double space = 9) => new() { Height = 1, Background = B(Stroke), Margin = new(3, space, 3, space) };
    internal static Border Tip(string text, string ink = Slate, string paper = "#EFF5FC")
    {
        var label = Hint(text); label.Foreground = B(ink); label.LineHeight = 20;
        return new Border { Child = label, Margin = new(3, 7, 3, 6), CornerRadius = new(10), Padding = new(9, 5, 9, 5), Background = B(paper) };
    }
    internal static DockPanel Beside(UIElement body, UIElement action)
    {
        var d = new DockPanel(); DockPanel.SetDock(action, Dock.Right);
        d.Children.Add(action); d.Children.Add(body); return d;
    }
    internal static Grid Columns(params (double weight, UIElement field)[] items)
    {
        var row = new Grid();
        foreach (var (weight, field) in items)
        {
            Grid.SetColumn(field, row.ColumnDefinitions.Count);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(weight, GridUnitType.Star) });
            row.Children.Add(field);
        }
        return row;
    }
    internal static UniformGrid Equal(params UIElement[] controls)
    {
        var row = new UniformGrid { Rows = 1 };
        foreach (var item in controls) row.Children.Add(item);
        return row;
    }
    internal static StackPanel Caption(string name, Control input)
    {
        var p = new StackPanel();
        var label = Hint(name); label.Margin = new(4, 6, 3, 1);
        AutomationProperties.SetName(input, name);
        p.Children.Add(label); p.Children.Add(input); return p;
    }
    internal static TextBox Input(string text, Action<string>? change = null)
    {
        var box = new TextBox { Text = text };
        if (change != null) box.TextChanged += (_, _) => change(box.Text.Trim());
        return box;
    }
    internal static UIElement Entry(string label, string text, Action<string> update) => Caption(label, Input(text, update));
    internal static Image? UnitPortrait(string model, double width, string kind = "static")
    {
        if (string.IsNullOrWhiteSpace(model)) return null;
        var symbol=UnitSymbols.Resolve(kind,model);
        var image=UnitSymbols.Thumbnail(kind,model,width);
        image.Height=width*(symbol.Top || symbol.Fixed ? .60 : .43);
        image.Margin=new(6,0,2,0);
        image.ToolTip=model;
        return image;
    }
    internal static Border Segments(string[] labels, int selected, Action<int> choose)
    {
        var row = new UniformGrid { Rows = 1 };
        for (int i = 0; i < labels.Length; i++)
        {
            int n = i;
            var b = Btn(labels[i], () => choose(n));
            b.SetResourceReference(FrameworkElement.StyleProperty, "Plain");
            b.Background = B(n == selected ? Paper : Clear);
            b.Foreground = B(n == selected ? Blue : Slate);
            b.FontWeight = n == selected ? FontWeights.SemiBold : FontWeights.Normal;
            b.Padding = new(4, 5, 4, 5); b.Margin = new(1);
            row.Children.Add(b);
        }
        return new Border { Child = row, Padding = new(2), Margin = new(3, 10, 3, 9), Background = B("#EAF0F6"), CornerRadius = new(12) };
    }
}
