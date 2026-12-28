using System.Windows.Input;
using System.Windows.Shell;
using static Director.Ink;
namespace Director;

public sealed class VersionTag : Border
{
    public VersionTag()
    {
        Background = B("#EFF0FF");
        CornerRadius = new(10);
        Padding = new(10, 3, 10, 4);
        VerticalAlignment = VerticalAlignment.Center;
        Child = WorkspaceWidgets.LabelText(DirectorInfo.DisplayVersion, 14, true, "#413797");
    }
}

// Common chrome for the preview and the three modal editors. The real owner
// remains visible so a dialog can be moved away from the area being edited.
public class Sheet : Window
{
    readonly DockPanel surface = new();
    protected readonly TextBlock Subtitle = WorkspaceWidgets.Hint("");
    internal UIElement Body { set => surface.Children.Add(value); }
    internal Sheet(Window owner, string title, double width, double height, UIElement? titleSuffix = null, FrameworkElement? headerAction = null)
    {
        Owner = owner; Resources = owner.Resources;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Title = title; ShowInTaskbar = false;
        Width = Math.Min(width, SystemParameters.WorkArea.Width * .98);
        Height = Math.Min(height, SystemParameters.WorkArea.Height * .97);
        MinWidth = Math.Min(Width, 470); MinHeight = Math.Min(Height, 370);
        FontFamily = owner.FontFamily; FontSize = owner.FontSize; UseLayoutRounding = true;
        Background = B("#FFFFFF"); Foreground = B("#10223E");
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 58,
            GlassFrameThickness = new(0),
            ResizeBorderThickness = new(6),
            UseAeroCaptionButtons = false
        });
        var close = WorkspaceWidgets.Btn("\uE8BB", Close); close.SetResourceReference(StyleProperty, "Icon");
        close.SetResourceReference(ToolTipProperty, "Ui.Close");
        WindowChrome.SetIsHitTestVisibleInChrome(close, true);
        close.SetResourceReference(System.Windows.Automation.AutomationProperties.NameProperty, "Ui.Close");
        var titleText = WorkspaceWidgets.LabelText(title, 22, true, "#10223E");
        titleText.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(Title)) { Source = this });
        UIElement caption = titleText;
        if (titleSuffix != null)
            caption = new StackPanel { Orientation = Orientation.Horizontal, Children = { caption, titleSuffix } };
        UIElement heading = WorkspaceWidgets.Beside(caption, Subtitle);
        if (headerAction != null)
        {
            WindowChrome.SetIsHitTestVisibleInChrome(headerAction, true);
            heading = WorkspaceWidgets.Beside(heading, headerAction);
        }
        var header = WorkspaceWidgets.Beside(heading, close);
        header.Margin = new(22, 14, 16, 10);
        DockPanel.SetDock(header, Dock.Top); surface.Children.Add(header);
        var line = WorkspaceWidgets.Rule(0); line.Margin = new(20, 0, 20, 0);
        DockPanel.SetDock(line, Dock.Top); surface.Children.Add(line);
        Content = surface;
        if(owner is Main main)
        {
            Loaded += (_, _) => main.Shade.Visibility = Visibility.Visible;
            Closed += (_, _) => main.Shade.Visibility = Visibility.Collapsed;
        }
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && Keyboard.FocusedElement is not ComboBox { IsDropDownOpen: true })
            { e.Handled = true; Close(); }
        };
    }
}
