using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

internal sealed record RangeColors(string Red="#FF313E",string Blue="#0F6CFF",int Alpha=86,
    bool ShowShadow=true,string Shadow="#FFCC00",int ShadowAlpha=76,
    bool Ground=true,int Source=3,int Target=2,bool HeightSlice=false);

internal sealed class RangeStyleEditor
{
    readonly StackPanel panel;
    readonly string? path;
    readonly Action<RangeColors> changed;
    readonly Action<string> warn;
    RangeColors style=new();
    internal UniformGrid? OpenPalette {get;private set;}

    internal RangeStyleEditor(StackPanel panel,string? path,Action<RangeColors> changed,Action<string> warn)
    {
        this.panel=panel;
        this.path=path;
        this.changed=changed;
        this.warn=warn;
        Load();
        panel.IsVisibleChanged+=(_,_)=>{if(!panel.IsVisible)ClosePalette();};
        Refresh();
        Apply(false);
    }

    static bool Valid(string? s)=>s is {Length:7} && s[0]=='#' && s.Skip(1).All(char.IsAsciiHexDigit);

    void Load()
    {
        try
        {
            if(path!=null && File.Exists(path) &&
                JsonSerializer.Deserialize<RangeColors>(File.ReadAllText(path)) is {} saved &&
                Valid(saved.Red) && Valid(saved.Blue) && saved.Alpha is >=0 and <=100)
                style=saved with {Source=saved.Source is >=0 and <=500?saved.Source:3,
                    Target=saved.Target is >=0 and <=20000?saved.Target:2,Shadow=Valid(saved.Shadow)?saved.Shadow:style.Shadow,
                    ShadowAlpha=saved.ShadowAlpha is >=0 and <=100?saved.ShadowAlpha:style.ShadowAlpha};
        }
        catch(Exception e) when(e is IOException or JsonException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning(Ui.T("射程样式读取失败，沿用默认配置。{0}"),e.Message);
        }
    }

