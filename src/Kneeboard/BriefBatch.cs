namespace Director;

public partial record Book
{
    internal async Task<string> ExportEach(string folder,List<Flight> groups,string extension,string? source=null,
        MissionSync sync=MissionSync.None,Action<string>? update=null,CancellationToken ct=default)
    {
        if(extension is not (".pdf" or ".zip" or ".miz") || groups.Count==0 || groups.Any(g=>g.Support))
            throw new IOException(Ui.T("请勾选需要出图的飞行编组"));
        static string Safe(string s)=>new string(s.Select(c=>Path.GetInvalidFileNameChars().Contains(c)?'_':c).Take(72).ToArray()).Trim(' ','.');
        var stage=Path.Combine(folder,".director-"+Guid.NewGuid().ToString("N"));
        var target=Path.Combine(folder,Ui.F($"膝板 {DateTime.Now:yyyyMMdd-HHmmss-fff}"));
        Directory.CreateDirectory(stage);
        var files=new List<string>();
        try
        {
            for(int i=0;i<groups.Count;i++)
            {
                ct.ThrowIfCancellationRequested();
                var g=groups[i];
                void Report(string t)=>update?.Invoke($"{i+1} / {groups.Count}  ·  {t}");
                var file=Path.Combine(stage,$"{i+1:00} {Safe(g.Name)}{extension}");
                files.Add(file);
                if(extension==".miz")await Install(source!,file,[g],Report,ct,sync);
                else await Export(file,[g],extension==".pdf",Report,ct);
            }
            ct.ThrowIfCancellationRequested();
            Directory.Move(stage,target);
            return target;
        }
        finally
        {
            if(Directory.Exists(stage))
            {
                foreach(var file in files)if(File.Exists(file))File.Delete(file);
                Directory.Delete(stage);
            }
        }
    }
}

internal sealed class FlightPicker:Sheet
{
    internal readonly List<Flight> Result=[];
    internal FlightPicker(Preview owner,Mission mission,List<Flight> chosen):base(owner,Ui.T("勾选导出编组"),610,655)
    {
        var root=new DockPanel{Margin=new(17)};
        var list=new StackPanel();
        var items=mission.Groups.Where(g=>g.BriefTarget).OrderByDescending(g=>g.PlayerFlight)
            .Select(g=>new CheckBox{Content=Ui.F($"{(g.PlayerFlight?Ui.T("玩家"):"AI")}   /   {g.Name}   ·   {g.Units.FirstOrDefault()?.Type}    {Book.Pages(g)} 页"),
                Tag=g,IsChecked=chosen.Contains(g),Margin=new(4,7,4,7)}).ToList();
        var foot=new StackPanel();
        var status=WorkspaceWidgets.Hint("");
        var ok=WorkspaceWidgets.Btn(Ui.T("应用选择"),()=>{
            Result.AddRange(items.Where(c=>c.IsChecked==true).Select(c=>(Flight)c.Tag));
            DialogResult=true;
        },true);
        void Update()
        {
            var count=items.Count(c=>c.IsChecked==true);
            status.Text=Ui.F($"选中 {count} 个编组    ·    PDF 和 PNG 按编组分别保存");ok.IsEnabled=count>0;
        }
        foot.Children.Add(status);foot.Children.Add(WorkspaceWidgets.Equal(WorkspaceWidgets.Btn(Ui.T("取消"),Close),ok));
        DockPanel.SetDock(foot,Dock.Bottom);root.Children.Add(foot);
        var top=WorkspaceWidgets.Equal(WorkspaceWidgets.Link(Ui.T("全部玩家组"),()=>items.ForEach(c=>c.IsChecked=((Flight)c.Tag).PlayerFlight)),
            WorkspaceWidgets.Link(Ui.T("全选"),()=>items.ForEach(c=>c.IsChecked=true)),WorkspaceWidgets.Link(Ui.T("清空"),()=>items.ForEach(c=>c.IsChecked=false)));
        DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
        foreach(var box in items)
        {
            box.Checked+=(_,_)=>Update();box.Unchecked+=(_,_)=>Update();
            list.Children.Add(box);
        }
        root.Children.Add(new ScrollViewer{Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Body=root;Update();
    }
}
