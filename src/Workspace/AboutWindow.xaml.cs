using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Media.Animation;

namespace Director;

public partial class Main
{
    void OpenAbout(object sender, RoutedEventArgs e)
    {
        var about = new AboutWindow { Owner = this };
        if (SystemParameters.ClientAreaAnimation)
        {
            var pulse = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            pulse.KeyFrames.Add(new LinearDoubleKeyFrame(.87, TimeSpan.FromMilliseconds(65)));
            pulse.KeyFrames.Add(new LinearDoubleKeyFrame(1.09, TimeSpan.FromMilliseconds(165)));
            pulse.KeyFrames.Add(new LinearDoubleKeyFrame(1, TimeSpan.FromMilliseconds(275)));
            BrandScale.BeginAnimation(ScaleTransform.ScaleXProperty, pulse);
            BrandScale.BeginAnimation(ScaleTransform.ScaleYProperty, pulse);
        }
        ModeFly.Visibility = SkyMenu.Visibility = Visibility.Collapsed;
        Shade.Visibility = Visibility.Visible;
        try { about.ShowDialog(); }
        finally { Shade.Visibility = Visibility.Collapsed; }
    }
}

public partial class AboutWindow : Window
{
    public AboutWindow()
    {
        InitializeComponent();
        Icon = ApplicationArtwork.Icon;
        WingBadge.Source = ApplicationArtwork.Badge;
        if (WingBadge.Source is null) WingFrame.Visibility = Visibility.Collapsed;
        LoadContacts();
        if (SystemParameters.ClientAreaAnimation)
            Loaded += (_, _) =>
            {
                var duration = TimeSpan.FromMilliseconds(200);
                Card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration) { FillBehavior = FillBehavior.Stop });
                Slide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10, 0, duration)
                {
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut },
                    FillBehavior = FillBehavior.Stop
                });
            };
    }

    void LoadContacts()
    {
        using var source = typeof(AboutWindow).Assembly.GetManifestResourceStream("Director.Contacts.json");
        if (source == null) return;
        Dictionary<string, string>? data;
        try { data = JsonSerializer.Deserialize<Dictionary<string, string>>(source); }
        catch (JsonException) { return; }
        if (data == null || new[] { "QQ", "Discord", "Wing" }.Any(k => string.IsNullOrWhiteSpace(data.GetValueOrDefault(k)))) return;
        Qq.Tag = data["QQ"];
        Qq.Content = $"QQ：{Qq.Tag}";
        Discord.Tag = data["Discord"];
        Discord.Content = $"Discord：{Discord.Tag}";
        Wing.Tag = data["Wing"];
        Wing.Content = Ui.F($"欢迎加入北极星志愿者航空联队QQ：{Wing.Tag}");
        Creator.Margin = new Thickness(0, 8, 0, 4);
        Contacts.Visibility = Visibility.Visible;
    }

    void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    async void CopyContact(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var glyph = (TextBlock)button.Template.FindName("Copy", button);
        try
        {
            Clipboard.SetText((string)button.Tag);
            glyph.Text = "\uE73E";
        }
        catch (ExternalException) { glyph.Text = "\uE7BA"; }
        await Task.Delay(1300);
        glyph.Text = "\uE8C8";
    }
}