    void Apply(bool save)
    {
        changed(style);
        if(!save || path==null)return;
        try{File.WriteAllText(path,JsonSerializer.Serialize(style));}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){warn(Ui.T("射程样式未保存  ")+e.Message);}
    }

    internal bool ClosePalette()
    {
        if(OpenPalette==null)return false;
        OpenPalette.Visibility=Visibility.Collapsed;
        OpenPalette=null;
        return true;
    }

    FrameworkElement Swatch(string title,Func<string> read,Action<string> write,UniformGrid palette)
    {
        var box=Input(read());box.MaxLength=7;box.ToolTip=Ui.T("输入 #RRGGBB 或点击色块选择");
        AutomationProperties.SetName(box,title);
        var color=new Button{Background=B(read()),Width=28,Height=28,MinHeight=0,Padding=new(0),ToolTip=title,Margin=new(5,0,3,0)};
        AutomationProperties.SetName(color,title);
        // Click fires after mouse capture is released. Keep the palette
        // inside the layer panel so no popup can dismiss on that release.
        color.Click+=(_,_) =>
        {
            bool close=palette==OpenPalette && ReferenceEquals(palette.Tag,color);
            ClosePalette();
            if(close)return;
            palette.Children.Clear();
            palette.Tag=color;
            foreach(string hex in new[]{"#FF313E","#FF8534","#FFCC00","#24BD78","#00C7DF","#0F6CFF","#A05BFF","#FFFFFF","#182943"})
            {
                var opt=new Button{Background=B(hex),Height=29,MinHeight=0,Padding=new(0),Margin=new(2),ToolTip=hex,
                    Content=hex.Equals(read(),StringComparison.OrdinalIgnoreCase)?"✓":"",
                    Foreground=B(hex is "#FFFFFF" or "#FFCC00" or "#00C7DF"?"#10223E":"#FFFFFF")};
                AutomationProperties.SetName(opt,title+" "+hex);
                opt.Click+=(_,_)=>{box.Text=hex;ClosePalette();color.Focus();};
                palette.Children.Add(opt);
            }
            OpenPalette=palette;
            palette.Visibility=Visibility.Visible;
            palette.BringIntoView();
        };
        box.TextChanged+=(_,_)=>
        {
            if(!Valid(box.Text))return;
            write(box.Text);
            color.Background=B(read());Apply(true);
        };
        box.LostKeyboardFocus+=(_,_)=>box.Text=read();
        var row=new DockPanel();row.Children.Add(color);row.Children.Add(box);
        var panel=new StackPanel();
        panel.Children.Add(Hint(title));
        panel.Children.Add(row);return panel;
    }
    FrameworkElement Transparency(string title,int value,Action<int> write)
    {
        var slider=new Slider{Minimum=0,Maximum=100,Value=value,TickFrequency=1,IsSnapToTickEnabled=true,Margin=new(4,2,4,4)};
        System.Windows.Automation.AutomationProperties.SetName(slider,title);
        var label=Hint($"{title}  {value}%");label.Width=116;
        slider.ValueChanged+=(_,_)=>{
            write((int)slider.Value);label.Text=$"{title}  {slider.Value:0}%";Apply(false);
        };
        slider.AddHandler(Mouse.PreviewMouseUpEvent,new MouseButtonEventHandler((_,_)=>Apply(true)),true);
        slider.LostKeyboardFocus+=(_,_)=>Apply(true);
        var row=new DockPanel();row.Children.Add(label);row.Children.Add(slider);
        return row;
    }
    FrameworkElement Metres(string label,int max,Func<int> read,Action<int> write)
    {
        var input=Input(read().ToString());
        input.ToolTip=Ui.F($"输入 0 至 {max} 的整数，按回车或移开焦点生效");
        void Commit()
        {
            if(int.TryParse(input.Text,out int v) && v>=0 && v<=max && v!=read())
            {
                write(v);Apply(true);
            }
            input.Text=read().ToString();
        }
        input.LostFocus+=(_,_)=>Commit();
        input.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){Commit();e.Handled=true;}};
        return Caption(label,input);
    }
    internal void Refresh()
    {
        ClosePalette();
        panel.Children.Clear();
        var sides=new UniformGrid{Rows=1,Visibility=Visibility.Collapsed,Margin=new(3)};
        var shadow=new UniformGrid{Rows=1,Visibility=Visibility.Collapsed,Margin=new(3)};
        var mode=new ComboBox{ItemsSource=new[]{Ui.T("裁剪球体 · 2D 平面投影"),Ui.T("贴地通视 · 指定目标高度")},SelectedIndex=style.HeightSlice?1:0};
        var plan=new CheckBox{Content=Ui.T("2D 显示地形裁剪"),IsChecked=style.Ground,Margin=new(3,6,3,2),
            ToolTip=Ui.T("取消勾选后，2D 只显示标称射程圆。")};
        var heights=Equal(Metres(Ui.T("地面视点高度 m"),500,()=>style.Source,v=>style=style with {Source=v}),
                          Metres(Ui.T("目标离地高度 m"),20000,()=>style.Target,v=>style=style with {Target=v}));
        heights.Visibility=style.HeightSlice?Visibility.Visible:Visibility.Collapsed;
        mode.SelectionChanged+=(_,_)=>{
            style=style with {HeightSlice=mode.SelectedIndex==1};
            heights.Visibility=style.HeightSlice?Visibility.Visible:Visibility.Collapsed;
            Apply(true);
        };
        plan.Click+=(_,_)=>{
            style=style with {Ground=plan.IsChecked==true};
            Apply(true);
        };
        panel.Children.Add(Caption(Ui.T("范围显示"),mode));
        panel.Children.Add(plan);
        panel.Children.Add(heights);
        panel.Children.Add(Equal(
            Swatch(Ui.T("红方颜色"),()=>style.Red,c=>style=style with {Red=c},sides),
            Swatch(Ui.T("蓝方颜色"),()=>style.Blue,c=>style=style with {Blue=c},sides)));
        panel.Children.Add(sides);
        panel.Children.Add(Transparency(Ui.T("范围透明度"),style.Alpha,v=>style=style with {Alpha=v}));
        var show=new CheckBox{Content=Ui.T("显示地形遮挡区"),IsChecked=style.ShowShadow,Margin=new(3,8,3,4),
            ToolTip=Ui.T("关闭后隐藏遮挡标记，地形裁剪继续生效。")};
        var controls=new StackPanel { IsEnabled=style.ShowShadow };
        controls.Children.Add(Swatch(Ui.T("遮挡区颜色"),()=>style.Shadow,c=>style=style with {Shadow=c},shadow));
        controls.Children.Add(shadow);
        controls.Children.Add(Transparency(Ui.T("遮挡区透明度"),style.ShadowAlpha,v=>style=style with {ShadowAlpha=v}));
        show.Click+=(_,_)=>{
            ClosePalette();
            style=style with {ShowShadow=show.IsChecked==true};
            controls.IsEnabled=style.ShowShadow;
            Apply(true);
        };
        panel.Children.Add(show);
        panel.Children.Add(controls);
    }
}
