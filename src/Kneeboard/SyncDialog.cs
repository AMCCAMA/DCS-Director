namespace Director;

internal sealed class SyncDialog : Sheet
{
    readonly CheckBox separate=new(){Content=Ui.T("每组单独另存一份 .miz"),IsChecked=true};
    internal bool Separate=>separate.IsChecked==true;
    readonly List<(CheckBox button,MissionSync flag,string name)> options=[];
    internal MissionSync Selected=>options.Where(o=>o.button.IsChecked==true)
        .Aggregate(MissionSync.None,(flags,o)=>flags|o.flag);
    internal string Description=>Selected==MissionSync.None?Ui.T("仅写入膝板，保留原任务参数。"):
        Ui.T("同步项目　")+string.Join("、",options.Where(o=>o.button.IsChecked==true).Select(o=>o.name));

    internal SyncDialog(Preview owner,List<Flight> selected):base(owner,Ui.T("写入任务"),575,selected.Count>1?784:700)
    {
        var aircraft=selected.Where(MissionEdit.Aircraft).ToList();
        var body=new DockPanel{Margin=new(23,15,23,20)};
        var summary=WorkspaceWidgets.Hint("");
        var proceed=WorkspaceWidgets.Btn(Ui.T("继续另存"),()=>DialogResult=true,true);
        var foot=new StackPanel();
        foot.Children.Add(WorkspaceWidgets.Rule(14));
        foot.Children.Add(summary);
        foot.Children.Add(WorkspaceWidgets.Equal(WorkspaceWidgets.Btn(Ui.T("取消"),Close),proceed));
        DockPanel.SetDock(foot,Dock.Bottom);body.Children.Add(foot);
        var panel=new StackPanel();
        body.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Body=body;
        void Update()
        {
            summary.Text=Description;
            proceed.Content=Selected==MissionSync.None?Ui.T("仅写膝板"):Ui.T("写入膝板并同步");
        }
        void Option(string label,MissionSync flag,string detail)
        {
            var box=new CheckBox{Content=label,IsChecked=false,IsEnabled=aircraft.Count>0,
                FontSize=16,FontWeight=FontWeights.SemiBold,Margin=new(3,10,0,3)};
            options.Add((box,flag,label));
            box.Checked+=(_,_)=>Update();box.Unchecked+=(_,_)=>Update();
            panel.Children.Add(box);
            var hint=WorkspaceWidgets.Hint(detail);hint.Margin=new(27,2,5,8);panel.Children.Add(hint);
        }
        panel.Children.Add(WorkspaceWidgets.Heading(Ui.F($"膝板   /   {selected.Count} 个编组")));
        panel.Children.Add(WorkspaceWidgets.Hint(string.Join("、",selected.Take(5).Select(g=>g.Name))+(selected.Count>5?Ui.T(" 等"):"")));
        separate.IsChecked=selected.Count>1;
        if(selected.Count>1)
        {
            panel.Children.Add(separate);
            panel.Children.Add(WorkspaceWidgets.Hint(Ui.T("取消勾选可一次写入同一任务。DCS 中同机型共享页面，按编组页眉区分。")));
        }
        panel.Children.Add(WorkspaceWidgets.Rule(16));
        panel.Children.Add(WorkspaceWidgets.Heading(Ui.F($"同步到任务   /   {aircraft.Count} 个飞行编组")));
        panel.Children.Add(WorkspaceWidgets.Hint(Ui.T("只同步已勾选的项目。另存为新任务，或先备份再更新原件。")));
        Option(Ui.T("飞机挂载"),MissionSync.Payload,Ui.T("逐机更新武器、内油、机炮和干扰弹。空重和留空的数值不写入。"));
        Option(Ui.T("无线电预设"),MissionSync.Radio,Ui.T("逐机更新频道、频率、调制和名称。保留编组通话频率。"));
        Option(Ui.T("航路点"),MissionSync.Route,Ui.T("同步增删、位置、名称、高度、速度和时间。信息与备注仅显示在膝板上，不改变 AI 动作。"));
        var count=aircraft.SelectMany(g=>g.SupportIds).Distinct().Count();
        if(count>0)Option(Ui.T("支援机通信"),MissionSync.Support,Ui.F($"同步所选膝板关联的 {count} 个支援编组的呼号、联系频率、调制和 TACAN。共用同一支援机的编组都会受影响。"));
        Update();
    }
}
