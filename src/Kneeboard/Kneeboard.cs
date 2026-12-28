using System.IO.Compression;
using System.Text;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using static System.Math;
using static Director.Ink;
namespace Director;

public partial record Book(Atlas Atlas, Mission Mission, string Style, bool Names, bool Houses, bool Statics)
{
    internal TargetDisplay TargetFilter {get;init;}=new();
    public static int Pages(Flight f) => CountFor(f);
    public async Task<BitmapSource> Render(Flight f, int page, CancellationToken ct = default)
    {
        var sheet=Layout(f).ElementAt(page);
        if(sheet.BaseKey.StartsWith("air:"))await PrepareDiagram(sheet.BaseKey,ct);
        var support=Support(f);
        var view = f.Frame is { } frame ? new View(new(Nav.FromY(frame.Y), (frame.X - .5) * 360), Clamp(1424d * 40075016 * Cos(Nav.FromY(frame.Y) * Nav.Rad) / frame.Scale, 300, 1700000))
            : View.Fit(f.Points.Select(p => p.Pos).Concat(f.Marks.Select(m => new Geo(m.Lat, m.Lon))).Concat(support.SelectMany(g=>g.Points.Select(p=>p.Pos))));
        Terrain? scene = page == 0 ? await Task.Run(() => Terrain.Build(Atlas, view, false, Style, Houses, 1537, ct), ct) : null;
        ct.ThrowIfCancellationRequested();
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            void Rect(int x, int y, int w, int h, string c) => dc.DrawRectangle(B(c), null, new(x, y, w, h));
            Rect(0, 0, 1536, 2048, Back);
            Rect(0, 0, 1536, 12, f.Color);
            Text(dc, App.DisplayName + "      •      " + Mission.Theatre.ToUpperInvariant(), 60, 46, 27, f.Color, true, 1010);
            Text(dc, $"{page + 1:00}     {sheet.Title}", 1160, 42, 34, White, true);
            Text(dc, f.Name, 57, 93, 61, White, true, 1414);
            Text(dc, $"{Mission.Title}     /     {f.Caption}      /      {string.Join(" · ", f.Units.Select(u => u.Type).Distinct().Take(3))}", 60, 191, 27, Muted, false, 1416);
            var legs = f.Plan();
            if (scene != null)
            {
                dc.PushTransform(new TranslateTransform(60, 262)); dc.PushClip(new RectangleGeometry(new(0, 0, 1416, 1416)));
                var cam = new CameraView(view, 1416, 1416, 0, PI / 2, 1, scene.Data);
                var chart = new Chart(dc, cam, view, 1416, 1416, 2.1, scene);
                chart.Ground(Style);
                if (Statics) foreach (var group in Mission.Groups.Where(g => g.Category == "static"))
                    foreach (var unit in group.Units)
                    {
                        if (unit.Location is not { } pos || !TargetFilter.Allows(group.Side,group.Category,unit.Type)) continue;
                        var p=cam.Project(pos);
                        if (p.X is < -24 or > 1440 || p.Y is < -24 or > 1440) continue;
                        SymbolPainter.DrawSymbol(dc,p,UnitSymbols.Resolve("static",unit.Type),unit.Course??0,SymbolPainter.SideColor(group.Side));
                    }
                SupportMap(dc,chart,cam,f,support);
                chart.Runways(Atlas.Places, Names); chart.Towns(Atlas.Places, Names); chart.ScaleBar(Mission.Print.Nautical);
                Rect(1326, 22, 68, 85, "#CE0A1421"); Text(dc, "N", 1346, 24, 35, White, true); Text(dc, "↑", 1344, 58, 30, Aqua, true);
                dc.Pop(); dc.Pop();
                if(support.Length==0)
                    Text(dc, Ui.F($"{scene.DisplaySource}   /   图宽 {Mission.Print.Distance(view.Width)}"),60,1698,26,Muted,false,1420);
                else
                {
                    Line(dc,new(62,1719),new(132,1719),f.Color,7);
                    Text(dc,Ui.T("本组航线"),150,1699,27,f.Color,true);
                    dc.DrawLine(new Pen(B(Gold),7){DashStyle=new DashStyle([3,1.5],0)},new(315,1719),new(404,1719));
                    Text(dc,Ui.F($"支援航线 × {support.Length}"),425,1699,27,White,true);
                    SupportTrack.Ring(dc,new(690,1719),Gold,15);
                    Text(dc,Ui.T("循环入口 / 盘旋锚点 / 航路参考点"),728,1699,26,White);
                    Text(dc,Ui.T("图宽 ")+Mission.Print.Distance(view.Width),1228,1699,25,Muted,false,243);
                }
                if (Style == "sat") Text(dc, "Esri · Vantor · Earthstar Geographics · GIS User Community", 60, 1739, 23, Muted);
            }
            else Body(dc,f,sheet);
            Rect(60, 1791, 1416, 3, "#234053");
            Text(dc, Ui.F($"全程   {Mission.Print.Distance(legs[^1].Total)}       预计用时   {Nav.Time(legs[^1].T - legs[0].T)}       出发   {Mission.ClockAt(legs[0].T,true)}"), 60, 1818, 32, White, true, 1400);
            var notes = Label(f.Notes.Replace("\r", "").Replace("\n", "  "), 28, Muted); notes.MaxTextWidth = 1400; notes.MaxLineCount = 2; notes.Trimming = TextTrimming.CharacterEllipsis;
            dc.DrawText(notes, new(60, 1882));
            Text(dc, Ui.T("DCS 模拟飞行     /     ") + App.DisplayName, 60, 1982, 23, f.Color, true);
            Text(dc, $"{page + 1:00}   /   {Pages(f):00}", 1333, 1975, 27, White, true);
        }
        var b = new RenderTargetBitmap(1536, 2048, 96, 96, PixelFormats.Pbgra32); b.Render(visual); b.Freeze(); return b;
    }
    public async Task Export(string path, List<Flight> groups, bool pdf, Action<string>? update = null, CancellationToken ct = default)
    {
        groups=groups.Where(g=>!g.Support).ToList();
        if(groups.Count==0)throw new IOException(Ui.T("请先选择接收膝板的编组"));
        if (!path.EndsWith(pdf ? ".pdf" : ".zip", StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(Ui.T("文件扩展名不匹配"));
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = File.Create(tmp))
            {
                using var zip = pdf ? null : new ZipArchive(stream, ZipArchiveMode.Create, true);
                var writer = pdf ? new ImagePdf(stream, groups.Sum(Pages)) : null;
                int number = 0;
                foreach (var f in groups) for (int i = 0; i < Pages(f); i++)
                    {
                        ct.ThrowIfCancellationRequested(); update?.Invoke(Ui.F($"正在生成 {f.Name}  ·  {i + 1}/{Pages(f)}"));
                        var bmp = await Render(f, i, ct);
                        int seq = ++number;
                        await Task.Run(() =>
                        {
                            if (writer != null) writer.Page(bmp);
                            else
                            {
                                var e = zip!.CreateEntry($"KNEEBOARD/IMAGES/Director-{seq:0000}.png", CompressionLevel.NoCompression);
                                using var buffer = new MemoryStream(); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp)); png.Save(buffer);
                                using var dest = e.Open(); buffer.WriteTo(dest);
                            }
                        }, ct);
                    }
                writer?.Finish();
            }
            ct.ThrowIfCancellationRequested(); File.Move(tmp, path, true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}

