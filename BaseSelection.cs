using static Director.WorkspaceWidgets;
namespace Director;

internal record BaseOption(string Key,string Label)
{
    public override string ToString()=>Label;
}
public partial class Main
{
    internal static List<BaseOption> Destinations(Atlas atlas,Mission m,Flight group)
    {
        var items=new List<BaseOption>{new("",Ui.T("不添加"))};
        items.AddRange(m.Groups.Where(g=>group.Side=="custom"||g.Side==group.Side)
            .SelectMany(g=>g.Decks).Select(s=>new BaseOption(s.Key,Ui.F($"舰船  {s.Type}  ·  {s.Name}"))));
        items.AddRange(atlas.Places.Airports.Select(a=>new BaseOption("air:"+a.Id,a.ToString())));
        foreach(var key in new[]{group.Departure,group.Arrival}.Distinct())
            if(items.All(x=>x.Key!=key))items.Add(new(key,Ui.T("任务起降点  ")+key+Ui.T("（资料缺失）")));
        return items;
    }

    void BuildDestinations(StackPanel panel,Flight g)
    {
        var options=Destinations(Map.Atlas!,doc.Mission,g);
        panel.Children.Add(Beside(Heading(Ui.T("起降机场与航母")),Link(Ui.T("分配给其他组"),()=>AssignBrief(g,false))));
        void SelectBase(string title,string key,Action<string> change)
        {
            var box=Choice(options,options.First(x=>x.Key==key),v=>{
                if(key==v.Key)return;
                Stash();change(v.Key);dirty=true;key=v.Key;
            });
            System.Windows.Automation.AutomationProperties.SetName(box,title);
            panel.Children.Add(Caption(title,box));
        }
        SelectBase(Ui.T("起飞"),g.Departure,k=>g.Departure=k);
        SelectBase(Ui.T("降落"),g.Arrival,k=>g.Arrival=k);
        panel.Children.Add(Hint(Ui.T("同一场站合为一页。选择只影响膝板，不改变任务起降位置。")));
        panel.Children.Add(Rule());
    }

    void AssignBrief(Flight g,bool single)
    {
        var targets=doc.Mission.Groups.Where(t=>t!=g && t.BriefTarget && t.Side==g.Side).OrderByDescending(t=>t.PlayerFlight).ToArray();
        var panel=new DockPanel{Margin=new(19)};
        var dialog=Dialog(single?Ui.T("添加支援机"):Ui.T("分配起降场与支援机"),panel,580,610);
        var top=new StackPanel();DockPanel.SetDock(top,Dock.Top);panel.Children.Add(top);
        top.Children.Add(Heading(g.Name));
        var bases=new CheckBox{Content=Ui.T("使用本组起降场选择"),IsChecked=!single};
        if(!single)top.Children.Add(bases);
        var helpers=new CheckBox{Content=Ui.T("追加已选加油机和预警机"),IsChecked=g.SupportIds.Count>0};
        if(!single)top.Children.Add(helpers);
        top.Children.Add(Hint(single?Ui.T("将本机呼号、联系频率、TACAN 和航线加入所选组的支援页。"):Ui.T("只调整膝板资料，保留目标组航线、挂载、频道和已有支援机。")));
        var list=new StackPanel();
        var checks=targets.Select(t=>new CheckBox{Content=$"{(t.PlayerFlight?Ui.T("玩家"):"AI")}   ·   {t.Name}    /   {t.Units.FirstOrDefault()?.Type}",Tag=t,IsChecked=t.PlayerFlight,Margin=new(5,6,3,6)}).ToList();
        foreach(var c in checks)list.Children.Add(c);
        top.Children.Add(Equal(Link(Ui.T("选中玩家组"),()=>checks.ForEach(c=>c.IsChecked=((Flight)c.Tag).PlayerFlight)),Link(Ui.T("清空"),()=>checks.ForEach(c=>c.IsChecked=false))));
        var apply=Btn(Ui.T("添加到勾选编组"),()=>{
            var chosen=checks.Where(c=>c.IsChecked==true).Select(c=>(Flight)c.Tag).ToArray();
            if(chosen.Length==0||!single&&bases.IsChecked!=true&&helpers.IsChecked!=true)return;
            foreach(var t in chosen)
            {
                Stash(t);
                if(!single && bases.IsChecked==true){t.Departure=g.Departure;t.Arrival=g.Arrival;}
                if(single||helpers.IsChecked==true)t.SupportIds=t.SupportIds.Union(single?[g.Id]:g.SupportIds).ToList();
                t.Selected=true;
            }
            Changed();dialog.Close();Say(Ui.F($"已更新 {chosen.Length} 个编组的膝板"));
        },true);
        DockPanel.SetDock(apply,Dock.Bottom);panel.Children.Add(apply);
        panel.Children.Add(new ScrollViewer{Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        dialog.ShowDialog();
    }
}
