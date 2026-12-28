namespace Director;

public partial class Main
{
    void StyleLabels(int style)
    {
        Styles.ItemsSource = new[] { Ui.T("地形晕渲"), Ui.T("等高线"), Ui.T("UTM 格网"), Ui.T("卫星影像") }; Styles.SelectedIndex = style;
    }

    void RegionLabels(Atlas atlas)
    {
        var p = atlas.Places;
        MapFolderPrompt.Visibility = Vis(atlas.Ground == null && Gazetteer.Maps.Contains(atlas.Region));
        MapFolderMessage.Text = Ui.F($"未读取 {atlas.Region} 地表 · 选择 DCS 安装目录");
        TownCount.Text = p.LanguageFile == "" ? Ui.T("未找到 DCS 中文词库 · 显示原名") : Ui.F($"DCS 中文 {p.Translated:N0} / {p.Towns.Count:N0}  ·  支持中英文");
        if (p.NamesFile == "") TownCount.Text = Ui.T("未找到本机 DCS 地名资料");
        TownCount.ToolTip = p.NamesFile + "\n" + p.LanguageFile;
        Badge.Text = $"{atlas.Region}   /   {App.DisplayName}  {DirectorInfo.DisplayVersion}";
    }

    void SwitchLanguage(bool english)
    {
        if (english == Ui.English || busy || updating || focus == null) return;
        var draft = live ? null : captureEdits?.Invoke();
        var scroll = DetailsScroll.VerticalOffset;
        string? error = null;
        try { Ui.SetLanguage(english); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { error = e.Message; }
        Title = Wordmark.Text = App.DisplayName;
        RosterHint.Text = live ? Ui.T("搜索玩家、编组、单位或型号") : Ui.T("搜索编组、单位、型号");
        playback.RefreshLanguage();
        MaxBtn.ToolTip = WindowState == WindowState.Maximized ? Ui.T("还原") : Ui.T("最大化");
        updating = true;
        try
        {
            groupRoster.RefreshLanguage();
            StyleLabels(Styles.SelectedIndex);
            SceneQuality.ItemsSource = grades.Select(x => Ui.T("3D 画质  ·  ") + x.Label).ToArray();
            SceneQuality.SelectedIndex = GradeIndex;
            if (Map.Atlas is { } atlas) RegionLabels(atlas);
            Airports.Items.Refresh();
            Towns.Items.Refresh();
        }
        finally { updating = false; }
        rangeStyleEditor?.Refresh();
        Dense.Content = Map.SamplingArea ? Ui.T("停止精采") : Ui.T("精采本区");
        Map.DescribeMap();
        Map.DescribeFinish();
        BuildLights();
        UpdateLandscape();
        lastOptics = null;
        UpdateOptics();
        HeaderState();
        Populate();
        if (live)
        {
            LiveLabels();
            LiveEditor();
        }
        else Editor(draft);
        DetailsScroll.ScrollToVerticalOffset(scroll);
        if (Map.Measuring)
        {
            InstrumentTitle.Text = Ui.T("测距   /   真方位");
            RefreshMeasures();
        }
        else if (InstrumentBox.IsVisible && Airports.SelectedItem is Airfield field) ShowAirport(field);
        CursorReadout(Ui.T("地图坐标  ·  MGRS  ·  海拔"));
        MouseGrid.Text = Ui.T("移动鼠标查看坐标与高程");
        StatusPanel.Visibility = Visibility.Collapsed;
        Map.Redraw();
        if (error != null) Say(Ui.T("语言偏好未保存 · ") + error, true);
    }
}
