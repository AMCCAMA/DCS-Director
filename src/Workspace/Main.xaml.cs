using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

public partial class Main : Window
{
    internal Project doc = Files.Demo();
    internal Flight focus = null!;
    readonly Server server;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(60) };
    readonly MapNavigation navigation;
    readonly GroupRoster groupRoster;
    readonly RoutePlayback playback;
    readonly Stack<(string id, string json, int index)> undo = [], redo = [];
    bool busy, live, dirty, updating;
    int index;
    string lastSession = "", liveId = "";
    View? projectView, serverView;
    public Main():this(new Server()){}
    internal Main(Server host)
    {
        server = host;
        InitializeComponent();
        Icon = ApplicationArtwork.Icon;
        BrandImage.Source = ApplicationArtwork.Header;
        if (BrandImage.Source is null) BrandButton.Content = new TextBlock { Text = "ⓘ", FontSize = 24, Width = 38, TextAlignment = TextAlignment.Center };
        navigation = new(Map);
        InitInstruments();
        InitShell();
        BindMapInteraction();
        groupRoster = new(Groups, Find, Sides, Kinds);
        playback = new(Timeline, Rate, Play);
        BindMissionControls();
        BindMapLayers();
        BindMapLocations();
        BindViewCommands();
        BindProjectCommands();
        BindWindowLifetime();
    }

    void BindMapInteraction()
    {
        Map.Server = server;
        Map.Info = s => MapInfo.Text = s;
        Map.PreloadStatus = s =>
        {
            PreloadInfo.Text = s;
            PreloadInfo.Visibility = s.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        };
        Map.Error = s => Say(s, true);
        Map.CursorInfo = CursorReadout;
        Map.CursorPosition = ShowPosition;
        Map.EditPin = EditDraftPin;
        Map.Chosen = (flight, waypoint) =>
        {
            bool drag = Map.Tool == "拖动";
            Select(flight, waypoint, false);
            if (drag) SetTool("拖动");
        };
        Map.Clicked = MapClick;
        Map.Picked = g => SelectLive(g, false);
    }

    void BindMissionControls()
    {
        groupRoster.FiltersChanged += Populate;
        groupRoster.RoutesChanged += () => { UpdateRoutes(); Populate(); };
        groupRoster.FlightSelected += (flight, fit) =>
        {
            if (!updating) Select(flight, 0, fit);
        };
        groupRoster.LiveSelected += id =>
        {
            if (!updating && server.Current?.Groups.GetValueOrDefault(id) is { } current) SelectLive(current, true);
        };
        playback.TimeChanged += time =>
        {
            if (updating || live) return;
            Map.Time = time; Map.Overlay(); ShowTime();
        };
        FlightMember.SelectionChanged+=(_,_)=>{
            if (updating || live || FlightMember.SelectedItem is not Unit member) return;
            MissionHeading(focus,member);
            if(briefingPage)Editor();
            if (member.Location is { } pos) Map.LocateAt(new(pos,4200));
        };
    }

    RangeStyleEditor rangeStyleEditor=null!;
    void BindMapLayers()
    {
        StyleLabels(0);
        Styles.SelectionChanged += (_, _) => navigation.SetStyle(Styles.SelectedIndex,!updating);
        InitTargetDisplay();
        RangeSelection.Click+=(_,_)=>{
            if(RangeSelection.IsChecked==true){RangeCheck.IsChecked=true;SetTool("选择");}
            ApplyRangeFilters();
        };
        foreach(var c in new[]{RangeCheck,ThreatRed,ThreatBlue,RangeDraft,RangeAir,RangeHelo,RangeShip,RangeSam,RangeGround})
            c.Click+=(_,_)=>ApplyRangeFilters();
        foreach(var c in new[]{ShowMissiles,ShowRockets,ShowBombs})
            c.Click+=(_,_)=>Map.FilterWeapons(ShowMissiles.IsChecked==true,ShowRockets.IsChecked==true,ShowBombs.IsChecked==true);
        void Trails()
        {
            Map.TrailSeconds=TrailCheck.IsChecked==true && TrailDuration.SelectedItem is ComboBoxItem {Tag:string seconds} ? int.Parse(seconds) : 0;
            Map.TrailSelectedOnly=TrailSelected.IsChecked==true;
            Map.Overlay();
        }
        TrailCheck.Click+=(_,_)=>Trails();
        TrailDuration.SelectionChanged+=(_,_)=>Trails();
        TrailSelected.Click+=(_,_)=>Trails();
        HealthCheck.Click+=(_,_)=>{Map.ShowHealth=HealthCheck.IsChecked==true;Map.Overlay();UpdateTelemetry();};
        NameCheck.Click += (_, _) => { Map.Names = NameCheck.IsChecked == true; Map.Overlay(); };
        RoadCheck.Click += (_, _) => navigation.SetTerrain(roads:RoadCheck.IsChecked==true);
        HouseCheck.Click += (_, _) => navigation.SetTerrain(buildings:HouseCheck.IsChecked==true);
        InitGraphics();
        rangeStyleEditor=new(RangeStyle,
            SceneSettings.SavePreferences?Path.Combine(DirectorInfo.Local,"range-colors.json"):null,
            style=>
            {
                Map.SetVisibility(new(style.Ground,style.Source,style.Target,style.HeightSlice));
                Map.StyleRanges(B(style.Red).Color,B(style.Blue).Color,style.Alpha);
                Map.StyleShadow(style.ShowShadow,B(style.Shadow).Color,style.ShadowAlpha);
            },message=>Say(message,true));
        Detail.Click += (_, _) => navigation.SetTerrain(detail:Detail.IsChecked==true);
        Spots.Click += (_, _) => { Map.ShowSpots = Spots.IsChecked == true; Map.Overlay(); };
        ProfileBtn.Click += (_, _) => SetTool(Map.Tool == "剖面" ? "选择" : "剖面");
    }

    void BindMapLocations()
    {
        TownSearch.TextChanged += (_, _) => FindNames();
        TownSearch.KeyDown += (_, e) => { if (e.Key == Key.Enter) Locate(); };
        FindTown.Click += (_, _) => Locate();
        ShowCity.Click += (_, _) =>
        {
            if (!navigation.HasCities)return;
            SetTool("选择"); HouseCheck.IsChecked = true;
            navigation.ShowCity();
            Say(Ui.T("城区近景 · 再点“看城区”切换位置，悬停查看 DCS 模型名称，点“适配”回到任务。"));
        };
        LocateField.Click += (_, _) =>
        {
            if (Airports.SelectedItem is not Airfield field) return;
            SetTool("选择"); Map.Target = null;
            Map.LocateAt(field.Fit());
            Say($"{field}　" + string.Join("　", field.Runways.Select(r => Ui.F($"跑道 {r.EndA}/{r.EndB}　{r.Length:0} × {r.Width:0} m"))));
        };
        ShowWater.Click += (_, _) =>
        {
            if (!navigation.HasWater)return;
            if (Map.Atlas?.Ground == null) { Say(Ui.T("未读到本机 DCS 地表，请先在“设置 → 目录与主机插件”中选择安装了当前战区的游戏目录。"), true); return; }
            SetTool("选择");
            var (number,total)=navigation.ShowWater();
            Say(Ui.F($"水系 {number} / {total}　再次点“看水系”切换，点“适配”返回任务范围。"));
        };
        Landscape.Click += (_, _) => ShowLandscape();
        SkyLandscape.Click += (_, _) => ShowLandscape();
        Explore.Click += (_, _) =>
        {
            if (Map.Atlas?.Region != "Caucasus") return;
            SetTool("选择");
            ZScale.Visibility = Visibility.Visible; Accent(DepthBtn, true); Accent(FlatBtn, false);
            navigation.Explore();
            Say(Ui.T("高加索 · 点击“山谷”切换三个视角，点击“适配”回到原航线"));
        };
    }

    void BindViewCommands()
    {
        Map.Sampling = active => Dense.Content = active ? Ui.T("停止精采") : Ui.T("精采本区");
        Map.SurveyStatus = message => Say(message);
        Dense.Click += (_, _) => Map.ToggleSurvey();
        Sample.Click += (_, _) => Map.Schedule(0, true);
        FlatBtn.MouseEnter += (_, _) => Map.PrimeSwitch(false);
        DepthBtn.MouseEnter += (_, _) => Map.PrimeSwitch(true);
        FlatBtn.GotKeyboardFocus += (_, _) => Map.PrimeSwitch(false);
        DepthBtn.GotKeyboardFocus += (_, _) => Map.PrimeSwitch(true);
        FlatBtn.Click += (_, _) => Depth(false); DepthBtn.Click += (_, _) => Depth(true);
        Plus.Click += (_, _) => Zoom(.65); Minus.Click += (_, _) => Zoom(1 / .65);
        ZScale.Click += (_, _) =>
        {
            navigation.CycleHeight(); ZScale.Content = Map.Vertical + "×";
            Say(Ui.F($"三维高程倍率 {Map.Vertical}× · 读数和导出仍使用原始高度"));
        };
        North.Click += (_, _) => navigation.North();
        Fit.Click += (_, _) => FitTo(); FrameBtn.Click += (_, _) => FitTo();
    }

    void BindProjectCommands()
    {
        Just.Click += (_, _) => { foreach (var g in doc.Mission.Groups) g.Selected = g == focus; Populate(); UpdateRoutes(); FitTo(); };
        NewGroup.Click += (_, _) =>
        {
            var p = Map.Area.Center;
            var g = new Flight { UseMapTint=true, Name = Ui.T("自建航线 ") + (doc.Mission.Groups.Count + 1), Color = Files.Colors[doc.Mission.Groups.Count % Files.Colors.Length], Points = [new(p.Lat, p.Lon, Ui.T("起点"), 2500, 100)] };
            doc.Mission.Groups.Add(g); dirty = true; ResetFilters(); Select(g, 0, false); SetTool("加点");
        };
        OpenBtn.Click += async (_, _) =>
        {
            var d = new OpenFileDialog { Filter = Ui.T("DCS 任务或膝板工程|*.miz;*.knee.json;*.json") };
            if (d.ShowDialog(this) == true) await Import(d.FileName);
        };
        SaveBtn.Click += (_, _) => Save();
        PrintBtn.Click += (_, _) =>
        {
            if (Map.Atlas == null || busy) return;
            if(!doc.Mission.Groups.Any(g=>g.BriefTarget)){Say(Ui.T("没有可出图的飞行编组。"),true);return;}
            var sourceHash=doc.Mission.SourceHash;
            var units=JsonSerializer.Serialize(doc.Mission.Print);
            new Preview(this, Map.Atlas, Map.Routes, focus, doc.Mission, Map.Mode, Map.Names, Map.Buildings, Map.ShowStatic).ShowDialog();
            if(sourceHash!=doc.Mission.SourceHash)dirty=true;
            if(units!=JsonSerializer.Serialize(doc.Mission.Print)){dirty=true;syncSheetUnits?.Invoke();ShowTime();UpdateOptics();Map.Overlay();}
        };
        Drop += async (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] p && p.Length > 0) await Import(p[0]); };
    }

    void BindWindowLifetime()
    {
        KneeTab.Click += async (_, _) => { ModeFly.Visibility=Visibility.Collapsed; await Switch(false); };
        ServerTab.Click += async (_, _) => { ModeFly.Visibility=Visibility.Collapsed; await Switch(true); };
        ConnectBtn.Click += (_, _) => Connect();
        SettingsBtn.Click += (_, _) => Settings();
        MapFolderPrompt.Click += (_, _) => Folders();
        timer.Tick += (_, _) => Tick();
        PreviewKeyDown += OnShortcut;
        Closing += (_, e) => { if (!Clean()) e.Cancel = true; };
        TheatreSkip.Click+=(_,_)=>theatreLoad?.Cancel();
        Closed += (_, _) => { theatreLoad?.Cancel();timer.Stop(); Map.Cancel(); server.Dispose(); };
    }

    void OnShortcut(object sender, KeyEventArgs e)
    {
        if(theatreLoad!=null)
        {
            if(e.Key==Key.Escape || TheatreSkip.IsKeyboardFocused && e.Key is Key.Enter or Key.Space)
                theatreLoad.Cancel();
            if(e.Key!=Key.System)e.Handled=true;
            return;
        }
        if (e.Key == Key.Escape)
        {
            if(rangeStyleEditor.ClosePalette()){e.Handled=true;return;}
            if(Map.CancelWaypointDrag()){e.Handled=true;return;}
            if (SkyMenu.IsVisible) SkyMenu.Visibility=Visibility.Collapsed;
            else if (ModeFly.IsVisible) ModeFly.Visibility=Visibility.Collapsed;
            else if (LayersPanel.IsVisible) HideLayers();
            else if(Map.Tool=="预设航路"){SetTool("选择");LiveEditor();}
            else if(Map.Tool is "取点" or "收件组群" or "激光地点" or "激光目标" or "消息地点" or "消息单位" or "特效地点") SetTool("选择");
            else { Map.ClearWeaponSelection(); SetTool("选择"); Map.Draft.Clear(); DraftLabel(); Map.Overlay(); }
            return;
        }
        if (Keyboard.FocusedElement is TextBox) return;
        if (e.Key == Key.Space && !live) { playback.Toggle(); e.Handled = true; }
        if (Keyboard.Modifiers != ModifierKeys.Control || live) return;
        if (e.Key == Key.Z) Undo(false); if (e.Key == Key.Y) Undo(true); if (e.Key == Key.S) Save();
    }
    bool Clean() => !dirty || MessageBox.Show(this, Ui.T("有未保存的膝板修改，确定放弃这些修改？"), App.DisplayName, MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes;
    public void Say(string text, bool warn = false) => ShellNotice(text,warn);
    internal async Task Start(string? path)
    {
        if (!File.Exists(path)) path = null;
        if (path == null) await LoadProject(Files.Demo());
        else
        {
            try { busy=true;var data = await Task.Run(() => Files.Open(path)); await LoadProject(data,true); }
            catch (Exception ex) { await LoadProject(Files.Demo()); Say(Ui.T("导入失败 · ") + ex.Message, true); }
            finally {busy=false;}
        }
        timer.Start();
    }
    internal async Task Region(string name)=>BindRegion(await navigation.Atlases.Load(name));

    void BindRegion(Atlas atlas)
    {
        navigation.Attach(atlas,RoadCheck.IsChecked==true);
        TownSearch.Clear(); FindNames();
        var p = atlas.Places;
        RegionLabels(atlas);
        Explore.Visibility = atlas.Region == "Caucasus" ? Visibility.Visible : Visibility.Collapsed;
        UpdateLandscape();
        ShowCity.Visibility = navigation.HasCities ? Visibility.Visible : Visibility.Collapsed;
        AirPanel.Visibility = p.Airports.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Airports.ItemsSource = p.Airports;
        Airports.SelectedItem = p.Airports.FirstOrDefault(f => f.Original is "Batumi" or "Damascus" or "Dubai Intl" or "Andersen AFB") ?? p.Airports.FirstOrDefault();
        ShowWater.Visibility = navigation.HasWater ? Visibility.Visible : Visibility.Collapsed;
        HeaderState();
    }
    void FindNames()
    {
        if (Map.Atlas == null) return;
        var q = TownSearch.Text.Trim();
        var a = Map.Atlas.Places.Towns.Where(t => t.Contains(q)).OrderByDescending(t => t.Name.Equals(q, StringComparison.OrdinalIgnoreCase) || t.Original.Equals(q, StringComparison.OrdinalIgnoreCase)).ThenByDescending(t => t.Matched).ToList();
        Towns.ItemsSource = a; Towns.SelectedIndex = a.Count > 0 ? 0 : -1;
    }
    internal void Locate()
    {
        if (Towns.SelectedItem is not Town t) { Say(Ui.T("没有找到地名"), true); return; }
        Map.LocateAt(new(t.At, 3200)); Map.Target = t;
        if(live)ShowPosition(t.At,Ui.T("城镇中心"),t.DisplayName);
        Say(live?t.ToString():$"{t}   {t.At}");
    }
    async Task Import(string path)
    {
        if (busy || !Clean()) return;
        busy = true; Say(Ui.T("正在解析任务数据…"));
        try
        {
            var data = await Task.Run(() => Files.Open(path));
            await LoadProject(data,true);
        }
        catch (Exception ex) { Say(Ui.T("导入失败 · ") + ex.Message, true); }
        finally { busy = false; }
    }
    internal async Task LoadProject(Project data,bool preload=false)
    {
        await Region(data.Mission.Theatre);
        using var owner=new CancellationTokenSource();
        bool prepare=preload && Map.Atlas?.Ground!=null;
        try
        {
            if(prepare)await PrepareTheatre(owner);
            ShowProject(data);
            if(prepare && !owner.IsCancellationRequested && Map.Atlas?.Ground?.Preloaded==true && Map.Mode!="sat")
            {
                TheatreStage.Text=Ui.T("正在准备任务区域、相邻缩放层和光照…");
                TheatreProgress.IsIndeterminate=true;
                await Map.WaitForMissionView(owner.Token);
                Map.DescribeMap();
            }
        }
        finally
        {
            if(theatreLoad==owner){theatreLoad=null;TheatreLoading.Visibility=Visibility.Collapsed;}
        }
        if(prepare && !owner.IsCancellationRequested && Map.Atlas?.Ground?.Preloaded==false)
            Say(Ui.T("全战区地表预读未完成，已切换为分区加载。"),true);
    }
    void ShowProject(Project data)
    {
        Map.ClearRangePick();
        artPage=briefingPage=false; navigation.Restore(data); doc = data; dirty = false; undo.Clear(); redo.Clear();
        focus = doc.Mission.Groups.FirstOrDefault(g => g.Id == data.Focus) ?? doc.Mission.Groups.First();
        index=0;
        var selected=data.Selected.ToHashSet(StringComparer.Ordinal);
        foreach(var g in doc.Mission.Groups)g.Selected=selected.Contains(g.Id);
        focus.Selected = true;
        live = false; Map.Live = false; Map.Active = focus; Map.FocusIndex = 0; Map.Draft.Clear();
        updating=true;
        try
        {
            Styles.SelectedIndex=MapNavigation.StyleIndex(data.Style);
            NameCheck.IsChecked=Map.Names;
            HouseCheck.IsChecked=Map.Buildings;
            StaticCheck.IsChecked=Map.ShowStatic;
        }
        finally { updating=false; }
        ResetFilters(); Tabs(); UpdateRoutes(); Populate(); Editor(); FitTo();
        Say(Ui.T("左键平移 · 按住中键拖动旋转和俯仰 · 滚轮缩放 · 2D / 3D 可选「拖动」调整航点   |   可直接拖入 .miz 或 .knee.json"));
    }
    internal Project SnapshotProject()=>navigation.Capture(doc.Mission,focus.Id);
    void Save()
    {
        var d = new SaveFileDialog { Filter = Ui.T("膝板工程|*.knee.json"), FileName = Ui.T("航线.knee.json") };
        if (d.ShowDialog(this) != true) return;
        try
        {
            if (!d.FileName.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) throw new IOException(Ui.T("请选择 .knee.json 文件"));
            File.WriteAllBytes(d.FileName, JsonSerializer.SerializeToUtf8Bytes(SnapshotProject(), Files.Json)); dirty = false; Say(Ui.T("已保存 ") + d.FileName);
        }
        catch (Exception ex) { Say(ex.Message, true); }
    }
    void ResetFilters() => groupRoster.ResetFilters();
    void Populate()
    {
        if (updating || focus == null) return;
        var summary = live
            ? groupRoster.ShowLive(server.Current, liveId, Map.Types)
            : groupRoster.ShowMission(doc.Mission, focus);
        TitleLabel.ToolTip = TitleLabel.Text = summary.Title;
        Counts.Text = summary.Counts;
        EmptyRoster.Visibility = Vis(Groups.Items.Count == 0);
    }
    void Select(Flight g, int i, bool fit)
    {
        if(g!=focus || !fit)artPage=false;
        Map.ClearRangePick();
        focus = g; index = i; Map.FocusIndex = i; Map.Active = g;
        layout.SelectGroup();
        ShowInspector();
        if (!g.Selected) { foreach (var f in doc.Mission.Groups) f.Selected = false; g.Selected = true; }
        SetTool("选择"); UpdateRoutes(); Populate(); Editor();
        if (fit) FitTo();
    }
    void UpdateRoutes()
    {
        Map.Routes = doc.Mission.Groups.Where(g => g.Selected).ToList();
        playback.Reset(Map.Routes);
        Map.Time = null;
        ShowTime();
        Map.Overlay();
    }
    void ShowTime()
    {
        Clock.Text = doc.Mission.ClockAt(playback.Time, true);
        if (!live) SessionTime.Text = Clock.Text;
    }
    void Tick()
    {
        if (!live) playback.Tick();
        if (server.Connected && server.Poll() && live) SyncLive();
        WatchHosts();
        RemoteTick();
        if (server.Connected && (live || server.Sharing != null)) Map.SetWeapons(server.ReadWeapons());
        Map.UpdateRangeProbe(RangeHover);
        ServerInfo.Text = (server.Sharing is { } room ? Ui.F($"共享中 {room.Count}") : server.HostLabel)+"  ·  "+server.Status;
        ServerInfo.ToolTip=server.Current is { Performance.Length:>0 } metrics ? metrics.Performance+"\n"+Server.StatsPath:null;
        if(live&&server.Current is {} s) { SessionTime.Text=Nav.Time(s.Seconds);SessionLabel.Text=s.Paused?Ui.T("暂停"):Ui.T("在线");StatusDot.Fill=B(s.Paused?"#E29529":"#12B98C"); }
    }
    void FitTo()
    {
        if(!navigation.Fit(live,server.Current,focus))Say(Ui.T("当前筛选下没有可定位的目标"));
    }
    void Zoom(double factor) => Map.ZoomBy(factor);
    internal void Depth(bool on)
    {
        ZScale.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        Accent(FlatBtn, !on); Accent(DepthBtn, on);
        if (on && Map.Mode == "grid") Say(Ui.T("UTM 格网显示在 2D 和膝板地图上"));
        navigation.SetProjection(on);
    }
    void Tabs()
    {
        static Visibility V(bool on) => on ? Visibility.Visible : Visibility.Collapsed;
        Accent(KneeTab, !live); Accent(ServerTab, live); Accent(DepthBtn, Map.Depth); Accent(FlatBtn, !Map.Depth);
        Just.Visibility = NewGroup.Visibility = Playback.Visibility = PrintBtn.Visibility = SaveBtn.Visibility = V(!live);
        if(!live)OnlineNames.Visibility=Visibility.Collapsed;
        ServerInfo.Visibility = ConnectBtn.Visibility = WeaponOptions.Visibility = V(live);
        RefreshHostButton();
        CursorReadout(Ui.T("地图坐标  ·  MGRS  ·  海拔")); MouseGrid.Text=Ui.T("移动鼠标查看坐标与高程"); ShowInspector(); HeaderState();SetTool("选择");
    }
    void SetTool(string s)
    {
        if(s!="选择") Map.ClearWeaponSelection();
        Map.ReplacePin=-1;
        if(pickRoute!=null)pickRoute.Content=s=="取点"?Ui.T("结束取点"):Ui.T("取点");
        InstrumentMode(s);
        Accent(PanBtn,s=="选择");
        UpdateEditTools();
        if(s!="选择")LayersPanel.Visibility=Visibility.Collapsed;
        PaneLayout();
        Map.Section.Clear(); Map.Overlay(); Accent(ProfileBtn, s == "剖面");
        if (Map.Measuring) { Say(Ui.T("测距 · 1 号点 → 目标。Shift 点击只取地面，专服单位自动跟踪，Esc 退出。")); return; }
        if (s == "剖面") { Say(Ui.T("剖面 · 点选起点和终点，移动到曲线上查看距离和高程。Esc 退出。")); return; }
        if (live && LiveToolHint(s) is { } tip) { Say(tip); return; }
        Say(s switch { "拖动"=>Ui.T("拖动航点编号实时调整位置，松开确认。Esc 取消，空白区域可平移。"),"选择支援"=>Ui.T("点击加油机或预警机图标，点选后自动返回简报。Esc 取消。"),"取点" => Ui.T("连续点击地图添加航点，点击编号修改或删除。再点结束取点即可保留草稿。"), "选择" => Ui.T("左键平移  ·  中键拖动旋转和俯仰  ·  滚轮缩放  ·  2D / 3D 可选「拖动」调整航点"), "加点" => Ui.T("单击地图连续追加航点，Esc 结束"), "标注" => Ui.T("单击地图添加标注，Esc 结束"), _ => Ui.T("单击地图取点，核对后再发送 · Esc 取消") });
    }
    void Settings() => ShowSettings(false);
    void Folders() => ShowSettings(true);
    StackPanel FolderSettings(Window w)
    {
        var p = new StackPanel { Margin = new(18,0,18,4) };
        p.Children.Add(Heading(Ui.T("DCS 游戏根目录 · 读取地图和中文语言包")));
        var game = new TextBox { Text = Gazetteer.Roots().FirstOrDefault() ?? "", IsReadOnly = true, TextWrapping=TextWrapping.Wrap };
        p.Children.Add(Beside(game,IconBtn(Ui.T("选择文件夹"),"\uE8B7",() =>
        {
            var dialog = new OpenFolderDialog { InitialDirectory = game.Text };
            if (dialog.ShowDialog(w) != true) return;
            try
            {
                Gazetteer.Configure(dialog.FolderName);
                game.Text=dialog.FolderName;
                navigation.Atlases.Clear();
                _ = Reload();
            }
            catch (Exception ex) { MessageBox.Show(w, ex.Message); }
        })));
        p.Children.Add(Rule(7));
        var locked = server.Connected || sending;
        var title = Heading(Ui.T("主机类型"));
        Action? refreshHost = null;
        var mode = HostSwitch(w, () => refreshHost?.Invoke());
        var auto = AutomaticHostSwitch(() => refreshHost?.Invoke());
        p.Children.Add(Beside(title, auto));
        title.ToolTip = locked ? Ui.T("断开连接并结束当前操作后可切换") : Ui.T("两种主机分别记住配置目录");
        var profile = new TextBox { Name="HostPath", IsReadOnly=true, TextWrapping=TextWrapping.Wrap };
        var choices = new ComboBox { Name="HostProfiles", ItemTemplate=(DataTemplate)FindResource("HostDirectory") };
        var install = IconBtn(Ui.T("安装 / 检查主机插件"),"\uE896", () =>
        {
            try
            {
                var note=server.Install();
                var next=server.Dedicated ? Ui.T("启动专服") : Ui.T("在客户端创建多人服务器");
                MessageBox.Show(w,Ui.F($"{server.HostLabel} 插件就绪。{next}并运行任务后，回到导演控制台连接。\n")+note);
            }
            catch(Exception ex) { MessageBox.Show(w,ex.Message); }
        },true);
        bool refreshing=false;
        var browse = IconBtn(Ui.T("选择文件夹"),"\uE8B7",() => ChangeDirectory(null));
        choices.IsEnabled=browse.IsEnabled=install.IsEnabled=!locked;
        void Reflect()
        {
            refreshing=true;
            try
            {
                auto.IsChecked = automaticHost;
                mode.Value = server.Dedicated ? 0 : 1;
                System.Windows.Automation.AutomationProperties.SetItemStatus(mode, server.HostLabel);
                var paths=runningHosts.Where(h => h.Dedicated == server.Dedicated).Select(h => h.Profile)
                    .Concat(server.Profiles(server.Dedicated)).Prepend(server.Profile)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                profile.Text=server.Profile;
                profile.ToolTip=choices.ToolTip=install.ToolTip=server.Profile;
                choices.ItemsSource=paths;
                choices.SelectedIndex=0;
                choices.Visibility=paths.Length>1 ? Visibility.Visible : Visibility.Collapsed;
                profile.Visibility=paths.Length>1 ? Visibility.Collapsed : Visibility.Visible;
            }
            finally { refreshing=false; }
        }
        void ChangeDirectory(string? path)
        {
            try { SelectHost(server.Dedicated,w,browse:path==null,path:path); }
            catch(Exception ex) { MessageBox.Show(w,ex.Message); }
            Reflect();
        }
        choices.SelectionChanged+=(_,_) =>
        {
            if (!refreshing && choices.SelectedItem is string path && path!=server.Profile) ChangeDirectory(path);
        };
        refreshHost = Reflect;
        p.Children.Add(mode);
        p.Loaded += async (_, _) =>
        {
            if (!locked && automaticHost)
            {
                await DetectHosts();
                if (p.IsLoaded) Reflect();
            }
        };
        p.Children.Add(Heading(Ui.T("主机配置目录 · Saved Games")));
        var pathsPanel=new Grid();
        pathsPanel.Children.Add(profile);
        pathsPanel.Children.Add(choices);
        p.Children.Add(Beside(pathsPanel,browse));
        p.Children.Add(Rule(7));
        p.Children.Add(install);
        p.Children.Add(Tip(Ui.T("安装前请关闭 DCS。插件仅写入所选目录的 Scripts，已识别的旧版会自动备份。")));
        Reflect();
        return p;
    }
    async Task Reload() { try { await Region(Map.Atlas!.Region); Map.Schedule(); } catch (Exception e) { Say(e.Message, true); } }
}
