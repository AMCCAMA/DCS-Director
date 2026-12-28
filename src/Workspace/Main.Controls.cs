using System.Windows.Automation;
using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

public partial class Main
{
    internal Window Dialog(string title, UIElement content, double width, double height) =>
        new Sheet(this, title, width, height) { Body = content };
    void Add(UIElement c) => Details.Children.Add(c);
    void Row(params UIElement[] controls) => Add(Equal(controls));
    TextBox Field(string title, string value)
    {
        var p = new DockPanel();
        var t = Hint(title); t.Width = 72;
        var box = Input(value); AutomationProperties.SetName(box, title);
        p.Children.Add(t); p.Children.Add(box); Add(p); return box;
    }
    void ClearPage()
    {
        captureEdits = null;
        PanelHeading.Children.Clear(); FixedHead.Children.Clear();
        FixedFoot.Children.Clear(); Details.Children.Clear();
        laserRows=null; laserStatusKey=""; laserLabels.Clear(); coordinatePreview=null; recipientSummary=null;
        orderButtons.Clear(); sendRoute = null; routePane = null;
        telemetry=null; draftText=null;
    }
    void PageTitle(string title, string subtitle = "", string model = "")
    {
        var labels = new StackPanel();
        var main = LabelText(title, model != "" ? 27 : 22, true, Navy);
        main.ToolTip = title;
        labels.Children.Add(main);
        if (subtitle != "")
        {
            var sub = LabelText(subtitle, 13, false, Slate); sub.Margin = new(0, 4, 0, 0); sub.ToolTip = subtitle;
            labels.Children.Add(sub);
        }
        var portrait = UnitPortrait(model,104,live ? Map.Current?.Kind ?? "static" : focus.Category);
        PanelHeading.Children.Add(portrait == null ? labels : Beside(labels, portrait));
    }
    void Footer(UIElement actions)
    {
        FixedFoot.Children.Add(Rule(8));
        if (actions is System.Windows.Controls.Panel p)
            foreach (var button in p.Children.OfType<Button>()) button.MinHeight = 44;
        if (actions is Button b) b.MinHeight = 45;
        FixedFoot.Children.Add(actions);
    }
}
