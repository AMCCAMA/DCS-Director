using static Director.Ink;
using static System.Math;
using static Director.WorkspaceWidgets;

namespace Director;

public partial class Main
{
    readonly List<Button> orderButtons = [];
    GroupRoutePanel? routePane;
    Button? sendRoute;
    GroupTelemetry? telemetry;
    static string TeamName(string side) => side switch { "blue" => Ui.T("蓝方"), "red" => Ui.T("红方"), _ => Ui.T("中立") };
    static bool Controllable(Group? g) => g != null && g.Lock == "" && !g.Members.Any(u => u.Player);
    static string AltText(double n,bool feet)=>GroupTelemetry.Height(n,feet);
    string DescribeMember(Member u)
    {
        string agl=double.TryParse(u.Agl,out double value)?"   AGL "+AltText(value,Map.Feet):"";
        string callsign=u.Callsign!=""?Ui.T("呼号 ")+u.Callsign+"    ":"";
        string health=Map.ShowHealth?Ui.T("\n生命值   ")+u.HealthText:"";
        return $"{u.Name}   ·   {u.Model}   /   {u.OperatorLabel}\n{callsign}{Map.Readout(u)}    {u.Heading:000}°    {u.Fuel}{agl}\n{Map.RangeReadout(u)}{health}\n{CoordinateReport(u.At,u.Alt)}";
    }
    void UpdateTelemetry()
    {
        if(telemetry==null || Map.Current is not {} group)return;
        telemetry.Refresh(group,Map.Knots,Map.Feet,commandPage==3);
        if(group.Kind=="static")return;
        bool allowed=!sending && Controllable(group);
        foreach(var button in orderButtons)
            button.IsEnabled=allowed && (button!=sendRoute || Map.Draft.Count>0);
        var order=server.Current?.Orders.GetValueOrDefault(group.Native);
        telemetry.ShowOrder(order,order==null?"":ModeName(order.Role));
    }
    void FitGroup(Group g)
    {
        var list = g.Waypoints.Concat(g.Members.Select(m => (m.At, m.Alt, false))).ToArray();
        if (list.Length == 0) Map.LocateAt(new(g.At, 9000));
        else Map.FrameMarkers(list, minimum: g.Route.Count > 1 ? 3200 : 9000);
    }
    void ShowCurrentRoute()
    {
        if(Map.Current is {} group)routePane?.Show(group,Map.CurrentLeg,Map.Feet);
    }
    void LocateRouteLeg(string native,int index)
    {
        if(Map.Current is not {} group || group.Native!=native || (uint)index>=group.Route.Count)return;
        Map.CurrentLeg=index;
        var height=group.HeightAt(index);
        Map.LocateAt(new(group.Route[index],Min(Map.Area.Width,9000)),height?.Metres??0,height?.Agl??true);
        ShowCurrentRoute();
    }
    void DraftLabel()
    {
        if (sendRoute != null) sendRoute.IsEnabled = !sending && Controllable(Map.Current) && Map.Draft.Count > 0;
        if (draftText == null) return;
        draftText.Text = Map.Draft.Count == 0 ? Ui.T("尚未选点    /    最多 24 点") : Ui.F($"已选 {Map.Draft.Count} / 24 点    ·    末点 {Map.Draft.Count - 1:00}     \n{Nav.Coordinates(Map.Draft[^1])}");
        draftText.Foreground = B(Map.Draft.Count > 0 ? Green : Slate);
    }
    void CommandEditor(Snapshot s)
    {
        var g = Map.Current;
        bool flying = g?.Kind is "air" or "helo";
        var units=LiveInputs();
        void Allowed()
        {
            if (g == null || server.Current?.Session != s.Session || Map.Current?.Native != g.Native)
                throw new IOException(Ui.T("请选择当前任务中的编组"));
            if (!Controllable(Map.Current)) throw new IOException(Ui.T("当前编组不可接管 · ") + Ui.T(Map.Current.Lock));
        }
        Button Command(string label, Action action, bool primary = false, string? glyph = null)
        {
            var b = Btn(label, () => TryUi(() => { Allowed(); action(); }), primary);
            b.Tag = glyph; orderButtons.Add(b);
            b.IsEnabled = Controllable(g) && !sending; return b;
        }
        void Tab(int n)
        {
            if (n == commandPage) return;
            commandPage = n; SetTool("选择"); LiveEditor(); DetailsScroll.ScrollToTop();
        }
        void ReadoutHeader()
        {
            if(g?.Kind=="static")
            {
                PageTitle(g.Name,Ui.F($"任务静态物体    /    {g.Model}    /    {TeamName(g.Side)}"),g.Model);
                telemetry=new(true,static unit=>Ui.F($"{unit.Name}   ·   {unit.Model}\n{CoordinateReport(unit.At,unit.Alt)}\n生命值   {unit.HealthText}"));
                return;
            }
            if (g == null)
            {
                PageTitle(Ui.T("单位详细"), Ui.T("从列表或地图中选择编组"));
                return;
            }
            var pilots=g.PlayerNames;
            var crew=pilots!="" ? Ui.T("玩家  ")+pilots : g.Members.Any(u=>u.Player) ? Ui.T("含玩家") : "AI";
            PageTitle(g.Name,$"{crew}    /    {g.Model}    /    {TeamName(g.Side)}",g.Model);
            FixedHead.Children.Add(Rule(10));
            telemetry=new(false,DescribeMember);
            FixedHead.Children.Add(telemetry.Metrics!);
            var unitRow = units.Switches;
            var members = Link(Ui.F($"成员详情  {g.Members.Count}"), () => Tab(commandPage == 3 ? 0 : 3));
            members.Background = B(commandPage == 3 ? Ice : Clear);
            var line = Beside(unitRow, members); line.Margin = new(0, 7, 0, 0); FixedHead.Children.Add(line);
        }
        ReadoutHeader();
        if(g==null){Add(Hint(Ui.T("选择地图上的单位，或从左侧编组列表中选择。")));return;}
        if(g.Kind=="static")
        {
            Add(Heading(Ui.T("任务静态物体")));
            Add(telemetry!.Summary); UpdateTelemetry();
            if(server.CanControl && s.DirectorTools && g.Members.FirstOrDefault() is {} item)
            {
                RecipientControls(s);
                Add(MemberSend(s,g,item));
            }
            Footer(Btn(Ui.T("定位建筑"),()=>FitGroup(g)));
            return;
        }
        if (server.CanControl) FixedHead.Children.Add(Segments([Ui.T("航路"),Ui.T("AI 任务")],commandPage,Tab));
        else FixedHead.Children.Add(Hint(Ui.T("远程只读")));
        if(commandPage!=3 && !Controllable(g))
            Add(Tip(Ui.T("不可接管    ·    ") + (g.Lock != "" ? Ui.T(g.Lock) : Ui.T("编组中含有玩家")), Amber, "#FFF2DC"));
        Add(telemetry!.OrderStatus);
        UpdateTelemetry();
        void DraftAltitude()
        {
            Map.DraftAltitude = flying && double.TryParse(orderAlt, out double h) && double.IsFinite(h) && h >= 0 && h <= 15000 ? h : null;
            Map.DraftAgl = g?.Kind == "helo" && orderAgl;
            Map.Overlay();
        }
        DraftAltitude();
        void Parameters(bool route)
        {
            var speed = units.SpeedField(Ui.T("速度"), orderSpeed, v => orderSpeed = v);
            if (flying && route)
            {
                Row(speed, units.HeightField(Ui.T("高度"), orderAlt, v => { orderAlt = v; DraftAltitude(); }));
                if (g!.Kind == "helo") Toggle(Ui.T("使用离地高度 AGL"), orderAgl, x => { orderAgl = x; DraftAltitude(); });
            }
            else if (g?.Kind == "ground") Row(speed, Caption(Ui.T("行进方式"), ModeChoice(Moves, orderMove, v => orderMove = v)));
            else Add(speed);
        }
        void PickPoints()
        {
            var pick = pickRoute = IconBtn(Map.Tool=="取点"?Ui.T("结束取点"):Ui.T("取点"), "\uE707", ToggleRoutePick); Accent(pick, true); pick.BorderThickness = new(0);
            var tools = Equal(pick, IconBtn(Ui.T("撤回末点"), "\uE7A7", () =>
            {
                RemoveRoutePin(Map.Draft.Count-1);
            }), Btn(Ui.T("清空"), () => { Map.Draft.Clear(); Map.Overlay(); DraftLabel(); SetTool("选择"); }));
            tools.Margin = new(0, 8, 0, 6); Add(tools);
            draftText = Hint(""); Add(draftText); DraftLabel();
        }
        string Coords()
        {
            if (Map.Draft.Count == 0) throw new IOException(Ui.T("请先取点"));
            return string.Join(' ', Map.Draft.Select(p => $"{p.Lat:F6} {p.Lon:F6}"));
        }
        if (commandPage == 3)
        {
            Add(Beside(Heading(Ui.F($"编组成员   {g.Members.Count}")), Link(Ui.T("定位编组"), () => { if (Map.Current is { } group) FitGroup(group); }, "\uE81D")));
            if(server.CanControl && s.DirectorTools)RecipientControls(s);
            foreach(var m in g.Members)
            {
                Add(Rule());
                Add(telemetry.AddMember(m.Id));
                if(server.CanControl && s.DirectorTools)Add(MemberSend(s,g,m));
            }
            UpdateTelemetry();
            Footer(Btn(Ui.T("返回航路"), () => Tab(0))); return;
        }
        if (commandPage == 1)
        {
            Add(Heading(Ui.T("交战规则")));
            Row(Command(Ui.T("自由交战"), () => _ = SendOrder(s.Orders3 ? $"order {g.Id} auto {orderMove} {Speed(g.Kind, orderSpeed)} -" : $"roe {g.Id} open 0 0")), Command(Ui.T("禁止开火"), () => _ = SendOrder($"roe {g.Id} hold 0 0")));
            if (s.Protocol == 2)
            {
                Add(Rule()); Add(Heading(Ui.T("编组任务"))); Parameters(false);
                var choices=AvailableRoles(catalog?.ByType.GetValueOrDefault(g.Model),g.Kind).ToList();
                if(!choices.Contains(orderRole))orderRole="auto";
                Options(Ui.T("任务类型"), choices, orderRole, v => { orderRole = v; SetTool("选择"); LiveEditor(); });
                OrbitFields(orderRole,orderOrbit);
                if (orderRole == "target") TargetEditor(orderTargets);
                else Add(Tip(orderRole switch
                {
                    "auto" => Ui.T("由 DCS AI 按当前探测结果和武器选择敌方目标。"),
                    "orbit" => Ui.T("命令编组进入盘旋任务。"),
                    "idle" => Ui.T("清除当前任务并切换到待命状态。"),
                    "intercept" or "airhold"=>Ui.T("切换 DCS 拦截选项。能否拦截由雷达和武器能力决定。"),
                    "awacs" or "tanker"=>Ui.T("以当前海拔提供支援服务，使用编组原有呼号和电台。"),
                    _=>Ui.T("按所选任务搜索目标并交战，请核对可用武器。")
                }));
                Footer(Command(Ui.T("下达 AI 任务"), () =>
                {
                    var ids = orderRole == "target" ? OrderTarget.Encode(orderTargets, server.Current!, g.Side) : "-";
                    var orbit=s.Operations && CrewSettings.Orbits(orderRole)?" "+orderOrbit.OrbitCode():"";
                    _ = SendOrder($"order {g.Id} {orderRole} {orderMove} {Speed(g.Kind, orderSpeed)} {ids}{orbit}");
                }, true, "\uE724"));
            }
            return;
        }
        Add(Beside(Heading(Ui.T("当前航路")), Link(Ui.F($"全览航路  ·  {g.Route.Count} 点"), () => { if (Map.Current is { } group) FitGroup(group); })));
        routePane=new(layout.RouteHeight,LocateRouteLeg);
        ShowCurrentRoute();
        Add(routePane.View);
        if (flying && g.Route.Count > 0 && (g.Levels.Length == 0 || g.Levels.Any(z => z == null)))
            Add(Hint(Ui.T("主机未提供部分航点高度，这些点显示地面投影。")));
        if (!server.CanControl)
        {
            Footer(Btn(Ui.T("定位编组"), () => FitGroup(g)));
            return;
        }
        Add(Rule()); Add(Heading(Ui.T("待发送航路"))); Parameters(true);
        PickPoints();
        if (g.Kind == "ground" && g.Route.Count is > 0 and <= 24 && s.Protocol == 2)
            Add(Command(Ui.T("按新方式重新下达原航路"), () =>
            {
                var pts = string.Join(' ', Map.Current!.Route.Select(p => $"{p.Lat:F6} {p.Lon:F6}"));
                _ = SendOrder($"route {g.Id} {orderMove} {Speed(g.Kind, orderSpeed, true)} 0 {pts}");
            }));
        var send = Command(Ui.T("发送 AI 航路"), () =>
        {
            SetTool("选择");
            var mode = g.Kind == "ground" && s.Protocol == 2 ? orderMove : g.Kind == "helo" && orderAgl ? "agl.-" : "-";
            _ = SendOrder($"route {g.Id} {mode} {Speed(g.Kind, orderSpeed, true)} {Altitude(g.Kind, orderAlt, orderAgl, route:true):F2} {Coords()}", Map.Draft.Clear);
        }, true, "\uE724");
        var remove = Destructive(Command(Ui.T("移除编组"), () =>
        {
            if (!ConfirmRemoval(g)) return;
            Allowed(); _ = SendOrder($"delete {g.Id} - 0 0");
        }));
        sendRoute = send;
        send.ToolTip = Ui.T("先点击取点，在地图上按顺序选好航路点。");
        DraftLabel(); Footer(Columns((2, send), (1, remove)));
    }
    bool ConfirmRemoval(Group g)
    {
        var p = new StackPanel { Margin = new(22) };
        var w = Dialog(Ui.T("确认移除"), p, 480, 280); w.ResizeMode = ResizeMode.NoResize;
        p.Children.Add(Heading(Ui.T("从任务中移除编组？")));
        p.Children.Add(Tip($"{g.Name}    ·    {g.Model}    × {g.Members.Count}", Hot, Rose));
        p.Children.Add(Hint(Ui.T("该编组的所有成员都将从正在运行的任务中移除。此操作无法撤销。")));
        var cancel = Btn(Ui.T("取消"), w.Close); cancel.IsCancel = true; cancel.IsDefault = true;
        var confirm = Destructive(Btn(Ui.T("确认移除"), () => w.DialogResult = true, true), true);
        p.Children.Add(Equal(cancel, confirm)); return w.ShowDialog() == true;
    }
}
