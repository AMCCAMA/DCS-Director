using static Director.Ink;
using static System.Math;
using static Director.WorkspaceWidgets;

namespace Director;
public partial class Main
{
    void Stash()=>Stash(focus);
    void Stash(Flight target)
    {
        if (undo.Count > 100) undo.Clear();
        undo.Push((target.Id, JsonSerializer.Serialize(target, Files.Json), target==focus?index:0)); redo.Clear(); dirty = true;
    }
    internal void Undo(bool forward)
    {
        var a = forward ? redo : undo; var b = forward ? undo : redo;
        if (!a.TryPop(out var item)) return;
        var list = doc.Mission.Groups; int k = list.FindIndex(g => g.Id == item.id);
        var g = list[k]; b.Push((g.Id, JsonSerializer.Serialize(g, Files.Json), g == focus ? index : 0));
        var restored = JsonSerializer.Deserialize<Flight>(item.json, Files.Json)!;
        restored.Selected = g.Selected; list[k] = restored; dirty = true;
        Map.Statics = list.Where(f => f.Category == "static").ToList();
        Select(restored, item.index, false);
    }
    void Changed()
    {
        Map.FocusIndex = index; UpdateRoutes(); Populate(); Editor();
    }
    bool artPage, briefingPage;
    Action? syncSheetUnits;
    Button[] editTools = [];
    void UpdateEditTools()
    {
        if (live || editTools.Length == 0) return;
        int selected = Map.Tool switch { "选择" => 0, "加点" => 1, "标注" => 2, "拖动" => 3, _ => -1 };
        for (int n = 0; n < 4; n++)
        {
            var b = editTools[n]; bool sel = n == selected;
            b.Background = B(sel ? Ice : Paper); b.Foreground = B(sel ? Blue : Navy);
            b.BorderBrush = B(sel ? Ice : Stroke);
        }
        editTools[4].IsEnabled = undo.Count > 0; editTools[5].IsEnabled = redo.Count > 0;
    }
    void MissionHeading(Flight group,Unit? selected)
    {
        PanelHeading.Children.Clear();
        UpdateMemberRange(selected);
        var model = selected?.Type ?? "";
        PageTitle(group.Name,$"{group.Caption}    ·    {model}".TrimEnd(' ', '·'),model);
    }
    // Keep unapplied edits, including incomplete numeric input, when relabeling.
    sealed record EditorDraft(string Name, string Lat, string Lon, string Alt, string Speed, string Eta,
        bool? Agl, string Info, string Remark, string Title, string Note, int Color, bool? Tint, string[] Marks);
    Func<EditorDraft>? captureEdits;
    void Editor() => Editor(null);
    void Editor(EditorDraft? draft)
    {
        ClearPage();
        var g = focus; var w = g.Points[index];
        updating = true;
        int member = FlightMember.Tag == g ? FlightMember.SelectedIndex : 0;
        FlightMember.Tag = g;
        FlightMember.ItemsSource = g.Units;
        FlightMember.SelectedIndex = g.Units.Count > 0 ? Clamp(member, 0, g.Units.Count - 1) : -1;
        MissionHeading(g,FlightMember.SelectedItem as Unit);
        MemberPicker.Visibility = Vis(g.Units.Count > 0 && layout.MemberPicker);
        updating = false;
        // Keep both forms mounted. Moving between tabs never loses the text
        // the pilot has entered but not yet applied.
        var tabs = new StackPanel();
        var waypoints = new StackPanel();
        var artwork = new StackPanel();
        var briefing = new StackPanel();
        var actions = new Grid();
        void Tab(int page)
        {
            artPage = page == 1; briefingPage=page==2;
            tabs.Children.Clear();
            tabs.Children.Add(Segments([Ui.T("航点编辑"), Ui.T("图面与标注"),Ui.T("飞行简报")], page, n =>
            {
                SetTool("选择"); Tab(n); DetailsScroll.ScrollToTop();
            }));
            waypoints.Visibility = Vis(page==0); artwork.Visibility = Vis(artPage);
            briefing.Visibility=Vis(briefingPage);
            if(briefingPage)BuildBrief(briefing);
            for (int i = 0; i < actions.Children.Count; i++) actions.Children[i].Visibility = Vis(i == page);
        }
        FixedHead.Children.Add(tabs);
        editTools = [Btn(Ui.T("选择"),()=>SetTool("选择")),Btn(Ui.T("加点"),()=>{Tab(0); SetTool("加点");}),Btn(Ui.T("标注"),()=>{Tab(1); SetTool("标注");}),
            Btn(Ui.T("拖动"),()=>{Tab(0);SetTool(Map.Tool=="拖动"?"选择":"拖动");}),Btn(Ui.T("撤销"),()=>Undo(false)),Btn(Ui.T("重做"),()=>Undo(true))];
        foreach (var b in editTools) b.Padding = new(3, 6, 3, 6);
        UpdateEditTools();
        FixedHead.Children.Add(Equal(editTools));
        FixedHead.Children.Add(BriefRangeTools(FlightMember.SelectedItem as Unit));
        Add(waypoints); Add(artwork); Add(briefing);
        var measures=new FlightInputs(doc.Mission.Print.Feet,doc.Mission.Print.Knots,true,(feet,knots)=>{(doc.Mission.Print.Feet,doc.Mission.Print.Knots)=(feet,knots);dirty=true;Map.Overlay();});
        var mission=doc.Mission;
        var route = g.Plan();
        var timeLabels=new List<(TextBlock label,Leg leg)>();
        var list = new ListBox { MaxHeight = 207, MinHeight = 36, Margin = new(0, 8, 0, 2) };
        System.Windows.Automation.AutomationProperties.SetName(list, Ui.T("航点列表"));
        foreach (var leg in route)
        {
            var pos = leg.P;
            var time = LabelText(mission.ClockAt(leg.T),13);
            timeLabels.Add((time,leg));
            var level=LabelText("",13);
            void RefreshLevel()=>level.Text=AltText(pos.Alt,measures.Feet)+(pos.Agl?" *":"");
            RefreshLevel();
            measures.HeightChanged+=RefreshLevel;
            var row = Columns((.5, LabelText(g.PointLabel(leg.Index), 14, true)),
                (1.7, LabelText(pos.Name == "" ? Ui.T("航路点") : pos.Name, 14, true)),
                (1.15, level),
                (1.24, time));
            list.Items.Add(new ListBoxItem { Content = row, Padding = new(10, 6, 5, 6), ToolTip = leg.Label + (pos.Agl ? Ui.T(" · 离地高度") : "") });
        }
        list.SelectedIndex = index; list.ScrollIntoView(list.SelectedItem);
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0) return;
            index = list.SelectedIndex; Map.FocusIndex = index; Map.Overlay(); Editor();
        };
        waypoints.Children.Add(list);
        var leg1 = route[index];
        var print=doc.Mission.Print;
        var distance=Hint("");
        void RefreshDistance()=>distance.Text=Ui.F($"航段 {print.Distance(leg1.Dist)}   ·   {leg1.Heading:000}°    /    总长 {print.Distance(route[^1].Total)}");
        RefreshDistance();waypoints.Children.Add(distance);
        waypoints.Children.Add(Rule());
        var name = Input(draft?.Name ?? w.Name); name.ToolTip = Ui.T("航点名称");
        System.Windows.Automation.AutomationProperties.SetName(name, Ui.T("航点名称"));
        var caption = Heading(Ui.F($"编辑航点 {g.PointLabel(index)}")); caption.Width = 122;
        var line = new DockPanel(); line.Children.Add(caption); line.Children.Add(name); waypoints.Children.Add(line);
        var y = Input(draft?.Lat ?? w.Lat.ToString("0.#########")); var x = Input(draft?.Lon ?? w.Lon.ToString("0.#########"));
        var alt = draft?.Alt ?? w.Alt.ToString("R"); var speed = draft?.Speed ?? (w.Speed * 3.6).ToString("R");
        double? originalTime=index==0?g.Start:w.Eta;
        double minimum=index==0?0:route[index-1].T;
        string shownTime=mission.ClockAt(leg1.T);
        var eta = Input(draft?.Eta ?? shownTime);
        System.Windows.Automation.AutomationProperties.SetName(eta,index==0?Ui.T("出发时间"):Ui.T("抵达时间"));
        var timeMode=new ComboBox{ItemsSource=new[]{Ui.T("当地时间 L"),Ui.T("祖鲁时间 Z")},SelectedIndex=print.Zulu?1:0};
        System.Windows.Automation.AutomationProperties.SetName(timeMode,Ui.T("时间基准"));
        var offsets=Enumerable.Range(-24,53).Select(i=>i*30).ToList();
        var zone=new ComboBox{ItemsSource=offsets.Select(Mission.ZoneName),SelectedIndex=offsets.IndexOf(mission.ZoneMinutes),MaxDropDownHeight=270};
        System.Windows.Automation.AutomationProperties.SetName(zone,Ui.T("战区时差"));
        waypoints.Children.Add(Equal(timeMode,zone));
        bool switching=false;
        void ClockRefresh()
        {
            foreach(var (label,leg) in timeLabels)
            {
                label.Text=mission.ClockAt(leg.T);
                label.FontSize=label.Text.Length>8?11:13;
            }
            ShowTime();
        }
        double? ReadTime()
        {
            var value=eta.Text.Trim();
            if(value==shownTime)return originalTime;
            if(value=="")return null;
            var t=mission.FromClock(value,minimum);
            if(index>0 && t<=minimum)throw new IOException(Ui.T("抵达时间必须晚于上一航点。"));
            return t;
        }
        void SwitchClock()
        {
            if(switching)return;
            switching=true;
            try
            {
                bool edited=eta.Text.Trim()!=shownTime;
                double? value=ReadTime();
                print.Zulu=timeMode.SelectedIndex==1;
                if(zone.SelectedIndex>=0)print.UtcMinutes=offsets[zone.SelectedIndex];
                shownTime=mission.ClockAt(leg1.T);
                eta.Text=edited?(value.HasValue?mission.ClockAt(value.Value):""):shownTime;
                ClockRefresh();dirty=true;
            }
            catch(IOException e)
            {
                timeMode.SelectedIndex=print.Zulu?1:0;zone.SelectedIndex=offsets.IndexOf(mission.ZoneMinutes);
                Say(e.Message,true);
            }
            finally{switching=false;}
        }
        timeMode.SelectionChanged+=(_,_)=>SwitchClock();
        zone.SelectionChanged+=(_,_)=>SwitchClock();
        var agl = new CheckBox { Content = Ui.T("离地高度 AGL"), IsChecked = draft?.Agl ?? w.Agl, Margin = new(4, 10, 4, 7) };
        waypoints.Children.Add(Equal(Caption(Ui.T("纬度 °"), y), Caption(Ui.T("经度 °"), x)));
        var nautical=new CheckBox{Content=Ui.T("海里 NM"),IsChecked=print.Nautical};
        nautical.Click+=(_,_)=>{print.Nautical=nautical.IsChecked==true;dirty=true;UpdateMemberRange(FlightMember.SelectedItem as Unit);RefreshDistance();UpdateOptics();Map.Overlay();};
        syncSheetUnits=()=>{measures.Sync(print.Feet,print.Knots);nautical.IsChecked=print.Nautical;UpdateMemberRange(FlightMember.SelectedItem as Unit);RefreshDistance();timeMode.SelectedIndex=print.Zulu?1:0;ClockRefresh();};
        measures.Switches.Children.Add(nautical);
        waypoints.Children.Add(measures.Switches);
        waypoints.Children.Add(Equal(measures.HeightField(Ui.T("高度"),alt,v=>alt=v), measures.SpeedField(Ui.T("时速"),speed,v=>speed=v), Caption(index == 0 ? Ui.T("出发时间") : Ui.T("抵达时间"), eta)));
        var info=Input(draft?.Info ?? w.Info);
        var remark=Input(draft?.Remark ?? w.Remark);
        remark.TextWrapping=TextWrapping.Wrap;remark.AcceptsReturn=true;remark.Height=60;remark.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        waypoints.Children.Add(Caption(Ui.T("航点信息"),info));
        waypoints.Children.Add(Caption(Ui.T("航路点备注"),remark));
        waypoints.Children.Add(Beside(agl, Hint(index == 0 ? Ui.T("时:分:秒，次日加 +1") : Ui.T("时:分:秒，留空按航速估算"))));
        if (g.Units.Count > 0 && MemberPicker.Visibility != Visibility.Visible)
        {
            var units = Choice(g.Units, g.Units[FlightMember.SelectedIndex], u => FlightMember.SelectedItem = u);
            units.ItemTemplate=FlightMember.ItemTemplate;
            TextSearch.SetTextPath(units,"Name");
            waypoints.Children.Add(Caption(Ui.T("当前成员"), units));
        }
        var apply = IconBtn(Ui.T("应用航点"), "\uE73E", () => TryUi(() =>
        {
            var p = new Geo(Num(y, -85, 85), Num(x, -180, 180));
            double? t = ReadTime();
            var next = new Waypoint(p.Lat, p.Lon, name.Text, FlightInputs.Validate(alt,-1000,100000,measures.Feet,true), FlightInputs.Validate(speed,0,30000,measures.Knots,false) / 3.6, agl.IsChecked == true, index > 0 ? t : null,remark.Text.Trim(),info.Text.Trim(),w.Number){SourceIndex=w.SourceIndex,Order=w.Order};
            Stash(); g.Points[index] = next; if (index == 0) g.Start = t ?? 0; Changed(); Say(Ui.T("航点已更新"));
        }), true);
        var delete = Destructive(Btn(Ui.T("删除点"), () =>
        {
            if (g.Points.Count <= 1) { Say(Ui.T("请至少保留一个航点"), true); return; }
            Stash(); g.Points.RemoveAt(index); Renumber(g); index = Min(index, g.Points.Count - 1); Changed();
        }));
        var locate = IconBtn(Ui.T("定位"), "\uE81D", () => Map.LocateAt(new(w.Pos, 4800), w.Alt, w.Agl));
        var wpActions = Columns((1, delete), (1, locate), (1.8, apply));
        foreach (Button b in wpActions.Children) b.MinHeight = 44;
        actions.Children.Add(wpActions);
        // Printed pages retain their chosen route colour and square map scale.
        var title = Input(draft?.Title ?? g.Name);
        var note = Input(draft?.Note ?? g.Notes); note.TextWrapping = TextWrapping.Wrap; note.AcceptsReturn = true; note.Height = 81;
        note.VerticalContentAlignment = VerticalAlignment.Top; note.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        var colors = new ComboBox();
        foreach (var color in Files.Colors.Prepend(g.Color).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var swatch = new Border { Background = B(color), Width = 18, Height = 18, CornerRadius = new(9), Margin = new(0, 0, 8, 0) };
            var pair = new StackPanel { Orientation = Orientation.Horizontal };
            pair.Children.Add(swatch); pair.Children.Add(LabelText(color.ToUpperInvariant(), 13));
            colors.Items.Add(new ComboBoxItem { Content = pair, Tag = color });
        }
        colors.SelectedIndex = draft?.Color ?? 0;
        artwork.Children.Add(Columns((1.35, Caption(Ui.T("编组名称"), title)), (1, Caption(Ui.T("图面航线颜色"), colors))));
        var tint = new CheckBox { Content = Ui.T("选中航线随视图切换蓝色或淡紫色"), IsChecked = draft?.Tint ?? g.UseMapTint ?? g.Color.Equals(Files.Colors[0], StringComparison.OrdinalIgnoreCase) };
        colors.SelectionChanged += (_, _) => tint.IsChecked = false;
        artwork.Children.Add(tint); artwork.Children.Add(Caption(Ui.T("膝板备注"), note));
        artwork.Children.Add(Rule());
        var frame = Hint(g.Frame == null ? Ui.T("自动取景") : Ui.T("已固定"));
        artwork.Children.Add(Beside(Heading(Ui.T("膝板图幅")), frame));
        artwork.Children.Add(Equal(Btn(Ui.T("固定当前图幅"), () =>
        {
            Stash(); g.Frame = new(Map.Area.Center.Lon / 360 + .5, Nav.MercY(Map.Area.Center.Lat), 1424d * 40075016 * Cos(Map.Area.Center.Lat * Nav.Rad) / Map.Area.Width);
            frame.Text = Ui.T("已固定"); UpdateEditTools(); Map.Overlay(); Say(Ui.T("已固定方形膝板范围，在 2D 视图查看裁切框"));
        }), Btn(Ui.T("自动取景"), () => { Stash(); g.Frame = null; frame.Text = Ui.T("自动取景"); UpdateEditTools(); Map.Overlay(); })));
        artwork.Children.Add(Rule());
        artwork.Children.Add(Beside(Heading(Ui.F($"图面标注   {g.Marks.Count}")), Link(Ui.T("添加标注"), () => SetTool("标注"), "\uE710")));
        if (g.Marks.Count == 0) artwork.Children.Add(Tip(Ui.T("单击「添加标注」后在地图上连续点选，按 Esc 结束。")));
        var markFields = new List<TextBox>();
        foreach (var mark in g.Marks)
        {
            var text = Input(draft?.Marks[markFields.Count] ?? mark.Label);
            markFields.Add(text);
            text.ToolTip = new Geo(mark.Lat, mark.Lon).ToString();
            var rename = Btn(Ui.T("修改"), () => { Stash(); g.Marks[g.Marks.IndexOf(mark)] = mark with { Label = text.Text }; Changed(); });
            var remove = Destructive(Btn(Ui.T("移除"), () => { Stash(); g.Marks.Remove(mark); Changed(); }));
            artwork.Children.Add(Columns((2.5, text), (1, rename), (1, remove)));
        }
        var applyArt = IconBtn(Ui.T("应用图面"), "\uE73E", () =>
        {
            Stash(); g.Name = title.Text.Trim() == "" ? g.Name : title.Text.Trim(); g.Color = (string)((ComboBoxItem)colors.SelectedItem).Tag;
            g.UseMapTint = tint.IsChecked; g.Notes = note.Text; Changed(); Say(Ui.T("图面已更新"));
        }, true);
        applyArt.MinHeight = 44; actions.Children.Add(applyArt);
        actions.Children.Add(Equal(g.Support?Btn(Ui.T("分配支援机"),()=>AssignBrief(g,true)):Btn(Ui.T("复制到其他组"),CopyBrief),Btn(Ui.T("预览膝板"),()=>TapButton(PrintBtn),true)));
        captureEdits = () => new(name.Text, y.Text, x.Text, alt, speed, eta.Text, agl.IsChecked,
            info.Text, remark.Text, title.Text, note.Text, colors.SelectedIndex, tint.IsChecked,
            markFields.Select(box => box.Text).ToArray());
        Footer(actions); Tab(briefingPage?2:artPage ? 1 : 0);
    }
    static double Num(TextBox box, double lo, double hi)
    {
        if (!double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) || !double.IsFinite(v) || v < lo || v > hi) throw new InvalidDataException(Ui.F($"请输入 {lo} 到 {hi} 之间的数值"));
        return v;
    }
    internal void MapClick(Geo p, int move)
    {
        if (live)
        {
            if(Map.Tool=="预设航路"){TryUi(()=>AddFlightPoint(p));return;}
            if(Map.Tool is "激光地点" or "消息地点" or "特效地点")
            {
                if(!p.Valid || sending)return;
                if(Map.Tool=="激光地点"){laserPoint=p;laserTarget=null;}
                else if(Map.Tool=="消息地点"){messagePoint=p;messageTarget=null;}
                else effectPoint=p;
                SetTool("选择");LiveEditor();return;
            }
            if (Map.Tool is "放置" or "预放置") { PlaceAt(p); return; }
            if (Map.Tool != "取点") return;
            if (Map.ReplacePin>=0 && Map.ReplacePin<Map.Draft.Count)
            {
                Map.Draft[Map.ReplacePin]=p; Map.ReplacePin=-1;DraftLabel();Map.Overlay();
                Say(Ui.T("已修改航点，可继续取点。"));return;
            }
            if (Map.Draft.Count == 24) { Say(Ui.T("已选 24 个点"), true); return; }
            Map.Draft.Add(p); DraftLabel(); Map.Overlay(); return;
        }
        if (move >= 0)
        {
            if(move>=focus.Points.Count||!p.Valid)return;
            artPage = false; Stash(); var wp = focus.Points[move]; focus.Points[move] = wp with { Lat = p.Lat, Lon = p.Lon }; index = move; Changed(); return;
        }
        if (Map.Tool == "标注")
        {
            Stash(); var nearest = Map.Atlas!.Places.Towns.OrderBy(t => Pow(t.At.Lat - p.Lat, 2) + Pow(t.At.Lon - p.Lon, 2)).FirstOrDefault();
            var label = nearest != null && Nav.Inverse(nearest.At, p).Item1 < 1500 ? nearest.Name : Ui.T("标注 ") + (focus.Marks.Count + 1);
            artPage = true; focus.Marks.Add(new(p.Lat, p.Lon, label)); Changed(); DetailsScroll.ScrollToBottom(); return;
        }
        if (Map.Tool != "加点") return;
        artPage = false; Stash(); var a = focus.Points[index]; focus.Points.Insert(++index, new(p.Lat, p.Lon, "", a.Alt, a.Speed, a.Agl)); Renumber(focus); Changed();
    }
}
