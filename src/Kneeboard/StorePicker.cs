using System.Windows.Data;
using System.Windows.Media.Imaging;
using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

internal static class StoreArt
{
    static readonly Dictionary<string,ImageSource> cache=new(StringComparer.OrdinalIgnoreCase);
    static string[]? folders;
    public static ImageSource Icon(StoreInfo info)
    {
        var file=Path.GetFileName(info.Picture.Replace('\\','/'));
        var key=file+"|"+info.Category;
        if(cache.TryGetValue(key,out var icon))return icon;
        if(file!="" && !file.Contains(':') && !file.Equals("NOIMAGE.png",StringComparison.OrdinalIgnoreCase))
        {
            folders??=Gazetteer.Roots().Select(x=>Path.Combine(x,@"MissionEditor\data\images\Loadout\Weapon")).Where(Directory.Exists).ToArray();
            foreach(var dir in folders)
            {
                var path=Path.Combine(dir,file);
                if(!File.Exists(path))continue;
                try
                {
                    using var input=File.OpenRead(path);
                    var raw=BitmapFrame.Create(input,BitmapCreateOptions.IgnoreColorProfile,BitmapCacheOption.OnLoad);
                    var bmp=new FormatConvertedBitmap(raw,PixelFormats.Bgra32,null,0);
                    var stride=bmp.PixelWidth*4;
                    var pixels=new byte[stride*bmp.PixelHeight];bmp.CopyPixels(pixels,stride,0);
                    // DCS supplies an alpha mask and applies the colour in the editor.
                    for(int i=0;i<pixels.Length;i+=4){pixels[i]=99;pixels[i+1]=61;pixels[i+2]=21;}
                    var source=BitmapSource.Create(bmp.PixelWidth,bmp.PixelHeight,96,96,PixelFormats.Bgra32,null,pixels,stride);
                    source.Freeze();return cache[key]=source;
                }
                catch(Exception e)when(e is IOException or NotSupportedException or FormatException or UnauthorizedAccessException){}
            }
        }
        // Original category silhouettes for missing module art.
        var pathData=info.Category switch
        {
            "AIR-TO-AIR"=>"M31,1 L35,14 35,34 46,51 35,47 35,55 41,62 21,62 27,55 27,47 16,51 27,34 27,14Z",
            "MISSILES"=>"M31,2 Q38,7 38,15 L38,32 52,48 38,44 38,51 46,61 16,61 24,51 24,44 10,48 24,32 24,15 Q24,7 31,2Z",
            "BOMBS"=>"M31,2 C17,4 17,30 25,43 L18,60 44,60 37,43 C45,30 45,5 31,2Z",
            "ROCKETS"=>"M31,3 A28,28 0 1 0 31,59 A28,28 0 1 0 31,3 M31,14 A6,6 0 1 0 31,26 A6,6 0 1 0 31,14 M19,32 A6,6 0 1 0 19,44 A6,6 0 1 0 19,32 M43,32 A6,6 0 1 0 43,44 A6,6 0 1 0 43,32",
            "FUEL TANKS"=>"M31,1 C13,12 18,45 31,63 C44,45 49,12 31,1Z",
            "PODS"=>"M20,9 L26,3 39,3 44,10 44,53 39,60 25,60 20,53Z M24,17 L40,17 40,23 24,23Z",
            _=>"M5,8 L57,8 57,17 36,17 36,27 49,27 49,55 13,55 13,27 26,27 26,17 5,17Z"
        };
        var drawing=new DrawingImage(new GeometryDrawing(B("#153D63"),null,Geometry.Parse(pathData)));
        drawing.Freeze();return cache[key]=drawing;
    }
    public static string Short(StoreInfo info)=>string.Join("  ",new[]{info.Count>1?$"×{info.Count}":"",info.Weight.HasValue?$"{info.Weight:0.#} kg":""}.Where(x=>x!=""));
    public static Border Badge(StoreInfo? item,double size=30)=>new()
    {
        Background=B(item==null?"#F0F3F6":"#DDEFFF"),CornerRadius=new(6),Width=size,Height=size,
        Child=item==null?new TextBlock{Text="—",Foreground=B("#748397"),VerticalAlignment=VerticalAlignment.Center,HorizontalAlignment=HorizontalAlignment.Center}:
            new Image{Source=Icon(item),Margin=new(2),Stretch=Stretch.Uniform}
    };
}

