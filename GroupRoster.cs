using static Director.Ink;

namespace Director;

// The filters and selection belong to the list. Navigation and live snapshot
// ownership stay with the caller, which resolves a clicked ID on the latest frame.
internal sealed class GroupRoster
{
    internal readonly record struct Summary(string Title, string Counts);
    readonly ListBox rows;
    readonly TextBox search;
    readonly ComboBox sides, kinds;
    bool rebuilding;

    internal event Action? FiltersChanged;
    internal event Action? RoutesChanged;
    internal event Action<Flight, bool>? FlightSelected;
    internal event Action<string>? LiveSelected;

    internal GroupRoster(ListBox rows, TextBox search, ComboBox sides, ComboBox kinds)
    {
        this.rows = rows;
        this.search = search;
        this.sides = sides;
        this.kinds = kinds;
        RefreshLanguage();
        search.TextChanged += (_, _) => FilterChanged();
        sides.SelectionChanged += (_, _) => FilterChanged();
        kinds.SelectionChanged += (_, _) => FilterChanged();
        rows.SelectionChanged += (_, _) =>
        {
            if (rebuilding || rows.SelectedItem is not ListBoxItem item) return;
            if (item.Tag is Flight flight) FlightSelected?.Invoke(flight, true);
            else if (item.Tag is Group group) LiveSelected?.Invoke(group.Id);
        };
    }

    void FilterChanged()
    {
        if (!rebuilding) FiltersChanged?.Invoke();
    }

    internal void RefreshLanguage()
    {
        int side = Math.Max(0, sides.SelectedIndex), kind = Math.Max(0, kinds.SelectedIndex);
        rebuilding = true;
        try
        {
            sides.ItemsSource = new[] { Ui.T("全部阵营"), Ui.T("蓝方"), Ui.T("红方"), Ui.T("中立"), Ui.T("自建") };
            kinds.ItemsSource = new[] { Ui.T("全部类型"), Ui.T("固定翼"), Ui.T("直升机"), Ui.T("地面"), Ui.T("舰船"), Ui.T("静态") };
            sides.SelectedIndex = side;
            kinds.SelectedIndex = kind;
        }
        finally { rebuilding = false; }
    }

    internal void ResetFilters()
    {
        if (search.Text.Length == 0 && sides.SelectedIndex == 0 && kinds.SelectedIndex == 0) return;
        rebuilding = true;
        try
        {
            search.Clear();
            sides.SelectedIndex = kinds.SelectedIndex = 0;
        }
        finally { rebuilding = false; }
        FilterChanged();
    }

    bool Includes(string side, string kind) =>
        (sides.SelectedIndex == 0 || side == sides.SelectedItem as string) &&
        (kinds.SelectedIndex == 0 || kind == kinds.SelectedItem as string);

    internal Summary ShowLive(Snapshot? state, string selectedId, IReadOnlyDictionary<string, UnitType>? types)
    {
        Rebuild(query =>
        {
            if (state == null) return;
            foreach (var group in state.Groups.Values)
            {
                string side = group.Side switch { "red" => Ui.T("红方"), "blue" => Ui.T("蓝方"), _ => Ui.T("中立") };
                string kind = group.Kind switch
                {
                    "air" => Ui.T("固定翼"), "helo" => Ui.T("直升机"), "ground" => Ui.T("地面"),
                    "static" => Ui.T("静态"), _ => Ui.T("舰船")
                };
                if (!Includes(side, kind)) continue;
                string pilots = group.PlayerNames;
                if (query.Length != 0)
                {
                    string text = group.Name + " " + pilots + " " + string.Join(' ', group.Members.Select(u => u.Name + " " + u.Model));
                    if (!text.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                }
                var row = new DockPanel();
                row.Children.Add(UnitSymbols.Thumbnail(group.Kind, group.Model, 32, SymbolPainter.SideColor(group.Side),
                    types?.GetValueOrDefault(group.Model)?.Attributes ?? ""));
                string description = $"{kind}    {group.Model}   × {group.Members.Count}";
                row.Children.Add(pilots == "" ? WorkspaceWidgets.Pair(group.Name, description) :
                    WorkspaceWidgets.Pair(Ui.T("玩家  ") + pilots, group.Name + "   ·   " + group.Model));
                string tip = $"{group.Name}    /    {side}   ·   {description}" + (pilots == "" ? "" : Ui.T("\n玩家  ") + pilots);
                Add(row, group, tip, group.Id == selectedId);
            }
        });
        return new(state?.Title ?? Ui.T("DCS 专用服务器"), state == null ? Ui.T("等待任务快照") :
            Ui.F($"{state.Groups.Count} 编组  /  {state.Groups.Values.Sum(g => g.Members.Count)} 单位"));
    }

    internal Summary ShowMission(Mission mission, Flight focus)
    {
        var flights = mission.Groups;
        Rebuild(query =>
        {
            foreach (var flight in flights)
            {
                if (!Includes(flight.Team, flight.Kind)) continue;
                string text = flight.Search;
                if (!text.Contains(query, StringComparison.OrdinalIgnoreCase)) continue;
                var check = new CheckBox { IsChecked = flight.Selected, Margin = new(0, 3, 8, 3) };
                check.Click += (_, _) => Toggle(check, flight, focus, flights);
                var row = new DockPanel();
                row.Children.Add(check);
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Fill = B(flight.Color), Stroke = B("#4097A4BA"), StrokeThickness = 1,
                    Width = 10, Height = 10, Margin = new(4, 0, 3, 0), ToolTip = Ui.T("图面航线颜色")
                };
                DockPanel.SetDock(dot, Dock.Right);
                row.Children.Add(dot);
                if (flight.Units.FirstOrDefault() is { } first)
                    row.Children.Add(UnitSymbols.Thumbnail(flight.Category, first.Type, 30, SymbolPainter.SideColor(flight.Side)));
                row.Children.Add(WorkspaceWidgets.Pair(flight.Name, Ui.F($"{(flight.Units.Count>0?flight.Units[0].Type:flight.Kind)}   ·   {flight.Points.Count} 航点   ·   {flight.Team}")));
                Add(row, flight, text, flight == focus);
            }
        });
        return new(mission.Title, Ui.F($"{flights.Count} 编组   /   {flights.Sum(g => g.Units.Count)} 单位   ·   已选 {flights.Count(g => g.Selected)}"));
    }

    // Removing the active route transfers focus without reframing the map.
    // The last active route cannot be unchecked.
    void Toggle(CheckBox check, Flight flight, Flight focus, List<Flight> flights)
    {
        flight.Selected = check.IsChecked == true;
        if (!flight.Selected && flight == focus)
        {
            if (flights.FirstOrDefault(f => f.Selected) is { } next)
            {
                FlightSelected?.Invoke(next, false);
                return;
            }
            check.IsChecked = flight.Selected = true;
        }
        RoutesChanged?.Invoke();
    }

    void Rebuild(Action<string> populate)
    {
        rebuilding = true;
        try
        {
            rows.Items.Clear();
            populate(search.Text.Trim());
        }
        finally { rebuilding = false; }
        if (rows.SelectedItem != null) rows.ScrollIntoView(rows.SelectedItem);
    }

    void Add(DockPanel content, object tag, string tip, bool selected)
    {
        var item = new ListBoxItem { Content = content, Tag = tag, ToolTip = tip };
        rows.Items.Add(item);
        item.IsSelected = selected;
    }
}