sealed class ImagePdf
{
    readonly Stream output;
    readonly List<long> offsets = [0];
    void Emit(string v) => output.Write(Encoding.ASCII.GetBytes(v));
    void Obj(string body) { offsets.Add(output.Position); Emit($"{offsets.Count - 1} 0 obj\n{body}"); }
    public ImagePdf(Stream stream, int count)
    {
        output = stream;
        Emit("%PDF-1.4\n"); Obj("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        Obj($"<< /Type /Pages /Count {count} /Kids [ {string.Join(" ", Enumerable.Range(0, count).Select(k => $"{3 + 3 * k} 0 R"))} ] >>\nendobj\n");
    }
    public void Page(BitmapSource image)
    {
        int id = offsets.Count;
        Obj($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 576 768] /Resources << /XObject << /I {id + 2} 0 R >> >> /Contents {id + 1} 0 R >>\nendobj\n");
        string data = "q 576 0 0 768 0 0 cm /I Do Q\n";
        Obj($"<< /Length {data.Length} >>\nstream\n{data}endstream\nendobj\n");
        var jpeg = new JpegBitmapEncoder { QualityLevel = 95 }; jpeg.Frames.Add(BitmapFrame.Create(image));
        using var ms = new MemoryStream(); jpeg.Save(ms);
        Obj($"<< /Type /XObject /Subtype /Image /Width 1536 /Height 2048 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {ms.Length} >>\nstream\n");
        ms.WriteTo(output); Emit("\nendstream\nendobj\n");
    }
    public void Finish()
    {
        var start = output.Position; Emit($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var f in offsets.Skip(1)) Emit($"{f:0000000000} 00000 n \n");
        Emit($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
    }
}

public sealed class Preview : Sheet
{
    internal readonly Image PageImage=new(){ Stretch=Stretch.Uniform };
    readonly ComboBox combo=new();
    readonly TextBlock info=WorkspaceWidgets.Hint("");
    readonly TextBlock summary=WorkspaceWidgets.Hint("");
    readonly TextBlock pageTitle=WorkspaceWidgets.Heading(Ui.T("01   航线图"));
    readonly TextBlock position=WorkspaceWidgets.Hint("");
    readonly CheckBox all=new(){Content=Ui.T("全部勾选组"),IsChecked=true};
    readonly Button previous,next,cancel,png,pdf,miz,choose;
    readonly ComboBox chapter=new();
    readonly StackPanel unitSwitches=new(){Orientation=Orientation.Horizontal};
    bool switching;
    readonly List<Flight> flights;
    readonly Book book;
    int index;
    bool exporting;
    CancellationTokenSource? work;
    public Preview(Main owner,Atlas atlas,List<Flight> list,Flight focus,Mission m,string style,bool names,bool houses,bool statics)
        :base(owner,Ui.T("膝板预览"),1100,960)
    {
        MinWidth=Min(774,Width);MinHeight=Min(500,Height);
        Subtitle.Text="1536 × 2048    ";
        flights=list.Where(f=>f.BriefTarget).ToList();
        if(flights.Count==0)flights.AddRange(m.Groups.Where(f=>f.BriefTarget&&f.PlayerFlight));
        if(flights.Count==0)flights.AddRange(m.Groups.Where(f=>f.BriefTarget).Take(1));
        book=new(atlas,m,style,names,houses,statics){TargetFilter=owner.Map.Targets};
        var root=new DockPanel {Margin=new(20,16,20,20)};
        var tools=new StackPanel{Margin=new(0,0,5,0)};
        var side=new ScrollViewer{Content=tools, VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Width=340,Margin=new(22,0,0,0)};
        DockPanel.SetDock(side,Dock.Right);root.Children.Add(side);
        RenderOptions.SetBitmapScalingMode(PageImage,BitmapScalingMode.HighQuality);
        root.Children.Add(new Border{Child=PageImage,Background=B("#E7EDF5"),CornerRadius=new(15),Padding=new(14)});
        Body=root;
        combo.ItemsSource=flights;combo.SelectedItem=flights.Contains(focus)?focus:flights.FirstOrDefault();
        combo.SelectionChanged+=(_,_)=>{index=0;ShowPage();};
        tools.Children.Add(WorkspaceWidgets.Heading(Ui.T("预览编组")));tools.Children.Add(combo);tools.Children.Add(WorkspaceWidgets.Rule(20));
        tools.Children.Add(WorkspaceWidgets.Beside(pageTitle,position));
        tools.Children.Add(chapter);
        chapter.SelectionChanged+=(_,_)=>{if(!switching&&chapter.SelectedIndex>=0 && chapter.SelectedIndex!=index){index=chapter.SelectedIndex;ShowPage();}};
        previous=WorkspaceWidgets.IconBtn(Ui.T("上一页"),"\uE76B",()=>{index--;ShowPage();});
        next=WorkspaceWidgets.IconBtn(Ui.T("下一页"),"\uE76C",()=>{index++;ShowPage();});
        tools.Children.Add(WorkspaceWidgets.Equal(previous,next));tools.Children.Add(WorkspaceWidgets.Rule(20));
        tools.Children.Add(WorkspaceWidgets.Heading(Ui.T("页面单位")));
        void Switch(string title,bool value,Action<bool> change)
        {
            var item=new CheckBox{Content=title,IsChecked=value};
            item.Click+=(_,_)=>{change(item.IsChecked==true);ShowPage();};
            unitSwitches.Children.Add(item);
        }
        Switch(Ui.T("英尺 ft"),m.Print.Feet,b=>m.Print.Feet=b);
        Switch(Ui.T("节 kt"),m.Print.Knots,b=>m.Print.Knots=b);
        Switch(Ui.T("海里 NM"),m.Print.Nautical,b=>m.Print.Nautical=b);
        tools.Children.Add(unitSwitches);
        var zulu=new CheckBox{Content=Ui.T("祖鲁时间 Z   /   当地 ")+Mission.ZoneName(m.ZoneMinutes),IsChecked=m.Print.Zulu};
        zulu.Click+=(_,_)=>{m.Print.Zulu=zulu.IsChecked==true;ShowPage();};
        tools.Children.Add(zulu);tools.Children.Add(WorkspaceWidgets.Rule(15));
        unitSwitches.IsEnabledChanged+=(_,_)=>zulu.IsEnabled=unitSwitches.IsEnabled;
        choose=WorkspaceWidgets.Link(Ui.T("勾选导出编组"),()=>{
            var picker=new FlightPicker(this,m,flights);
            if(picker.ShowDialog()!=true)return;
            var current=combo.SelectedItem as Flight;
            combo.ItemsSource=null;flights.Clear();flights.AddRange(picker.Result);
            all.IsChecked=true;combo.ItemsSource=flights;
            combo.SelectedItem=current!=null&&flights.Contains(current)?current:flights.First();
            RefreshButtons();
        });
        tools.Children.Add(WorkspaceWidgets.Beside(WorkspaceWidgets.Heading(Ui.T("导出范围")),choose));tools.Children.Add(all);tools.Children.Add(summary);
        all.Click+=(_,_)=>RefreshButtons();
        png=WorkspaceWidgets.IconBtn(Ui.T("PNG 压缩包"),"\uE896",()=>Output(false),true);
        pdf=WorkspaceWidgets.IconBtn(Ui.T("导出 PDF"),"\uE8A5",()=>Output(true));
        pdf.Foreground=B("#0964F4");pdf.Background=B("#E1EFFF");pdf.BorderThickness=new(0);
        miz=WorkspaceWidgets.Btn(Ui.T("写入任务  .miz"),WriteMission);
        cancel=WorkspaceWidgets.Btn(Ui.T("取消导出"),()=>work?.Cancel());
        tools.Children.Add(WorkspaceWidgets.Rule(18));
        foreach(var b in new[]{pdf,miz,png,cancel}){b.MinHeight=44;b.Margin=new(3,5,3,5);tools.Children.Add(b);}
        tools.Children.Add(info);tools.Children.Add(WorkspaceWidgets.Rule(15));
        tools.Children.Add(WorkspaceWidgets.Hint(Ui.T("多选时 PDF 和 PNG 将分别按组保存。PNG 位于压缩包的 KNEEBOARD/IMAGES。")));
        tools.Children.Add(WorkspaceWidgets.Hint(Ui.T("写入时可选同步挂载、无线电和航路，再另存任务或备份更新原件。DCS 按机型共享页面，同型不同组通过页眉区分。")));
        Loaded+=(_,_)=>ShowPage();
        Closing+=(_,e)=>{work?.Cancel();if(exporting)e.Cancel=true;};
        Closed+=(_,_)=>work?.Dispose();
    }
    void RefreshButtons()
    {
        if(combo.SelectedItem is not Flight g)return;
        int pages=Book.Pages(g);
        index=Clamp(index,0,pages-1);
        switching=true;
        chapter.ItemsSource=Book.Layout(g).Select((p,i)=>$"{i+1:00}  {p.Title}"+(p.Radio>0?Ui.F($"  ·  电台 {p.Radio}"):"")+(p.Aircraft!=null?$"  ·  {p.Members}":"")).ToList();
        chapter.SelectedIndex=index;switching=false;
        position.Text=$"{index+1} / {pages}";
        pageTitle.Text=$"{index+1:00}    "+Book.Layout(g).ElementAt(index).Title;
        summary.Text=all.IsChecked==true?Ui.F($"{flights.Count} 个编组   /   共 {flights.Sum(Book.Pages)} 页"):Ui.F($"当前编组   /   共 {pages} 页");
        previous.IsEnabled=!exporting&&index>0;next.IsEnabled=!exporting&&index<pages-1;
        choose.IsEnabled=combo.IsEnabled=chapter.IsEnabled=unitSwitches.IsEnabled=miz.IsEnabled=png.IsEnabled=pdf.IsEnabled=all.IsEnabled=!exporting;
        cancel.IsEnabled=exporting;
    }
    CancellationToken Restart()
    {
        work?.Cancel();work?.Dispose();work=new();return work.Token;
    }
    async void WriteMission()
    {
        if(exporting || combo.SelectedItem is not Flight g)return;
        var source=book.Mission.Source;
        if(source==null || !File.Exists(source))
        {
            var open=new OpenFileDialog{Title=Ui.T("选择原始任务"),Filter=Ui.T("DCS 任务|*.miz")};
            if(open.ShowDialog(this)!=true)return;
            source=open.FileName;
            try
            {
                var original=Files.Open(source).Mission;
                if(original.Theatre!=book.Mission.Theatre)
                    throw new IOException(Ui.T("任务战区与膝板工程不一致"));
            }
            catch(Exception ex){info.Text=ex.Message;return;}
        }
        List<Flight> selected=all.IsChecked==true?flights:[g];
        var dialog=new SyncDialog(this,selected);
        if(dialog.ShowDialog()!=true)return;
        if(dialog.Separate){await Batch(selected,".miz",source,dialog.Selected);return;}
        var save=new SaveFileDialog{Title=Ui.T("选择新文件名，或选择原任务进行备份更新"),Filter=Ui.T("DCS 任务|*.miz"),
            InitialDirectory=Path.GetDirectoryName(source),FileName=Path.GetFileNameWithoutExtension(source)+Ui.T("-膝板.miz")};
        if(save.ShowDialog(this)!=true)return;
        if(string.Equals(source,save.FileName,StringComparison.OrdinalIgnoreCase) &&
            MessageBox.Show(this,Ui.F($"将先备份原任务，再写入 {selected.Count} 个编组的膝板。\n{dialog.Description}\n继续吗？"),Ui.T("写入原任务"),MessageBoxButton.YesNo,MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        exporting=true;var token=Restart();RefreshButtons();
        try
        {
            var backup=await book.Install(source,save.FileName,selected,t=>info.Text=t,token,dialog.Selected);
            info.Text=dialog.Description+Ui.T("\n已写入 ")+save.FileName+(backup==null?"":Ui.T("\n备份 ")+backup);
        }
        catch(OperationCanceledException){info.Text=Ui.T("已取消写入");}
        catch(Exception ex){info.Text=ex.Message;}
        finally{exporting=false;RefreshButtons();}
    }
    async Task Batch(List<Flight> selected,string extension,string? source=null,MissionSync sync=MissionSync.None)
    {
        var folder=new OpenFolderDialog{Title=Ui.F($"选择保存位置，每组生成独立 {extension} 文件")};
        if(folder.ShowDialog(this)!=true)return;
        exporting=true;var token=Restart();RefreshButtons();
        try
        {
            var dir=await book.ExportEach(folder.FolderName,selected,extension,source,sync,t=>info.Text=t,token);
            info.Text=Ui.F($"已分组导出 {selected.Count} 份文件\n{dir}");
        }
        catch(OperationCanceledException){info.Text=Ui.T("已取消批量导出");}
        catch(Exception ex){info.Text=ex.Message;}
        finally{exporting=false;RefreshButtons();}
    }
    async void Output(bool asPdf)
    {
        if(exporting || combo.SelectedItem is not Flight g)return;
        if(all.IsChecked==true&&flights.Count>1){await Batch(flights,asPdf?".pdf":".zip");return;}
        var d=new SaveFileDialog{FileName=App.DisplayName,Filter=asPdf?"PDF|*.pdf":"PNG ZIP|*.zip"};
        if(d.ShowDialog(this)!=true)return;
        exporting=true;var token=Restart();RefreshButtons();
        try
        {
            await book.Export(d.FileName,[g],asPdf,s=>info.Text=s,token);
            info.Text=Ui.T("已保存   ")+d.FileName;
        }
        catch(OperationCanceledException){info.Text=Ui.T("已取消导出");}
        catch(Exception ex){info.Text=ex.Message;}
        finally{exporting=false;RefreshButtons();}
    }
    async void ShowPage()
    {
        if(exporting || combo.SelectedItem is not Flight g)return;
        var token=Restart();RefreshButtons();info.Text=Ui.T("正在生成预览…");
        try
        {
            var image=await book.Render(g,index,token);
            if(!token.IsCancellationRequested){PageImage.Source=image;info.Text="";}
        }
        catch(OperationCanceledException) { }
        catch(Exception ex){if(!token.IsCancellationRequested)info.Text=ex.Message;}
    }
}
