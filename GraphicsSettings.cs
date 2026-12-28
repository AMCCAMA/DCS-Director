using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

public partial class Main
{
    static (TerrainQuality Quality,string Label,string Caption,string Hint)[] grades =>
    [
        (TerrainQuality.Low, Ui.T("低"), Ui.T("优先流畅"), Ui.T("使用轻量地形网格，减少显存、内存用量和停稳后的计算。")),
        (TerrainQuality.Medium, Ui.T("中"), Ui.T("均衡"), Ui.T("保留原有 3D 画质。移动时优先响应，停稳后自动细化地形和光照。")),
        (TerrainQuality.High, Ui.T("高"), Ui.T("自然细节"), Ui.T("增强山体岩层、林冠、草地和荒漠细节，使用更精细的地形网格。"))
    ];
    int GradeIndex => Array.FindIndex(grades,v=>v.Quality==Map.Graphics.Quality);
    void InitGraphics()
    {
        SceneQuality.ItemsSource=grades.Select(x=>Ui.T("3D 画质  ·  ")+x.Label).ToArray();
        SceneQuality.SelectedIndex=GradeIndex;
        SceneQuality.SelectionChanged+=(_,_) =>
        {
            if(SceneQuality.SelectedIndex is not (>=0 and <3) || SceneQuality.SelectedIndex==GradeIndex)return;
            ApplyGraphics(Map.Graphics with {Quality=grades[SceneQuality.SelectedIndex].Quality});
        };
    }
    async void ApplyGraphics(SceneProfile next)
    {
        if(next==Map.Graphics)return;
        try
        {
            var change=navigation.ApplyGraphics(next);
            SceneQuality.SelectedIndex=GradeIndex;
            await change;
            if(next!=Map.Graphics)return;
            string mode=!next.Gpu?Ui.T("CPU 渲染"):GpuTerrain.Status.Active?Ui.T("GPU 加速"):Ui.T("显卡不可用，已切回 CPU");
            Say(Ui.F($"3D 画质 · {next.Grade}    /    {mode}"),next.Gpu && !GpuTerrain.Status.Active);
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        { Say(Ui.T("画质设置未保存　")+error.Message,true); }
        SceneQuality.SelectedIndex=GradeIndex;
    }
    void ShowSettings(bool folders)
    {
        var root=new DockPanel();
        var tabs=new UniformGrid { Columns=2,Margin=new(18,12,18,4) };
        var content=new ScrollViewer { VerticalScrollBarVisibility=ScrollBarVisibility.Auto };
        DockPanel.SetDock(tabs,Dock.Top); root.Children.Add(tabs);root.Children.Add(content);
        var languages = new Border { Width = 182, Margin = new(6, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        var w = new Sheet(this, Ui.T("设置"), 690, 522, new VersionTag { Margin = new(12, 0, 0, 0) }, languages) { Body = root };
        w.SetResourceReference(TitleProperty, "Ui.Settings");
        var graphics = new Button { Tag = "\uE7F4", Name = "GraphicsTab" };
        var dirs = new Button { Tag = "\uE8B7", Name = "FoldersTab" };
        tabs.Children.Add(graphics);
        tabs.Children.Add(dirs);
        StackPanel? graphicsPage = null, folderPage = null;
        void Page(bool showFolders)
        {
            folders = showFolders;
            Accent(dirs, folders);
            Accent(graphics, !folders);
            content.Content = folders ? (folderPage ??= FolderSettings(w)) : (graphicsPage ??= GraphicsPage());
            content.ScrollToTop();
        }
        void RefreshLanguage()
        {
            var selector = Segments(["简体中文", "English"], Ui.English ? 1 : 0, index =>
            {
                if (Ui.English == (index == 1)) return;
                SwitchLanguage(index == 1);
                if (Ui.English == (index == 1)) RefreshLanguage();
            });
            selector.Margin = new Thickness(0);
            AutomationProperties.SetName(selector, "语言 / Language");
            languages.Child = selector;
            graphics.Content = Ui.T("画质与性能");
            dirs.Content = Ui.T("目录与主机插件");
            graphicsPage = folderPage = null;
            Page(folders);
        }
        graphics.Click += (_, _) => Page(false);
        dirs.Click += (_, _) => Page(true);
        RefreshLanguage();
        w.ShowDialog();
    }

    StackPanel GraphicsPage()
    {
        var page = new StackPanel { Margin = new(18, 6, 18, 12) };
        page.Children.Add(Beside(Heading(Ui.T("3D 地图画质")),Hint(Ui.T("更改自动保存"))));
        var controls=new UniformGrid{Columns=3};
        page.Children.Add(controls);
        var note=Hint("");
        note.MinHeight=23;
        page.Children.Add(note);
        var marks=new List<TextBlock>();
        void Reflect()
        {
            for(int i=0;i<grades.Length;i++)
            {
                bool picked=GradeIndex==i;
                var control=(Button)controls.Children[i];
                control.Background=B(picked?"#ECF5FF":"#FFFFFF");
                control.BorderBrush=B(picked?"#1671FC":Stroke);
                control.BorderThickness=new(picked?2:1);
                marks[i].Text=picked?"\uE73E":"";
                AutomationProperties.SetItemStatus(control,picked?Ui.T("已选择"):Ui.T("未选择"));
            }
            note.Text=grades[GradeIndex].Hint;
        }
        for(int i=0;i<grades.Length;i++)
        {
            var choice=grades[i];
            var title=LabelText(choice.Label,20,true);
            var mark=LabelText("",17,true,"#0964F4");
            mark.SetResourceReference(FontFamilyProperty,"Symbols");
            marks.Add(mark);
            var stack=new StackPanel();
            stack.Children.Add(Beside(title,mark));
            stack.Children.Add(LabelText(choice.Caption,13,false,Slate));
            var card=new Button { Content=stack,Name="Quality"+choice.Quality,Height=76,Padding=new(15,6,14,6),
                HorizontalContentAlignment=HorizontalAlignment.Stretch, ToolTip=choice.Hint };
            AutomationProperties.SetName(card,Ui.T("3D 画质")+choice.Label);
            card.Click+=(_,_)=>{ ApplyGraphics(Map.Graphics with {Quality=choice.Quality}); Reflect(); };
            controls.Children.Add(card);
        }
        Reflect();
        page.Children.Add(Rule(8));
        var on=new CheckBox { Name="GpuAcceleration", Content=Ui.T("开启 GPU 加速"),IsChecked=Map.Graphics.Gpu,FontSize=15,FontWeight=FontWeights.SemiBold };
        var cpu=Hint(Ui.F($"CPU 自动调度  ·  {SceneWorkers.Logical} 个逻辑处理器"));
        page.Children.Add(Beside(on,cpu));
        var adapters=GpuTerrain.Devices.Value;
        var choices=new List<string>{Ui.T("自动选择高性能显卡")};
        choices.AddRange(adapters.Select(d=>d.Name));
        var index=Array.FindIndex(adapters,d=>d.Id==Map.Graphics.Adapter)+1;
        if(index==0 && Map.Graphics.Adapter!=null) { index=choices.Count;choices.Add(Ui.T("已选显卡不可用")); }
        var select=new ComboBox { Name="GpuAdapter",ItemsSource=choices,SelectedIndex=index,MinHeight=36 };
        AutomationProperties.SetName(select,Ui.T("渲染显卡"));
        page.Children.Add(Columns((1,Hint(Ui.T("渲染显卡"))),(4,select)));
        var status=Hint("");
        status.LineHeight=20;
        page.Children.Add(status);
        void Refresh()
        {
            bool active=Map.Graphics.Gpu;
            var s=GpuTerrain.Status;
            on.IsChecked=active;
            select.IsEnabled=active && adapters.Length>0;
            status.Foreground=B(active && s.Reason!=null?"#A05107":active&&s.Active?"#067651":Slate);
            status.Text=!active ? Ui.T("当前由 CPU 计算地形与光照。")
                : s.Active && (Map.Graphics.Adapter==null || Map.Graphics.Adapter==s.Id)
                    ? Ui.T("正在使用　")+s.Label+"　·　DirectCompute"
                    : s.Reason==null ? Ui.T("正在准备显卡…") : Ui.T("显卡加速不可用，已切回 CPU。请选择其他显卡或重新开启。");
            status.ToolTip=s.Reason;
        }
        void Changed()
        {
            if(!page.Dispatcher.HasShutdownStarted)
                page.Dispatcher.BeginInvoke(new Action(Refresh));
        }
        select.SelectionChanged+=(_,_) =>
        {
            if(select.SelectedIndex<0 || select.SelectedIndex>adapters.Length)return;
            string? id=select.SelectedIndex==0?null:adapters[select.SelectedIndex-1].Id;
            ApplyGraphics(Map.Graphics with { Adapter=id });
            Refresh();
        };
        on.Click+=(_,_)=>{ApplyGraphics(Map.Graphics with {Gpu=on.IsChecked==true});Refresh();};
        page.Loaded += (_, _) => { GpuTerrain.Changed += Changed; Refresh(); };
        page.Unloaded += (_, _) => GpuTerrain.Changed -= Changed;
        page.Children.Add(Tip(Ui.T("GPU 可计算地形着色、自然地貌和 3D 投影。集成显卡受内存带宽影响，若切换变慢，可关闭加速。")));
        Refresh();
        return page;
    }
}
