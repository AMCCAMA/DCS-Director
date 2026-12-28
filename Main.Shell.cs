using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using static Director.Ink;
using static System.Math;
using static Director.WorkspaceWidgets;

namespace Director;

public partial class Main
{
    static readonly FontFamily Symbols = new("Segoe Fluent Icons, Segoe MDL2 Assets");
    readonly WorkspaceLayout layout=new();
    bool applyingLayout;
    readonly RotateTransform compass = new();
    readonly DispatcherTimer toast = new() { Interval = TimeSpan.FromSeconds(5) };
    static Visibility Vis(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
    static void TapButton(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    void InitShell()
    {
        InitRemote();
        InitLighting();
        Map.WindowOverlay = true;
        Needle.RenderTransform = compass;
        Map.CameraChanged = UpdateOptics;
        Map.FinishChanged = msg => FinishInfo.Text = msg;
        MouseInfo.ToolTip = MapInfo.Text;
        Map.ShowSpots = Spots.IsChecked == true;
        MinBtn.Click += (_, _) => SystemCommands.MinimizeWindow(this);
        MaxBtn.Click += (_, _) => { if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this); else SystemCommands.MaximizeWindow(this); };
        CloseBtn.Click += (_, _) => Close();
        StateChanged += (_, _) =>
        {
            bool max = WindowState == WindowState.Maximized;
            MaxBtn.Content = max ? "\uE923" : "\uE922"; MaxBtn.ToolTip = max ? Ui.T("还原") : Ui.T("最大化");
        };
        ModeBtn.Click += (_, _) => ModeFly.Visibility = Vis(ModeFly.Visibility != Visibility.Visible);
        PreviewMouseDown += (_, _) =>
        {
            if (!ModeBtn.IsMouseOver && !ModeFly.IsMouseOver) ModeFly.Visibility = Visibility.Collapsed;
            if (!Solar.IsMouseOver) SkyMenu.Visibility = Visibility.Collapsed;
        };
        Deactivated += (_, _) => ModeFly.Visibility = SkyMenu.Visibility = Visibility.Collapsed;
        MenuOpen.Click += (_, _) => { ModeFly.Visibility = Visibility.Collapsed; TapButton(OpenBtn); };
        MenuSettings.Click += (_, _) => { ModeFly.Visibility = Visibility.Collapsed; Settings(); };
        FoldRoster.Click += (_, _) => { layout.RosterOpen = false; PaneLayout(); };
        RevealRoster.Click += (_, _) => { layout.RosterOpen = true; PaneLayout(); };
        ToggleLocate.Click += (_, _) => { layout.LocatorOpen = !LocateTools.IsVisible; PaneLayout(); };
        FoldInspector.Click += (_, _) => { layout.InspectorOpen = false; PaneLayout(); };
        RevealInspector.Click += (_, _) => { layout.InspectorOpen = true; PaneLayout(); };
        var links = new[] { LibraryTab, PreviewTab, OrdersTab, DirectorTab };
        for (int i = 0; i < links.Length; i++)
        {
            int selected = i;
            links[i].Click += (_, _) => OpenPanel(selected);
        }
        PanBtn.Click += (_, _) => SetTool("选择");
        HeightScale.Click += (_, _) => TapButton(ZScale);
        ResetNorth.Click += (_, _) => TapButton(North);
        FrameLayer.Click += (_, _) => { HideLayers(); FitTo(); };
        LayerClose.Click += (_, _) => HideLayers();
        LayerBtn.Click += (_, _) =>
        {
            if (LayersPanel.Visibility == Visibility.Visible) { HideLayers(); return; }
            SetTool("选择"); LayersPanel.Visibility = Visibility.Visible; PaneLayout();
        };
        foreach (var b in new[] { Explore, ShowWater, ShowCity, SeeBulls })
            b.Click += (_, _) => HideLayers();
        toast.Tick += (_, _) => { toast.Stop(); StatusPanel.Visibility = Visibility.Collapsed; };
        Closed += (_, _) => toast.Stop();
        SizeChanged += (_, _) => PaneLayout();
        Loaded += (_, _) => PaneLayout();
        DetailsScroll.PreviewMouseWheel += BubbleWheel;
        InstrumentScroll.PreviewMouseWheel += BubbleWheel;
        PaneLayout();
    }
    // A wheel over a long list scrolls that list first. At its ends continue
    // through the enclosing inspector instead of zooming the map underneath it.
    static void BubbleWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer outer || outer.ScrollableHeight <= 0 || e.OriginalSource is not Visual origin) return;
        for (DependencyObject? at = origin; at != null && at != outer; at = VisualTreeHelper.GetParent(at))
        {
            if (at is not ScrollViewer inner || inner.ScrollableHeight <= 0) continue;
            if (e.Delta > 0 ? inner.VerticalOffset > .2 : inner.VerticalOffset < inner.ScrollableHeight - .2) return;
            outer.ScrollToVerticalOffset(outer.VerticalOffset - e.Delta * .53); e.Handled = true; return;
        }
    }
    void HideLayers()
    {
        LayersPanel.Visibility = Visibility.Collapsed;
        PaneLayout();
    }
    void ShowInspector()
    {
        layout.InspectorOpen = true;
        LayersPanel.Visibility = InstrumentBox.Visibility = Visibility.Collapsed;
        PaneLayout();
    }
    void PaneLayout()
    {
        if (applyingLayout) return;
        applyingLayout = true;
        try
        {
            var size=new Size(ActualWidth>0?ActualWidth:Width,ActualHeight>0?ActualHeight:Height);
            bool floating=LayersPanel.Visibility==Visibility.Visible || InstrumentBox.Visibility==Visibility.Visible;
            layout.Arrange(size,new(live,live && server.Current==null,server.CanControl,Map.Tool=="剖面",floating,Ui.English));
            ArrangePanels();
            ArrangeHeader();
            ArrangeFooter();
            Accent(LayerBtn, LayersPanel.Visibility == Visibility.Visible);
            Map.WorkspaceInsets=layout.Insets;
            Map.Overlay();
        }
        finally { applyingLayout = false; }
    }
    void ArrangePanels()
    {
        if(routePane!=null)routePane.View.MaxHeight=layout.RouteHeight;
        Roster.Width=layout.LeftWidth;
        RightStack.Width=layout.RightWidth;
        Roster.Visibility=Vis(layout.Roster);
        RevealRoster.Visibility=Vis(layout.RevealRoster);
        Inspector.Visibility=Vis(layout.Inspector);
        RightStack.Visibility=Vis(layout.Right);
        RevealInspector.Visibility=Vis(layout.RevealInspector);
        Grid.SetColumnSpan(Roster,layout.Drawer?2:1);
        if(layout.Drawer)
        {
            Roster.HorizontalAlignment=HorizontalAlignment.Left;
            System.Windows.Controls.Panel.SetZIndex(Roster,3);
        }
        LocateTools.Visibility=Vis(layout.Locator);
        MemberPicker.Visibility=Vis(layout.MemberPicker && focus?.Units.Count>0);
        ToggleLocate.Content=layout.Locator?"\uE70E":"\uE70D";
        LocateTitle.Text=layout.Locator?Ui.T("机场定位"):Ui.T("机场与城镇定位");
        Workspace.Margin=layout.Margin;
        RightStack.Margin=layout.RightMargin;
        Locator.Margin=new(0,layout.Short?-3:0,0,0);
        Solar.Margin=new(layout.Drawer?layout.LeftWidth:0,0,0,0);
        SkyMenu.Width=layout.SkyMenuWidth;
    }
    void ArrangeHeader()
    {
        bool dense=layout.DenseHeader;
        ClockIcon.Visibility=Vis(!dense);
        Wordmark.Visibility=Vis(layout.Wordmark);
        Wordmark.FontSize=dense?17:20;
        BrandImage.Width=BrandImage.Height=dense?32:38;
        Brand.Padding=dense?new(8,4,5,4):new(11,5,9,5);
        TopBar.Margin=layout.Short?new(13,10,13,0):new(18,16,18,0);
        SessionTime.Visibility=Vis(layout.SessionTime);
        SettingsBtn.ToolTip=layout.ShortSettingsHint?Ui.T("设置（也可从工作模式菜单进入）"):Ui.T("设置 · 地图画质、GPU 与主机插件");
        TheatreLabel.Visibility=Vis(layout.Theatre);
        TheatreLabel.MaxWidth=dense?73:105;
        TheatreLabel.ToolTip=TheatreLabel.Text;
        SessionTime.Margin=new(dense?10:3,0,3,0);
        SessionPanel.Padding=layout.Compact?new(11,5,6,5):new(15,5,9,5);
        Actions.Width=layout.ActionWidth;
        if(!live)
        {
            OpenBtn.Content=layout.Compact?Ui.T("导入"):Ui.T("导入任务 / 工程");
            SaveBtn.Content=layout.Compact?Ui.T("保存"):Ui.T("保存工程");
        }
        Actions.Visibility=Vis(layout.Actions);
        OnlineSplit.Visibility=Vis(live && !dense);
    }
    void ArrangeFooter()
    {
        BadgePanel.MaxWidth=layout.BadgeWidth;
        BadgePanel.Visibility=Vis(!layout.Compact);
        Coordinates.Width=layout.CoordinateWidth;
        DockBar.Width=layout.Compact?442:505;
        BottomBar.Height=layout.Short?63:73;
        DockBar.HorizontalAlignment=layout.Compact?HorizontalAlignment.Right:HorizontalAlignment.Center;
        BottomBar.Margin=layout.BottomMargin;
        Playback.Visibility=Vis(layout.Playback);
        ScaleArea.Visibility=CoordDivider.Visibility=Vis(layout.CoordinateWidth>=365);
        SmallScale.Visibility=Vis(layout.SmallScale);
        SmallScale.Margin=new(2,0,0,layout.Playback?65:0);
        MouseInfo.FontSize=layout.CoordinateWidth<255?11.7:13;
    }
    void HeaderState()
    {
        var s = server.Current;
        bool ready = live && s != null;
        ModeText.Text = live ? Ui.T("导演控制台") : Ui.T("任务膝板");
        SessionLabel.Text = !live ? Ui.T("工程") : !ready ? (server.Connected ? Ui.T("等待") : Ui.T("离线")) : s!.Paused ? Ui.T("暂停") : Ui.T("在线");
        SessionLabel.ToolTip = live ? server.Status : doc.Mission.Title;
        StatusDot.Fill = B(!live ? Blue : ready && !s!.Paused ? "#12B98C" : "#E29529");
        SessionTime.Text = live ? (ready ? Nav.Time(s!.Seconds) : "--:--:--") : Clock.Text;
        TheatreLabel.Text = Map.Atlas?.Region switch { "Caucasus" => Ui.T("高加索"), "Syria" => Ui.T("叙利亚"), "MarianaIslands" => Ui.T("马里亚纳"), "MarianasWWII" => Ui.T("二战马里亚纳"), "PersianGulf" => Ui.T("波斯湾"), var name => name ?? Ui.T("地图") };
        ProjectTools.Visibility = Vis(!live); LiveTools.Visibility = Vis(ready);
        LiveGroupTitle.Visibility = Vis(live); ServerInfo.Visibility = Vis(live);
        ConnectBtn.Visibility = Vis(live); RefreshHostButton(); RemoteLabels();
        ConnectBtn.Foreground = B(server.Connected ? Slate : Blue);
        ModeFly.Visibility = Visibility.Collapsed;
        PaneLayout();
    }
    void UpdateLandscape()
    {
        var target=navigation.NextLandscape;
        SkyLandscape.Visibility = Landscape.Visibility = Vis(target!=null);
        if(target==null)return;
        SkyLandscape.ToolTip = Landscape.ToolTip = Ui.F($"查看{Ui.T(target.Label)}，进入 3D 视图。再次点击切换地貌，点「适配」返回航线。");
    }
    void ShowLandscape()
    {
        if(navigation.NextLandscape is not {} target)return;
        SkyMenu.Visibility = Visibility.Collapsed;
        HideLayers();
        SetTool("选择");
        ZScale.Visibility = Visibility.Visible;
        Accent(DepthBtn, true); Accent(FlatBtn, false);
        navigation.ShowLandscape(target);
        UpdateLandscape();
        Say(Ui.F($"{Ui.T(target.Label)}    ·    再点「看地貌」切换，点「适配」返回航线"));
    }
    void InitLighting()
    {
        SkyBtn.Click += (_, _) => SkyMenu.Visibility = Vis(SkyMenu.Visibility != Visibility.Visible);
        BuildLights();
    }
    void BuildLights()
    {
        Lights.Children.Clear(); LightOptions.Children.Clear();
        foreach (var row in new[] { Lights, LightOptions })
            foreach (var mode in new[] { MapLight.Dawn, MapLight.Day, MapLight.Dusk, MapLight.Moon })
            {
                var button = Btn(Ui.T(Sky.For(mode).Name), () =>
                {
                    Map.Illuminate(mode);
                    RefreshSun(); SkyMenu.Visibility = Visibility.Collapsed;
                });
                button.Padding = new(4, 5, 4, 5);
                button.Margin = new(2, 1, 2, 1); button.MinHeight = 36;
                button.ToolTip = mode == MapLight.Moon ? Ui.T("东北月光，冷色夜景") : Ui.T("切换至") + Ui.T(Sky.For(mode).Name);
                row.Children.Add(button);
            }
        RefreshSun();
    }
    void RefreshSun()
    {
        var sky = Sky.For(Map.Light);
        SkyText.Text = Ui.T(sky.Name);
        SkyAngle.Text = Ui.F($"{(Map.Light == MapLight.Moon ? Ui.T("月光") : Ui.T("日光"))}   {sky.Bearing:000}°   /   仰角 {sky.Degrees}°");
        SkyBtn.ToolTip = SkyAngle.Text + Ui.T("    ·    切换光照");
        SkyDot.Fill = B(Map.Light switch { MapLight.Moon => "#253D70", MapLight.Day => "#FFB923", MapLight.Dawn => "#FF976B", _ => "#FCA331" });
        SkySign.Stroke = B(Map.Light switch { MapLight.Moon => "#DEEBFF", MapLight.Day => "#F09F00", MapLight.Dawn => "#CA463B", _ => "#BC5D00" });
        SkySign.Fill = Map.Light == MapLight.Moon ? B("#DEEBFF") : null;
        SkySign.Data = Geometry.Parse(Map.Light switch
        {
            MapLight.Moon => "M11,6 C10,12 13,13 16,13 C13,18 6,15 6,11 C6,8 8,6 11,6 Z",
            MapLight.Day => "M11,0 L11,2 M11,20 L11,22 M0,11 L2,11 M20,11 L22,11 M3,3 L5,5 M17,17 L19,19 M3,19 L5,17 M17,5 L19,3",
            _ => "M1,12 L21,12 M4,16 L18,16 M7,20 L15,20"
        });
        foreach (var button in Lights.Children.OfType<Button>().Concat(LightOptions.Children.OfType<Button>()))
        {
            bool selected = Equals(button.Content, Ui.T(sky.Name));
            Accent(button, selected); button.BorderBrush = B(selected ? Ice : Stroke);
        }
    }
    (bool Depth, double Heading, double Height, bool Nautical, double Width, double Span)? lastOptics;
    void UpdateOptics()
    {
        bool nm=!live&&Map.Offline?.Print.Nautical==true;
        var current=(Map.Depth,Map.Yaw,Map.Vertical,nm,Map.ActualWidth,Map.Presented.Width);
        if(lastOptics==current)return;
        var prior=lastOptics;
        lastOptics=current;
        Solar.Visibility = SkyOptions.Visibility = SceneQuality.Visibility = Vis(Map.Depth);
        Detail.Visibility = Vis(!Map.Depth);
        if (!Map.Depth) SkyMenu.Visibility = Visibility.Collapsed;
        compass.Angle = -Map.Yaw;
        double target = Map.Presented.Width * 76 / Max(Map.ActualWidth, 1)/(nm?1852:1);
        double scale = Pow(10, Floor(Log10(target)));
        double dist = scale * (target / scale >= 5 ? 5 : target / scale >= 2 ? 2 : 1);
        ScaleLabel.Text = nm?$"{dist:g} NM":dist >= 1000 ? $"{dist / 1000:g} km" : $"{dist:g} m";
        ScaleLine.Width = Clamp(dist * (nm?1852:1) * Map.ActualWidth / Map.Presented.Width, 8, 85);
        if(prior?.Height!=Map.Vertical)HeightScale.Content = Ui.F($"高程倍率  {Map.Vertical}×");
        HeightScale.IsEnabled = Map.Depth;
    }
    void CursorReadout(string value)
    {
        MousePrecise.Visibility=MouseWhole.Visibility=Visibility.Collapsed;
        MouseInfo.Text=value;
        MousePrecise.Text=MouseWhole.Text=MouseGrid.Text="";
        Coordinates.ToolTip=value;
    }
    void ShowPosition(Geo at,string height,string source)
    {
        MousePrecise.Visibility=MouseWhole.Visibility=Visibility.Visible;
        MouseInfo.Text=$"{at}    /    {height}";
        MousePrecise.Text=Nav.Dms(at,true);
        MouseWhole.Text=Nav.Dms(at,false);
        MouseGrid.Text=$"MGRS   {Nav.Grid(at)}   /   {source.Split('·')[0].Trim()}";
        Coordinates.ToolTip=$"{Nav.Coordinates(at)}\n{height}   ·   {source}";
    }
    void ShellNotice(string message, bool warn)
    {
        Status.Text = message; Status.ToolTip = message;
        Status.Foreground = B(warn ? "#FFE0A7" : Paper);
        StatusPanel.Background = B(warn ? "#F2844317" : "#DE10223A");
        StatusPanel.Visibility = Visibility.Visible;
        StatusPanel.Margin = new(0, 0, 0, Map.Tool == "剖面" ? 202 : 10);
        toast.Stop();
        if (warn || Map.Tool == "选择") toast.Start();
    }
}