public partial class Main
{
    sealed class StoreRenderer(UnitType type):IValueConverter
    {
        public object Convert(object value,Type targetType,object parameter,CultureInfo culture)
        {
            if(value is not Store store)return "";
            var info=store.Index==0?null:BriefData.Info(store.Clsid,type);
            var panel=new DockPanel {LastChildFill=true,ToolTip=store.DisplayLabel};
            var icon=StoreArt.Badge(info,25);panel.Children.Add(icon);
            var meta=LabelText(info==null?"":StoreArt.Short(info),12,false,Slate);
            DockPanel.SetDock(meta,Dock.Right);meta.Margin=new(8,0,2,0);panel.Children.Add(meta);
            var name=LabelText(store.DisplayLabel,13);name.Margin=new(9,0,0,0);name.MaxWidth=510;panel.Children.Add(name);
            return panel;
        }
        public object ConvertBack(object value,Type targetType,object parameter,CultureInfo culture)=>Binding.DoNothing;
    }
    void Loadout(UnitType type)
    {
        EditStores(type,stores,choice=>{
            if(type!=selectedType)throw new IOException(Ui.T("任务已更换，请重新配置"));
            stores=choice;LiveEditor();
        });
    }
    void EditStores(UnitType type,Dictionary<int,Store> initial,Action<Dictionary<int,Store>> apply)
    {
        var root=new DockPanel{Margin=new(18,6,18,16)};
        var w=Dialog(Ui.T("挂载配置"),root,964,Math.Clamp(470+type.Slots.Count*50,560,860));
        var title=new StackPanel{Margin=new(4,0,0,4)};
        DockPanel.SetDock(title,Dock.Top);root.Children.Add(title);
        var stats=Hint("");
        var brief=new StackPanel();
        brief.Children.Add(Heading(type.Model+"    /    "+type.Slots.Count+Ui.T(" 个挂点")));
        brief.Children.Add(stats);
        brief.Children.Add(Hint(Ui.T("点击挂点图标按类别选择，或在下方逐站选择。")));
        title.Children.Add(Beside(brief,UnitSymbols.Thumbnail(type.Kind,type.Model,98)));
        var strip=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};
        title.Children.Add(new ScrollViewer{HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalScrollBarVisibility=ScrollBarVisibility.Disabled,Content=strip});
        title.Children.Add(Rule(10));
        var foot=new StackPanel();DockPanel.SetDock(foot,Dock.Bottom);root.Children.Add(foot);
        var status=Hint(Ui.T("选择挂载后可查看详细名称、数量和重量。"));
        status.MaxHeight=56;foot.Children.Add(status);
        var buttons=Equal();foot.Children.Add(buttons);
        var rows=new StackPanel();
        root.Children.Add(new ScrollViewer{Content=rows,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled});
        var fields=new Dictionary<int,ComboBox>();
        var tiles=new Dictionary<int,Button>();
        var empty=new Store(0,"",Ui.T("空挂"),"","");
        var renderer=new StoreRenderer(type);
        var template=new FrameworkElementFactory(typeof(ContentControl));
        template.SetValue(HorizontalContentAlignmentProperty,HorizontalAlignment.Stretch);
        template.SetBinding(ContentControl.ContentProperty,new Binding{Converter=renderer});
        var style=new DataTemplate{VisualTree=template};
        Dictionary<int,Store> Selected()=>fields.Where(p=>p.Value.SelectedItem is Store{Index:not 0}).ToDictionary(p=>p.Key,p=>(Store)p.Value.SelectedItem);
        void Update()
        {
            var selected=Selected();
            if(type.StationConflict(selected,preserveImported:true) is {} conflict)
            {
                status.Text=conflict;
                status.Foreground=B(Hot);
            }
            status.ToolTip=status.Text;
            var weights=selected.Values.Select(s=>BriefData.Info(s.Clsid,type).Weight).ToList();
            stats.Text=Ui.F($"已挂载 {selected.Count} 站    ·    外挂 ")+(weights.All(n=>n!=null)?$"{weights.Sum():N1} kg":Ui.T("部分重量未知"));
            foreach(var (i,b) in tiles)
            {
                var item=selected.GetValueOrDefault(i);
                var icon=item==null?null:BriefData.Info(item.Clsid,type);
                var box=new StackPanel();
                box.Children.Add(new TextBlock{Text=$"{i:00}",TextAlignment=TextAlignment.Center,FontSize=12,Foreground=B(Slate)});
                box.Children.Add(StoreArt.Badge(icon,34));
                box.Children.Add(new TextBlock{Text=icon?.Count>1?$"×{icon.Count}":item!=null?"●":"",TextAlignment=TextAlignment.Center,FontSize=11,Foreground=B(Blue)});
                b.Content=box;b.ToolTip=Ui.F($"挂点 {i:00}  ·  {item?.DisplayLabel??Ui.T("空挂")}");
            }
        }
        foreach(var (i,options) in type.Slots)
        {
            var available=options.OrderBy(x=>x.DisplayLabel).ToList();
            var selected=initial.GetValueOrDefault(i,empty);
            if(selected.Index!=0&&!available.Contains(selected))available.Insert(0,selected);
            var cb=new ComboBox {ItemsSource=available.Prepend(empty).ToList(),SelectedItem=selected,ItemTemplate=style,
                MaxDropDownHeight=400,MinHeight=43,HorizontalContentAlignment=HorizontalAlignment.Stretch,ToolTip=selected.DisplayLabel};
            TextSearch.SetTextPath(cb,nameof(Store.DisplayLabel));
            fields[i]=cb;
            cb.SelectionChanged+=(_,_)=>{
                if(cb.SelectedItem is not Store s)return;
                status.Text=Ui.F($"挂点 {i:00}    ·    {s.DisplayLabel}    {StoreArt.Short(BriefData.Info(s.Clsid,type))}");
                cb.ToolTip=s.DisplayLabel;status.Foreground=B(Slate);Update();
            };
            void Menu(Button trigger)
            {
                var menu=new ContextMenu{PlacementTarget=trigger,Placement=System.Windows.Controls.Primitives.PlacementMode.Bottom};
                MenuItem Option(Store s)
                {
                    var m=new MenuItem{Header=renderer.Convert(s,typeof(object),null!,CultureInfo.InvariantCulture),ToolTip=s.DisplayLabel};
                    m.Click+=(_,_)=>cb.SelectedItem=s;
                    return m;
                }
                foreach(var set in available.GroupBy(s=>BriefData.Info(s.Clsid,type).Family))
                {
                    var parent=new MenuItem{Header=set.Key+"  ·  "+set.Count(),Icon=StoreArt.Badge(BriefData.Info(set.First().Clsid,type),22)};
                    foreach(var item in set)parent.Items.Add(Option(item));
                    menu.Items.Add(parent);
                }
                menu.Items.Add(new Separator());menu.Items.Add(Option(empty));menu.IsOpen=true;
            }
            var tile=new Button{Width=54,Height=79,Margin=new(2),Padding=new(2)};
            tiles[i]=tile;strip.Children.Insert(0,tile);
            tile.Click+=(_,_)=>Menu(tile);
            var category=Btn(Ui.T("分类  ▾"),()=>Menu(tile));
            category.Width=90;
            var number=LabelText(Ui.F($"挂点 {i:00}"),14,true);number.Width=76;
            var line=new DockPanel{Margin=new(4,2,8,2)};
            line.Children.Add(number);DockPanel.SetDock(category,Dock.Right);line.Children.Add(category);line.Children.Add(cb);rows.Children.Add(line);
        }
        Update();
        buttons.Children.Add(Btn(Ui.T("全部空挂"),()=>{foreach(var cb in fields.Values)cb.SelectedItem=empty;}));
        buttons.Children.Add(Btn(Ui.T("取消"),w.Close));
        buttons.Children.Add(Btn(Ui.T("应用挂载"),()=>{
            try
            {
                var selected=Selected();
                if(type.StationConflict(selected,preserveImported:true) is {} conflict)
                {
                    status.Text=conflict;status.Foreground=B(Hot);return;
                }
                apply(selected);w.Close();
            }
            catch(Exception ex){status.Text=ex.Message;status.Foreground=B(Hot);}
        },true));
        w.ShowDialog();
    }
}
