using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

public partial class Main
{
    UnitCatalog? catalog;
    string catalogSession = "", catalogError = "";
    int panel;
    bool sending, ownOnly = true;
    Nation? nation;
    UnitType? selectedType;
    string kind = "air", search = "", quantity = "1", inputAlt = "4572", inputSpeed = "540", inputFuel = "0", heading = "0", move = "off", role = "idle";
    string orderSpeed = "35", orderAlt = "4572", orderRole = "auto", orderMove = "off";
    bool relative, orderAgl;
    Dictionary<int, Store> stores = [];
    List<OrderTarget> targets = [], orderTargets = [], blastTargets = [];
    DraftUnit? selectedDraft;
    Deployment? ActiveDraft => Map.Previews.FirstOrDefault(p => p.Members.Contains(selectedDraft!));
    readonly List<Deployment> pendingGroups = [];
    readonly string[] Roles = ["idle", "auto", "target", "orbit"];
    readonly string[] Moves = ["off", "road", "rank", "diamond", "cone"];
    static string ModeName(string key) => key switch
    {
        "auto" => Ui.T("自主攻击"),
        "cap"=>Ui.T("空中巡逻 · CAP"),"cas"=>Ui.T("近距空中支援 · CAS"),"sead"=>Ui.T("压制防空 · SEAD"),"antiship"=>Ui.T("反舰打击"),
        "intercept"=>Ui.T("允许拦截空中武器"),"airhold"=>Ui.T("关闭武器拦截"),
        "circle"=>Ui.T("圆形 · 自动半径"),"radius"=>Ui.T("圆形 · 指定半径"),"race"=>Ui.T("跑道形"),"anchor"=>Ui.T("锚定盘旋"),
        "support" => Ui.T("支援值班 / 盘旋"),
        "awacs" => Ui.T("提供预警服务"),
        "tanker" => Ui.T("提供加油服务"),
        "target" => Ui.T("攻击指定目标"),
        "orbit" => Ui.T("盘旋"),
        "idle" => Ui.T("普通 / 待命"),
        "off" => Ui.T("越野"),
        "road" => Ui.T("沿公路"),
        "rank" => Ui.T("横队"),
        "diamond" => Ui.T("菱形队"),
        "cone" => Ui.T("楔形队"),
        "air" => Ui.T("固定翼"),
        "helo" => Ui.T("直升机"),
        "ground" => Ui.T("地面"),
        "ship" => Ui.T("舰船"),
        "route" => Ui.T("航路"),
        _ => key
    };
    static string? LiveToolHint(string tool) => tool switch
    {
        "放置" => Ui.T("单击地图立即生成编组 · Esc 取消"),
        "预设航路" => Ui.T("依次点击地图添加飞行航点，按 Esc 结束 · 每组独立保存"),
        "预放置" => Ui.T("单击地图添加预放置单位 · 拖动虚线图标可调整位置 · Esc 停止添加"),
        "激光地点" or "消息地点" or "特效地点" => Ui.T("点击地图指定地点 · Esc 取消"),
        "消息单位" => Ui.T("点击单位或任务建筑，附加其坐标和海拔 · Esc 取消"),
        "收件组群" => Ui.T("点击收件编组中的任一成员 · Esc 取消"),
        "激光目标" => Ui.T("点击要持续照射的单位或任务建筑 · Esc 取消"),
        "挑选单位" => Ui.T("点击敌方单位图标加入队列 · 可连续添加 · Esc 结束"),
        "挑选编组" => Ui.T("点击任一敌方成员，将整组加入队列 · Esc 结束"),
        "爆炸目标" => Ui.T("点击单位图标加入爆炸列表 · 确认前不会触发 · Esc 结束"),
        _ => null
    };
    void ResetCommandPanel()
    {
        ResetDirectorTools();
        catalogSession = catalogError = ""; catalog = null; nation = null; selectedType = null; stores.Clear();
        Map.Types = null; Map.Previews.Clear(); Map.DraftSelection = selectedDraft = null;
        targets = []; orderTargets = []; blastTargets = []; Map.TargetQueue = []; pendingGroups.Clear();
        Map.UnitHit = PickTarget; Map.OnDraft = SelectDraft;
        panel = commandPage = effectColor = 0; role = "idle"; orderRole = "auto"; search = ""; kind = "air";
    }
    async Task LoadCatalog(string session)
    {
        catalogSession = session; catalogError = "";
        try
        {
            var loaded = await server.Catalog(session);
            if (server.Current?.Session != session || catalogSession != session) return;
            catalog = loaded; Map.Types = loaded.ByType;
            if(Map.Current is {} active && commandPage!=1)SelectOrders(active);
            nation = loaded.Nations.FirstOrDefault(c => c.Id == 2 && c.Side == "blue") ?? loaded.Nations.FirstOrDefault(c => c.Side == "blue") ?? loaded.Nations.First();
            SetModel(Models().FirstOrDefault());
        }
        catch (Exception ex) { if (server.Current?.Session == session) catalogError = ex.Message; }
        if (live && server.Current?.Session == session) { LiveEditor(); Map.Overlay(); }
    }
    IEnumerable<UnitType> Models()
    {
        if (catalog == null || nation == null) return [];
        return catalog.Units.Values.Where(t => t.Kind == kind && (!ownOnly || t.Countries.Contains(nation.Id)) &&
            (search.Trim() == "" || ($"{t.Name} {t.Model} {t.Attributes}").Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)))
            .OrderBy(t => t.Name);
    }
    void SetModel(UnitType? model)
    {
        if (selectedType == model) return;
        selectedType = model; stores = [];
        crew = CrewSettings.Default(model);
        if(model==null || !PlacementRoles(model).Contains(role))role="idle";
        if (model?.Service is "tanker" or "awacs") role=server.Current?.Operations==true?model.Service:"support";
        if (model?.Flying == true && (!int.TryParse(quantity, out int requested) || requested > 4)) quantity = "1";
        inputFuel = "0"; inputSpeed = kind=="ground" ? "0" : DefaultSpeed(kind); relative = kind == "helo"; inputAlt = relative ? "152.4" : "4572";
        if (kind is "ship" or "ground" && role == "orbit") role = "idle";
    }
    static string DefaultSpeed(string category) => category switch { "air" => "540", "helo" => "155", "ship" => "25", _ => "35" };
    static double Number(string raw, double low, double high, string name)
    {
        if (!double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ||
            !double.IsFinite(d) || d < low || d > high) throw new IOException(Ui.F($"{name} 范围为 {low:0.##} 至 {high:0.##}"));
        return d;
    }
    double Speed(string k, string text, bool moving = false)
    {
        var (min, max) = k switch { "air" => (120, 2200), "helo" => (30, 450), "ship" => (0, 120), _ => (0, 160) };
        return FlightInputs.Validate(text, moving ? Math.Max(1, min) : min, max, Map.Knots, false);
    }
    double Altitude(string category, string value, bool agl, bool route=false)
        => category is "air" or "helo" ? FlightInputs.Validate(value, agl ? (category == "helo" ? 30 : 100) : 0, route ? 15000 : 20000, Map.Feet, true) : 0;
    static Button ActionButton(string title, Action run, bool primary = false, bool enabled = true)
    {
        var b = Btn(title, run, primary); b.IsEnabled = enabled; b.Padding = new Thickness(8, 7, 8, 7); return b;
    }
    static ComboBox Choice<T>(IEnumerable<T> source, T? value, Action<T> on) where T : class
    {
        var combo = new ComboBox { ItemsSource = source.ToList(), SelectedItem = value, MaxDropDownHeight = 325 };
        combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is T item) on(item); }; return combo;
    }
    void Toggle(string label, bool value, Action<bool> set)
    {
        var c = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(4, 6, 3, 6) };
        c.Click += (_, _) => set(c.IsChecked == true); Add(c);
    }
    static ComboBox ModeChoice(IEnumerable<string> keys, string selected, Action<string> on)
    {
        var ids = keys.ToList();
        var items = ids.Select(ModeName).ToArray();
        return Choice(items, ModeName(selected), x => on(ids[Array.IndexOf(items, x)]));
    }
    void Options(string title, IEnumerable<string> keys, string selected, Action<string> on)
    {
        var label = LabelText(title, 14, true, Navy);
        label.Margin = new(4, 0, 5, 0); label.Width = 83;
        var p = new DockPanel { Margin = new(0, 4, 0, 1) }; p.Children.Add(label);
        p.Children.Add(ModeChoice(keys, selected, on)); Add(p);
    }
    void TryUi(Action act) { try { act(); } catch (Exception ex) { Say(ex.Message, true); } }
    int commandPage, effectColor;
    void OpenPanel(int index)
    {
        if (!server.CanControl && index != 2) return;
        panel = index; SetTool("选择"); ShowInspector(); LiveEditor(); DetailsScroll.ScrollToTop();
    }
    void LiveEditor()
    {
        if (!live) return;
        ClearPage(); HeaderState();
        var s = server.Current;
        if (s == null)
        {
            if (server.Remote)
            {
                PageTitle(Ui.T("远程连接"), server.RemoteAddress ?? "");
                Add(Tip(Ui.T("正在等待主机任务快照…")));
                Footer(Btn(Ui.T("断开远程"), Connect));
                return;
            }
            if (!server.Connected)
            {
                var join = IconBtn(Ui.T("远程连接"),"\uE774",OpenRemote);
                join.Name = "RemoteEntry";
                FixedHead.Children.Add(join);
                if (server.RemoteError != null) Add(Tip(server.RemoteError, Amber, "#FFF4DE"));
            }
            PageTitle(Ui.T("连接主机"), server.Connected ? Ui.T("停止等待后可切换主机") : Ui.T("选择本机的开服方式"));
            HostOptions();
            Add(Link(Ui.T("目录与主机插件"), Folders, "\uE713"));
            Add(Rule(13));
            Add(Heading(Ui.T("连接前检查")));
            Add(Hint(Ui.T("01    首次使用请先关闭 DCS，在上方设置中安装主机插件。")));
            Add(Hint(server.Dedicated ? Ui.T("02    启动专服，加载任务并解除暂停。") : Ui.T("02    在 DCS 客户端的多人游戏中创建服务器并运行任务。")));
            Add(Hint(Ui.T("03    本机开服请点击下方连接。异地监管请选择远程连接。")));
            Add(Tip(Ui.T("切换到任务膝板可继续之前的工程。断开连接后，服务器仍会运行。")));
            Footer(IconBtn(server.Connected ? Ui.T("停止等待") : Ui.T("连接 ")+server.HostLabel, "\uE774", Connect, true));
            return;
        }
        if (!server.CanControl)
        {
            panel = 2;
            if (commandPage != 3) commandPage = 0;
        }
        int count = Map.Previews.Sum(g => g.Members.Count);
        PreviewTab.Content = Ui.F($"预放 {count}");
        Accent(LibraryTab, panel == 0); Accent(PreviewTab, panel == 1);
        Accent(OrdersTab, panel == 2); Accent(DirectorTab, panel == 3);
        if (s.Protocol == 2 && (!s.Operations || !s.Roster || !s.DirectorTools))
        {
            Add(Tip(Ui.T("请升级主机插件以支持玩家昵称、任务建筑、激光和组群消息。"),Amber,"#FFF4DE"));
            Add(Link(Ui.T("目录与主机插件"),Folders,"\uE713"));
        }
        if (s.Protocol != 2)
        {
            if (panel != 2) PageTitle(Ui.T("主机插件需要升级"), Ui.T("当前插件仅支持部分功能"));
            Add(Tip(Ui.T("请先关闭 DCS。在「目录与主机插件」确认实例，点击「安装 / 检查主机插件」，再启动主机并重连。"), Amber, "#FFF4DE"));
            Add(Link(Ui.T("目录与主机插件"), Folders, "\uE713"));
        }
        Map.Directing=panel==3;
        Map.LaserPreview=panel==3 ? directorPage switch {1=>laserTarget,2=>messageTarget,_=>null} : null;
        Map.DirectorPin=panel==3 ? directorPage switch {0=>effectPoint,1=>laserPoint,2=>messagePoint,_=>null} : null;
        Map.TargetQueue = panel switch
        {
            3 => directorPage==3 ? blastTargets : [],
            2 => commandPage == 1 && orderRole == "target" ? orderTargets : [],
            1 => ActiveDraft is { Role: "target", Frozen: false } active ? active.Targets : [],
            _ => role == "target" ? targets : []
        };
        Map.Overlay();
        if (panel == 2) { CommandEditor(s); return; }
        if (s.Protocol != 2) return;
        if (panel == 3) { DirectorEditor(s); return; }
        if (panel == 1) { DraftEditor(count); return; }
        PageTitle(Ui.T("单位库"));
        FixedHead.Children.Add(Rule(11));
        if (catalog == null)
        {
            Add(Tip(catalogError == "" ? Ui.T("正在读取 DCS 任务编辑器目录…") : catalogError));
            if (catalogError != "") Footer(IconBtn(Ui.T("重读目录"), "\uE72C", () => { _ = LoadCatalog(s.Session); LiveEditor(); }, true));
            return;
        }
        var now = ActionButton(Ui.T("放置"), () => Arm(false), true); now.Tag = "\uE707";
        var prepare = ActionButton(Ui.T("预放置"), () => Arm(true)); Accent(prepare, true);
        prepare.BorderThickness = new(0);
        Footer(Columns((1, Btn(Ui.T("取消"), () => SetTool("选择"))), (1.3, prepare), (1.6, now)));
        var countries = catalog.Nations.OrderBy(x => x.Side == "blue" ? 0 : x.Side == "red" ? 1 : 2).ThenBy(x => x.Name);
        var country = Choice(countries, nation, n =>
        {
            if (nation?.Side != n.Side) targets.Clear();
            nation = n; SetModel(Models().FirstOrDefault()); LiveEditor();
        });
        var category = ModeChoice(["air", "helo", "ground", "ship"], kind, k => { kind = k; search = ""; SetModel(Models().FirstOrDefault()); LiveEditor(); });
        country.ToolTip = nation?.ToString(); category.ToolTip = Ui.T("单位类别");
        Add(Columns((1.4, country), (1, category)));
        var counts = Hint("");
        var own = new CheckBox { Content = Ui.T("仅显示该国装备"), IsChecked = ownOnly };
        own.Click += (_, _) => { ownOnly = own.IsChecked == true; SetModel(Models().FirstOrDefault()); LiveEditor(); };
        Add(Beside(own, counts));
        var box = Field(Ui.T("搜索型号"), search);
        var combo = new ComboBox { MaxDropDownHeight=330,ItemTemplate=(DataTemplate)FindResource("UnitRow") };
        combo.ItemsPanel = (ItemsPanelTemplate)FindResource("UnitItems");
        VirtualizingPanel.SetIsVirtualizing(combo,true);
        VirtualizingPanel.SetVirtualizationMode(combo,VirtualizationMode.Recycling);
        Add(combo);
        Add(Hint(Ui.F($"主机目录    {catalog.Nations.Count} 个国家和地区    /    {catalog.Units.Count:N0} 个型号")));
        Add(Rule());
        int bottom = Details.Children.Count;
        bool resetting = false;
        void Configure()
        {
            now.IsEnabled = selectedType != null && !sending;
            prepare.IsEnabled = now.IsEnabled && count < 50;
            prepare.ToolTip = count >= 50 ? Ui.T("草稿已达到 50 个单位上限") : null;
            combo.ToolTip = selectedType?.ToString();
            if (Details.Children.Count > bottom) Details.Children.RemoveRange(bottom, Details.Children.Count - bottom);
            PlacementFields();
        }
        void Filter()
        {
            // Keep the original control while filtering to retain the IME and caret.
            var found = Models().ToList(); resetting = true;
            if (!found.Contains(selectedType!)) SetModel(found.FirstOrDefault());
            combo.ItemsSource = found; combo.SelectedItem = selectedType;
            counts.Text = Ui.F($"当前 {found.Count} 型");
            resetting = false; Configure();
        }
        combo.SelectionChanged += (_, _) => { if (!resetting && combo.SelectedItem is UnitType item) { SetModel(item); Configure(); } };
        box.TextChanged += (_, _) => { search = box.Text; Filter(); };
        Filter();
    }
    void PlacementFields()
    {
        if (nation?.Side == "neutral") Add(Hint(Ui.T("本任务将该国列为中立，无法为其指定敌对目标。")));
        if (selectedType is not { } type) { Add(Tip(Ui.T("没有匹配的型号。可清空搜索或取消本国装备筛选。"))); return; }
        if (nation != null && !type.Countries.Contains(nation.Id)) Add(Tip(Ui.T("该型号不在所选国家的默认装备表中，能否生成以主机为准。"), Amber, "#FFF4DE"));
        var count = Hint(type.Flying ? Ui.T("每组最多 4 架") : Ui.T("每组最多 50 个单位"));
        count.Foreground = B(Blue);
        Add(Beside(Heading(Ui.T("放置参数")), count));
        var units=LiveInputs(type.Flying);
        Add(units.Switches);
        if(kind=="ground" && role!="target")
            Row(Entry(Ui.T("数量"),quantity,v=>quantity=v),Entry(Ui.T("航向 °"),heading,v=>heading=v));
        else Row(Entry(Ui.T("数量"), quantity, v => quantity = v), units.SpeedField(Ui.T("速度"), inputSpeed, v => inputSpeed = v), Entry(Ui.T("航向 °"), heading, v => heading = v));
        if (type.Flying)
        {
            Row(units.HeightField(Ui.T("高度"), inputAlt, v => inputAlt = v), Entry(Ui.T("内油 kg"), inputFuel, v => inputFuel = v));
            if (kind == "helo") Toggle(Ui.T("按离地高度 AGL"), relative, x => relative = x);
            Add(Hint(Ui.F($"内油填 0 使用最大容量{(type.Capacity > 0 ? $" {type.Capacity:N0} kg" : "")}。")));
            var load = ActionButton(Ui.F($"逐挂点编辑     {stores.Count} / {type.Slots.Count}"), () => Loadout(type), false, type.Slots.Count > 0);
            load.Tag = "\uE9E9"; load.BorderThickness = new(0); load.MinHeight = 40; Accent(load, true);
            Add(load);
            if (stores.Count > 0) Add(new ScrollViewer { Content = Hint(string.Join("\n", stores.OrderBy(p => p.Key).Select(p => $"{p.Key:00}  {p.Value.Label}"))), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 98 });
        }
        else
        {
            Add(Hint(kind == "ground" ? Ui.T("自动贴地，出生后原地待命。下达航路或指定移动任务后才行进。") : Ui.T("自动贴合海面，请在深水放置。")));
            if (kind == "ground") Options(Ui.T("行进方式"), Moves, move, v => move = v);
        }
        CrewFields(type,crew,nation?.Id??2);
        Options(Ui.T("AI 任务"), PlacementRoles(type), role, v => { role = v; SetTool("选择"); LiveEditor(); });
        OrbitFields(role,crew);
        if (role == "target") TargetEditor(targets);
        if (type.Flying && stores.Count==0 && role is "auto" or "target" or "cap" or "cas" or "sead" or "antiship") Add(Tip(Ui.T("当前未选外挂，仅能使用机内武器。请检查挂载。"), Amber, "#FFF4DE"));
        else if (role == "auto") Add(Hint(type.Flying ? Ui.T("由 DCS AI 按挂载和探测结果选择空中、地面或海上敌方目标。") : Ui.T("在射程内依靠自身探测能力和武器自主交战。")));
        Add(Hint(Ui.T("放置后单击地图即可生成。预放置支持混合型号，最多 50 个单位。")+(type.Flying?Ui.T("普通飞行任务可在「预放」中预设航路。"):"")));
    }
}
