using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;
public partial class Main
{
    Deployment MakeGroup(Geo point)
    {
        var s = server.Current ?? throw new IOException(Ui.T("主机离线"));
        var type = selectedType ?? throw new IOException(Ui.T("请选择单位型号"));
        var c = nation ?? throw new IOException(Ui.T("请选择国家"));
        if (!int.TryParse(quantity, out var count)) throw new IOException(Ui.T("请填写整数数量"));
        var group = new Deployment
        {
            Session = s.Session,
            Country = c,
            Crew = crew with { },
            Type = type,
            Role = role,
            Targets = [.. targets],
            Stores = new(stores),
            Speed = kind=="ground" && role!="target" ? 0 : Speed(kind, inputSpeed),
            Heading = Number(heading, 0, 360, Ui.T("航向")),
            Agl = kind == "helo" && relative,
            Fuel = type.Flying ? Number(inputFuel, 0, type.Capacity > 0 ? Math.Round(type.Capacity) : 999999, Ui.T("内油 kg")) : 0,
            Move = kind == "ground" ? move : "off"
        };
        group.Populate(point, count, Altitude(kind, inputAlt, group.Agl));
        group.ToCommand(s); return group;
    }
    void Arm(bool preview) => TryUi(() =>
    {
        if (sending) throw new IOException(Ui.T("正在提交，请稍候"));
        var group = MakeGroup(Map.Area.Center);
        if (preview && Map.Previews.Sum(x => x.Members.Count) + group.Members.Count > 50) throw new IOException(Ui.T("预放置总数最多 50 个单位"));
        SetTool(preview ? "预放置" : "放置");
    });
    internal void PlaceAt(Geo p) => TryUi(() =>
    {
        if (sending) throw new IOException(Ui.T("请等待主机回执"));
        var group = MakeGroup(p);
        if (Map.Tool == "放置")
        {
            SetTool("选择"); _ = SubmitGroups([group]); return;
        }
        if (Map.Tool != "预放置") return;
        if (Map.Previews.Sum(x => x.Members.Count) + group.Members.Count > 50) throw new IOException(Ui.T("本次放置超过 50 个单位，请调整数量"));
        Map.Previews.Add(group); Map.DraftSelection = selectedDraft = group.Members[0];
        LiveEditor(); Map.Overlay();
        Say(Ui.F($"预放置 {Map.Previews.Sum(x => x.Members.Count)} / 50 · 可继续添加，点「预放」检查并确认"));
    });
    void ConfirmDeployments(Snapshot s)
    {
        if (pendingGroups.Count == 0) return;
        bool redraw = false;
        foreach (var p in pendingGroups.ToArray())
        {
            if (p.Session != s.Session) { pendingGroups.Remove(p); continue; }
            if (p.Receipt == null || !s.Groups.Values.Any(g => g.Name == p.Receipt && g.Members.Count == p.Members.Count && g.Members.All(m => m.Model == p.Type.Model))) continue;
            pendingGroups.Remove(p);
            if (Map.Previews.Remove(p)) redraw = true;
            if (p.Members.Contains(selectedDraft!)) Map.DraftSelection = selectedDraft = null;
        }
        if (redraw && !sending) { LiveEditor(); Map.Overlay(); }
    }
    async Task SubmitGroups(List<Deployment> plans)
    {
        if (sending || plans.Count == 0) return;
        sending = true; SetTool("选择"); LiveEditor();
        int accepted = 0;
        try
        {
            var s = server.Current ?? throw new IOException(Ui.T("主机已断开"));
            foreach (var g in plans) g.ToCommand(s);
            foreach (var g in plans)
            {
                if (server.Current?.Session != s.Session) throw new IOException(Ui.T("会话已变化，停止提交"));
                Say(Ui.F($"提交编组 {accepted + 1} / {plans.Count} · {g.Type.Model}"));
                await server.Submit(g); accepted++; pendingGroups.Add(g);
                Map.Overlay();
            }
            for (int i = 0; i < 44 && plans.Any(p => pendingGroups.Contains(p)); i++)
            {
                if (server.Current?.Session != s.Session) throw new IOException(Ui.T("任务已改变，请核实编组"));
                ConfirmDeployments(server.Current); await Task.Delay(125);
            }
            int remaining = plans.Count(p => pendingGroups.Contains(p));
            if (remaining > 0) Say(Ui.F($"主机已接收 {accepted} 组，仍有 {remaining} 组等待完整快照，勿重复放置"), true);
            else Say(Ui.F($"{plans.Sum(x => x.Members.Count)} 个单位已在主机出现 · {plans.Count} 个编组"));
        }
        catch (Exception ex) { Say(Ui.F($"已接收 {accepted} / {plans.Count} 组 · ") + ex.Message, true); }
        finally { sending = false; if (live) { LiveEditor(); Map.Overlay(); } }
    }
    void SelectDraft(DraftUnit item)
    {
        Map.DraftSelection = selectedDraft = item; OpenPanel(1);
    }
    void DraftEditor(int count)
    {
        PageTitle(Ui.F($"预放置   {count} / 50"), Ui.F($"{Map.Previews.Count} 个编组    ·    虚线图标可拖动"));
        FixedHead.Children.Add(Rule(10));
        Footer(Columns((1, ActionButton(Ui.T("继续添加"), () => OpenPanel(0), false, !sending && count < 50)),
          (1.7, ActionButton(sending ? Ui.T("正在等待回执") : Ui.T("确认预放置"), () => _ = SubmitGroups(Map.Previews.Where(g => !g.Frozen).ToList()), true, !sending && Map.Previews.Any(g => !g.Frozen)))));
        if (count >= 50) Add(Tip(Ui.T("已达 50 个单位上限。可先移除单位，或确认当前预放置。"), Amber, "#FFF3DA"));
        if (count == 0) { Add(Hint(Ui.T("在「单位库」配置型号并点击「预放置」。可混合多种型号，每组速度共享，成员位置独立。"))); return; }
        var units=LiveInputs(Map.Previews.Any(g=>g.Type.Flying));
        var list = new ListBox { MaxHeight = 166 };
        int n = 0;
        foreach (var g in Map.Previews)
        {
            n++;
            foreach (var m in g.Members)
            {
                var prefix=$"{n:00}-{g.Members.IndexOf(m) + 1:00}  {g.Type.Model}  ";
                var line = new ListBoxItem { Tag=m };
                void Refresh()
                {
                    var text=prefix+(g.Frozen ? Ui.T("已提交") : g.Type.Flying ? AltText(m.Alt,units.Feet) : "");
                    line.Content=UnitSymbols.Row(g.Type.Kind,g.Type.Model,text,g.Frozen ? Muted : SymbolPainter.SideColor(g.Country.Side));
                }
                Refresh();
                if(g.Type.Flying && !g.Frozen)units.HeightChanged+=Refresh;
                list.Items.Add(line); if (m == selectedDraft) list.SelectedItem = line;
            }
        }
        if (list.SelectedItem == null)
        {
            list.SelectedIndex = 0; Map.DraftSelection = selectedDraft = Map.Previews[0].Members[0];
        }
        list.ScrollIntoView(list.SelectedItem);
        list.SelectionChanged += (_, _) => { if (list.SelectedItem is ListBoxItem { Tag: DraftUnit m }) SelectDraft(m); };
        Add(list);
        var item = selectedDraft!;
        var active = ActiveDraft!;
        Add(Hint(active.Country + " · " + active.Type.Model + " · " + ModeName(active.Role)));
        Row(IconBtn(Ui.T("定位"), "\uE81D", () => Map.LocateAt(new(item.At, 5000), item.Alt, active.Agl)),
            ActionButton(active.Frozen ? Ui.T("移除记录") : Ui.T("移除此单位"), () =>
            {
                if (active.Frozen) { Map.Previews.Remove(active); pendingGroups.Remove(active); }
                else { active.Members.Remove(item); if (active.Members.Count == 0) Map.Previews.Remove(active); }
                Map.DraftSelection = selectedDraft = null; LiveEditor(); Map.Overlay();
            }, false, !sending),
            Destructive(ActionButton(Ui.T("清空草稿"), () =>
            {
                Map.Previews.RemoveAll(x => !x.Frozen); Map.DraftSelection = selectedDraft = null; LiveEditor(); Map.Overlay();
            }, false, !sending)));
        if (active.Frozen || sending)
        {
            Add(Hint(Ui.T("已提交的编组不能重复发送。移除记录不会删除主机实体。 ") + active.Receipt)); return;
        }
        Add(Rule());
        Add(Beside(Heading(Ui.T("成员位置")), Hint(Ui.T("改动数值后点击应用调整"))));
        var lat = Input(item.At.Lat.ToString("F7"));
        var lon = Input(item.At.Lon.ToString("F7"));
        var alt = item.Alt.ToString("R");
        var speed = active.Speed.ToString("R");
        var yaw = Input(active.Heading.ToString("0.##"));
        Row(Caption(Ui.T("纬度 °"), lat), Caption(Ui.T("经度 °"), lon));
        Add(units.Switches);
        var fields = new List<UIElement>();
        if (active.Type.Flying) fields.Add(units.HeightField(active.Agl ? Ui.T("离地") : Ui.T("海拔"), alt, v=>alt=v));
        if(active.Type.Kind!="ground" || active.Role=="target")fields.Add(units.SpeedField(Ui.T("组速"), speed, v=>speed=v));
        fields.Add(Caption(Ui.T("组航向 °"), yaw));
        Row(fields.ToArray());
        var adjust = Btn(Ui.T("应用调整"), () => TryUi(() =>
        {
            var p = new Geo(Num(lat, -85, 85), Num(lon, -180, 180));
            var h = Altitude(active.Type.Kind, alt, active.Agl);
            var v = Speed(active.Type.Kind, speed); var angle = Num(yaw, 0, 360);
            item.At = p; item.Alt = h; active.Speed = v; active.Heading = angle;
            LiveEditor(); Map.Overlay(); Say(Ui.T("已调整预放置单位"));
        }));
        Accent(adjust, true); adjust.BorderThickness = new(0); adjust.MinHeight = 38; adjust.Margin = new(3, 10, 3, 6); Add(adjust);
        if (active.Type.Kind == "ground") Options(Ui.T("行进方式"), Moves, active.Move, x => active.Move = x);
        if(active.Type.Flying)DraftFlightRoute(active,units);
        CrewFields(active.Type,active.Crew,active.Country.Id);
        Options(Ui.T("整组任务"), PlacementRoles(active.Type), active.Role, v => { if(active.Waypoints.Count>0 && v!="idle"){Say(Ui.T("请先清空预设航路，再切换 AI 任务。"),true); LiveEditor();return;} active.Role = v; SetTool("选择"); LiveEditor(); });
        OrbitFields(active.Role,active.Crew);
        if (active.Role == "target") TargetEditor(active.Targets);
    }
    void PickTarget(Group g, Member m) => TryUi(() =>
    {
        if (sending) return;
        if(Map.Tool is "激光目标" or "消息单位" or "收件组群")
        {
            if(Map.Tool=="激光目标"){laserTarget=OrderTarget.For(g,m,false);laserPoint=null;}
            else if(Map.Tool=="消息单位"){messageTarget=OrderTarget.For(g,m,false);messagePoint=null;}
            else recipient=OrderTarget.For(g,m,true);
            SetTool("选择"); LiveEditor(); return;
        }
        var list = Map.TargetQueue;
        bool blast = Map.Tool == "爆炸目标";
        if (!blast)
        {
            var side = panel switch { 1 => ActiveDraft?.Country.Side, 2 => Map.Current?.Side, _ => nation?.Side };
            if (side == null || side == g.Side || side == "neutral" || g.Side == "neutral") throw new IOException(Ui.T("请选择敌方单位"));
        }
        var target = OrderTarget.For(g, m, Map.Tool == "挑选编组");
        if (list.Count >= 50) throw new IOException(Ui.T("已达到 50 个目标"));
        if (list.Any(v => v.Key == target.Key)) throw new IOException(Ui.T("该目标已添加"));
        list.Add(target); queueSource = list; queueScroll = double.MaxValue; LiveEditor(); Map.Overlay(); Say(Ui.F($"已加入 {target.Label} · 可连续点选，Esc 结束"));
    });
    void TargetEditor(List<OrderTarget> list, bool blast = false)
    {
        if (blast)
        {
            var add = IconBtn(Ui.T("添加爆炸目标"), "\uE710", () => SetTool("爆炸目标"));
            Accent(add, true); add.BorderThickness = new(0); add.MinHeight = 40; Add(add);
        }
        else
        {
            Add(Beside(Heading(Ui.T("目标队列")), Hint($"{list.Count} / 50")));
            Row(IconBtn(Ui.T("添加待攻击单位"), "\uE710", () => SetTool("挑选单位")), IconBtn(Ui.T("添加待攻击编组"), "\uE710", () => SetTool("挑选编组")));
        }
        Add(Hint(Ui.T("点击地图单位图标，可连续添加。按 Esc 结束。")));
        var rows = new StackPanel();
        var scroll = new ScrollViewer { Content = rows, MaxHeight = blast ? 488 : 256, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Add(scroll);
        if (list.Count == 0) { Add(Tip(blast ? Ui.T("还未指定爆炸目标。") : Ui.T("请先选择敌方单位或编组。"))); return; }
        if (list == queueSource) scroll.ScrollToVerticalOffset(queueScroll);
        queueSource = list;
        scroll.ScrollChanged += (_, _) => { if (list == queueSource) queueScroll = scroll.VerticalOffset; };
        for (int i = 0; i < list.Count; i++)
        {
            int index = i; var item = list[i]; var p = new DockPanel();
            void ButtonAt(string text, Action on, bool enabled = true)
            {
                var b = ActionButton(text, () => { if (!sending) { on(); LiveEditor(); Map.Overlay(); } }, false, enabled);
                b.Width = 32; b.MinHeight = 31; b.Padding = new(0); b.Margin = new(2, 3, 2, 3);
                b.FontSize = 17; b.ToolTip = text == "×" ? Ui.T("移除目标") : text == "↑" ? Ui.T("上移") : Ui.T("下移");
                if (text == "×") Destructive(b);
                DockPanel.SetDock(b, Dock.Right); p.Children.Add(b);
            }
            ButtonAt("×", () => list.Remove(item));
            if (!blast)
            {
                ButtonAt("↓", () => Swap(list, index, 1), index + 1 < list.Count);
                ButtonAt("↑", () => Swap(list, index, -1), index > 0);
            }
            var text = LabelText($"{i + 1:00}    {item.Label}", 14, false, Navy); text.ToolTip = item.Label; text.Margin = new(8, 0, 3, 0);
            if (server.Current != null && item.Find(server.Current) == null) { text.Foreground = B(Amber); text.Text = Ui.T("已离场  ·  ") + text.Text; }
            p.Children.Add(text); rows.Children.Add(p); rows.Children.Add(Rule(2));
        }
    }
    List<OrderTarget>? queueSource;
    double queueScroll;
    static void Swap(List<OrderTarget> list, int i, int by) => (list[i], list[i + by]) = (list[i + by], list[i]);
    void BlastEditor()
    {
        Add(Heading(Ui.F($"爆炸列表   {blastTargets.Count} / 50")));
        Add(Tip(Ui.T("点击「爆炸」会立即在每个目标的当前位置引爆，威力 1500。附近的玩家、友军和建筑也可能受影响。"), Hot, Rose));
        var fire = ActionButton(Ui.T("爆炸"), () => TryUi(() =>
        {
            if (sending || panel != 3 || directorPage!=3) return;
            var s = server.Current ?? throw new IOException(Ui.T("未连接主机"));
            var encoded = OrderTarget.Encode(blastTargets, s, null);
            _ = SendOrder("blast 0 " + encoded, () => blastTargets.Clear());
        }), true, blastTargets.Count > 0 && !sending);
        fire.Tag = "\uE7BA";
        Footer(Columns((1, ActionButton(Ui.T("清空"), () => { blastTargets.Clear(); LiveEditor(); }, false, !sending && blastTargets.Count > 0)), (2, Destructive(fire, true))));
        TargetEditor(blastTargets, true);
    }
    async Task SendOrder(string text, Action? success = null)
    {
        if (sending) return;
        sending = true; SetTool("选择"); LiveEditor();
        var sid = server.Current?.Session;
        try
        {
            Say(Ui.T("正在等待主机回执…")); var response = await server.Send(text);
            if (server.Current?.Session == sid) { success?.Invoke(); Say(Ui.T("主机回执 · ") + Ui.HostText(response)); }
        }
        catch (Exception ex) { Say(ex.Message, true); }
        finally { sending = false; if (live) LiveEditor(); }
    }
    void SelectOrders(Group g)
    {
        orderOrbit=new();
        orderTargets = []; orderRole = "auto"; orderMove = "off"; orderSpeed = DefaultSpeed(g.Kind);
        orderAgl = g.Kind == "helo"; orderAlt = orderAgl ? "152.4" : "4572";
        if (server.Current is { } s && s.Orders.TryGetValue(g.Native, out var info))
        {
            if(g.Kind!="ground" || info.Speed>0)orderSpeed = info.Speed.ToString("0.##");
            if (Moves.Contains(info.Move)) orderMove = info.Move;
            if (AvailableRoles(catalog?.ByType.GetValueOrDefault(g.Model),g.Kind).Contains(info.Role)) orderRole = info.Role;
            foreach (string key in info.Queue.Split('.', StringSplitOptions.RemoveEmptyEntries))
            {
                var obj = new OrderTarget(key, key).Find(s);
                if (obj != null) orderTargets.Add(OrderTarget.For(obj.Value.group, obj.Value.member, key[0] == 'g'));
            }
        }
    }
}
