using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

public partial class Main
{
    static void Renumber(Flight g)
    {
        for(int i=0;i<g.Points.Count;i++)g.Points[i]=g.Points[i] with {Number=i};
    }
    internal static T Duplicate<T>(T value)=>JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(value,Files.Json),Files.Json)!;
    static Unit WithCard(Unit u,AircraftCard card)=>u with {Card=card,Stores=card.Stations.Values.ToArray()};
    void EditCard(Unit unit,AircraftCard card,bool group)
    {
        if(!focus.Units.Contains(unit))return;
        Stash();
        for(int i=0;i<focus.Units.Count;i++)
        {
            var u=focus.Units[i];
            if(ReferenceEquals(u,unit) || group && u.Type==unit.Type)focus.Units[i]=WithCard(u,Duplicate(card));
        }
        Changed();
    }
    void BuildBrief(StackPanel box)
    {
        box.Children.Clear();
        void Put(UIElement item)=>box.Children.Add(item);
        var g=focus;
        if(g.BriefTarget && Map.Atlas!=null)BuildDestinations(box,g);
        if(g.BriefTarget && g.Units.Count>0)
        {
            var member=g.Units[Math.Clamp(FlightMember.SelectedIndex,0,g.Units.Count-1)];
            var type=BriefData.Type(member.Type);
            var card=BriefData.Card(member);
            var all=new CheckBox{Content=Ui.T("同时应用到组内同型机"),IsChecked=g.Units.Where(m=>m.Type==member.Type).All(m=>BriefData.Card(m).Key()==card.Key())};
            Put(Heading(member.Type+"    /    "+member.Name));
            if(g.Units.Count>1)
            {
                var members=Choice(g.Units,member,v=>FlightMember.SelectedItem=v);
                members.ItemTemplate=FlightMember.ItemTemplate;
                TextSearch.SetTextPath(members,"Name");Put(members);
                Put(all);
            }
            Put(Hint(Ui.T("写入 .miz 时可选择同步挂载和电台。")));
            Put(Rule());
            Put(Beside(Heading(Ui.T("挂载清单")),Link(Ui.T("配置挂载"),()=>TryUi(()=>{
                if(type==null||type.Slots.Count==0)throw new IOException(Ui.T("此型号没有可用的挂点目录，原始挂载已保留。"));
                var initial=card.Stations.Where(k=>k.Key>0).ToDictionary(k=>k.Key,k=>type.Slots.GetValueOrDefault(k.Key)?.Find(s=>s.Clsid==k.Value)
                    ??new Store(-1,k.Value,BriefData.StoreName(type,k.Key,k.Value),"",""));
                if(initial.Keys.Any(k=>!type.Slots.ContainsKey(k))||card.Stations.Keys.Any(k=>k<=0))
                    throw new IOException(Ui.T("存在未匹配的挂点。请重新导入原任务并核对模块版本。"));
                EditStores(type,initial,selected=>{
                    var next=Duplicate(card);
                    next.Stations=new(selected.ToDictionary(pair=>pair.Key,pair=>pair.Value.Clsid));next.Preset=null;
                    EditCard(member,next,all.IsChecked==true);
                });
            }))));
            if(card.Stations.Count==0)Put(Hint(Ui.T("未记录外挂")));
            foreach(var (slot,id) in card.Stations)
            {
                var item=BriefData.Info(id);
                var line=new DockPanel{Margin=new(2,2,3,2)};
                var number=LabelText(slot>0?$"{slot:00}":"—",12,true,Blue);number.Width=29;
                line.Children.Add(number);line.Children.Add(StoreArt.Badge(item,35));
                var text=BriefData.StoreName(type,slot,id);
                var label=Pair(text,item.Family+"   "+StoreArt.Short(item));
                label.Margin=new(9,0,0,0);label.ToolTip=text;line.Children.Add(label);Put(line);
            }
            Put(Hint(Ui.F($"外挂  {AircraftCard.Kg(card.PayloadMass())}    /    估重  {AircraftCard.Kg(card.Gross())}")));
            Put(Btn(Ui.T("油量、重量与防御措施"),()=>CardWeights(member,card,all.IsChecked==true)));
            Put(Rule());
            Put(Beside(Heading(Ui.T("无线电预设")),Link(Ui.T("编辑频道"),()=>RadioEditor(member,card,all.IsChecked==true))));
            Put(Hint(Ui.F($"{card.Channels.Count} 个频道    ·    ")+(card.Channels.Any(x=>x.Default)?Ui.T("含机型默认值"):Ui.T("任务 / 自定义"))));
            foreach(var radio in card.Channels.GroupBy(c=>c.Radio))
                Put(Hint(Ui.F($"电台 {radio.Key}    ")+string.Join("    ",radio.Take(3).Select(r=>$"CH{r.Channel}  {r.Frequency:0.###}"))+(radio.Count()>3?"   …":"")));
        }
        if(g.Support)
        {
            Put(Heading(Ui.T("支援机通信")));
            Put(Tip(Ui.T("这架飞机提供支援资料，不单独出膝板。可将下面的资料添加到同阵营玩家组。")));
            SupportControls(box,g);
            Put(Btn(Ui.T("添加到玩家编组"),()=>AssignBrief(g,true)));
            return;
        }
        if(!g.BriefTarget)return;
        Put(Rule());
        var support=Map.AvailableSupport().ToArray();
        Put(Beside(Heading(Ui.T("加油机与预警机")),Link(Ui.T("地图选取"),()=>{
            if(support.Length==0){Say(Ui.T("没有找到本方加油机或预警机。"),true);return;}
            SetTool("选择支援");
            Map.SupportPicked=ToggleSupport;
            Map.FrameMarkers(support.Append(g).SelectMany(f=>f.Points.Select(p=>(p.Pos,p.Alt,p.Agl))).ToArray());
        })));
        if(support.Length==0)Put(Hint(Ui.T("当前任务没有其他可用的本方支援机。")));
        foreach(var candidate in support)
        {
            var c=new CheckBox{Content=candidate.Name,ToolTip=candidate.Task+"  "+candidate.Callsign,IsChecked=g.SupportIds.Contains(candidate.Id)};
            c.Click+=(_,_)=>ToggleSupport(candidate);
            Put(c);Put(Hint(candidate.Callsign+"    "+candidate.Contact+"    "+candidate.Tacan));
        }
    }
    void ToggleSupport(Flight selected)
    {
        if(!Map.AvailableSupport().Contains(selected))return;
        Stash();
        if(!focus.SupportIds.Remove(selected.Id))focus.SupportIds.Add(selected.Id);
        SetTool("选择");briefingPage=true;Changed();
        if(focus.SupportIds.Contains(selected.Id))FitTo();
        Say(focus.SupportIds.Contains(selected.Id)?Ui.T("已加入膝板  ")+selected.Name:Ui.T("已取消支援机  ")+selected.Name);
    }
    void CardWeights(Unit u,AircraftCard card,bool all)
    {
        var area=new StackPanel{Margin=new(18)};
        var w=Dialog(Ui.T("燃油与重量"),area,550,500);
        TextBox Value(double? n)=>Input(n?.ToString("R")??"");
        var fuel=Value(card.Fuel);var empty=Value(card.Empty);var chaff=Value(card.Chaff);var flare=Value(card.Flare);var gun=Value(card.Gun);
        area.Children.Add(Equal(Caption(Ui.T("内油 kg"),fuel),Caption(Ui.T("空重 kg"),empty)));
        area.Children.Add(Equal(Caption(Ui.T("箔条"),chaff),Caption(Ui.T("热焰弹"),flare),Caption(Ui.T("机炮 %"),gun)));
        area.Children.Add(Hint(Ui.T("留空表示未知。估重为机体空重、内油和外挂重量之和，不含额外机组及任务货物。")));
        var note=Hint("");area.Children.Add(note);
        area.Children.Add(Btn(Ui.T("应用数据"),()=>{
            double? Read(TextBox t,double max,bool whole=false)
            {
                if(string.IsNullOrWhiteSpace(t.Text))return null;
                var value=Num(t,0,max);
                if(whole&&value!=Math.Floor(value))throw new IOException(Ui.T("干扰弹数量必须为整数"));
                return value;
            }
            try
            {
                var revised=Duplicate(card);
                revised.Fuel=Read(fuel,1000000);revised.Empty=Read(empty,1000000);
                revised.Chaff=Read(chaff,100000,true);revised.Flare=Read(flare,100000,true);revised.Gun=Read(gun,100);
                EditCard(u,revised,all);w.Close();
            }
            catch(Exception ex){note.Foreground=B(Hot);note.Text=ex.Message;}
        },true));
        w.ShowDialog();
    }
    void RadioEditor(Unit u,AircraftCard card,bool all)
    {
        var body=new DockPanel{Margin=new(16)};
        var w=Dialog(Ui.T("无线电频道"),body,825,735);
        var foot=new StackPanel();DockPanel.SetDock(foot,Dock.Bottom);body.Children.Add(foot);
        var feedback=Hint(Ui.T("电台号与频道号可自定义。写入任务时勾选「无线电预设」即可同步。"));foot.Children.Add(feedback);
        var header=Equal(Heading(Ui.T("电台")),Heading(Ui.T("频道")),Heading("MHz"),Heading(Ui.T("调制")),Heading(Ui.T("名称")),Heading(Ui.T("操作")));
        DockPanel.SetDock(header,Dock.Top);body.Children.Add(header);
        var lines=new StackPanel();var scroll=new ScrollViewer{Content=lines,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        body.Children.Add(scroll);
        var editors=new Dictionary<UIElement,Func<RadioPreset>>();
        void Append(RadioPreset r)
        {
            var device=Input(r.Radio.ToString());device.ToolTip=r.Device;
            var ch=Input(r.Channel.ToString());var freq=Input(r.Frequency.ToString("R"));
            var mode=Choice(new[]{"—","AM","FM"}.Append(r.Mode).Where(s=>s!="").Distinct(),r.Mode==""?"—":r.Mode,_=>{});
            var name=Input(r.Label);
            var row=Equal(device,ch,freq,mode,name);
            row.Columns=6;row.Children.Add(Btn(Ui.T("移除"),()=>{editors.Remove(row);lines.Children.Remove(row);}));
            if(r.Default)row.Background=B(Ice);
            lines.Children.Add(row);
            editors[row]=()=>{
                int Index(TextBox field,int low)=>int.TryParse(field.Text,out int v)&&v>=low&&v<10000?v:throw new IOException(Ui.T("电台和频道需为整数"));
                var channel=new RadioPreset(Index(device,1),Index(ch,0),Num(freq,0,9999),mode.SelectedItem?.ToString() is {} s && s!="—"?s:"",name.Text.Trim(),r.Device);
                return r.Default && (channel with {Default=true})==r?r:channel;
            };
        }
        foreach(var preset in card.Channels)Append(preset);
        foot.Children.Add(Equal(Btn(Ui.T("新增频道"),()=>{Append(new(1,editors.Count+1,0));scroll.ScrollToBottom();}),Btn(Ui.T("取消"),w.Close),Btn(Ui.T("应用频道"),()=>{
            try
            {
                var next=Duplicate(card);
                next.Channels=editors.Values.Select(read=>read()).OrderBy(x=>x.Radio).ThenBy(x=>x.Channel).ToList();
                if(next.Channels.GroupBy(c=>(c.Radio,c.Channel)).Any(g=>g.Count()>1))throw new IOException(Ui.T("同一电台有重复频道"));
                EditCard(u,next,all);w.Close();
            }
            catch(Exception ex){feedback.Text=ex.Message;feedback.Foreground=B(Hot);}
        },true)));
        w.ShowDialog();
    }
    internal static void CopyPages(Flight source,Flight target)
    {
        target.Points=source.Points.Select((p,i)=>p with {SourceIndex=target.Points.ElementAtOrDefault(i)?.SourceIndex}).ToList();
        target.Notes=source.Notes;target.Marks=[..source.Marks];target.Frame=source.Frame;
        target.Departure=source.Departure;target.Arrival=source.Arrival;
        target.SupportIds=source.SupportIds.Where(id=>id!=target.Id).ToList();target.Start=source.Start;
        for(int i=0;i<target.Units.Count;i++)
        {
            var dest=target.Units[i];var same=source.Units.Where(x=>x.Type==dest.Type).ToArray();
            if(same.Length>0)target.Units[i]=WithCard(dest,Duplicate(BriefData.Card(same[Math.Min(i,same.Length-1)])));
        }
    }
    void CopyBrief()
    {
        var body=new DockPanel{Margin=new(18)};var w=Dialog(Ui.T("复制膝板到其他编组"),body,570,640);
        var note=Hint(Ui.T("覆盖所选组在本工程中的航线、标注、备注和支援机选择。同型号一并复制挂载与电台，其他型号保留原配置。写入任务时可另选同步项目。"));
        DockPanel.SetDock(note,Dock.Top);body.Children.Add(note);
        var list=new StackPanel();
        var targets=doc.Mission.Groups.Where(x=>x!=focus && x.BriefTarget).ToList();
        var controls=targets.Select(x=>new CheckBox{Content=x.Name+"   ·   "+x.Team+"   ·   "+x.Units.FirstOrDefault()?.Type,Tag=x}).ToList();
        foreach(var c in controls)list.Children.Add(c);
        var apply=Btn(Ui.T("复制到选中编组"),()=>{
            var chosen=controls.Where(c=>c.IsChecked==true).Select(x=>(Flight)x.Tag).ToArray();
            if(chosen.Length==0)return;
            foreach(var target in chosen){CopyPages(focus,target);target.Selected=true;}
            dirty=true;undo.Clear();redo.Clear();Changed();w.Close();Say(Ui.F($"已复制到 {chosen.Length} 个编组"));
        },true);
        DockPanel.SetDock(apply,Dock.Bottom);body.Children.Add(apply);
        body.Children.Add(new ScrollViewer{Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});w.ShowDialog();
    }
}

public sealed partial class MapPane
{
    internal Action<Flight>? SupportPicked;
    internal IEnumerable<Flight> AvailableSupport()=>Offline?.Groups.Where(g=>g!=Active && g.Category is "plane" or "helicopter" && (Active?.Side=="custom"||g.Side==Active?.Side) && g.Support)??[];
    readonly List<(Point point,Flight flight)> supportPins=[];
    internal void PickSupport(Point point)
    {
        var hit=supportPins.OrderBy(pin=>(pin.point-point).Length).FirstOrDefault();
        if(hit.flight!=null && (hit.point-point).Length<32)SupportPicked?.Invoke(hit.flight);
    }
    readonly List<(SupportTrack route,Point[] points,int number,string tint)> supportPaths=[];
    void DrawSupportRoutes(DrawingContext dc,CameraView camera,Chart chart)
    {
        supportPins.Clear();supportPaths.Clear();
        if(Active==null || Tool!="选择支援" && Active.SupportIds.Count==0)return;
        foreach(var g in AvailableSupport())
        {
            if(!Shows(g))continue;
            int number=Active.SupportIds.IndexOf(g.Id);
            if(number<0 && Tool!="选择支援")continue;
            var points=g.Points.Select(w=>camera.Project(w.Pos,w.Agl?camera.Surface.Height(w.Pos)+w.Alt:w.Alt)).ToArray();
            var track=SupportTrack.Read(g);
            var tint=number>=0?SupportTrack.Color(Active,number):"#AB5800";
            supportPaths.Add((track,points,number,tint));
            if(number>=0)track.Draw(dc,points,tint,.68,number,background:true);
            else for(int j=1;j<points.Length;j++)chart.Segment(points[j-1],points[j],tint,true);
        }
        foreach(var (track,points,number,tint) in supportPaths)
        {
            if(number<0)continue;
            track.Draw(dc,points,tint,.68,number);
            SupportTrack.Ring(dc,points[track.Entry],tint,17);
            chart.Reserve(points[track.Entry],16);
        }
    }
    void DrawSupportLabels(DrawingContext dc,Chart chart)
    {
        foreach(var (track,points,number,tint) in supportPaths.OrderBy(s=>s.number))
        {
            var g=track.Group;
            if(Tool!="选择支援")
            {
                chart.Badge(points[track.Entry],$"S{number+1}  {track.Role}  {track.Name}",tint);
                continue;
            }
            var p=points[0];
            while(supportPins.Any(a=>(a.point-p).Length<43))p.Y+=45;
            if(p!=points[0])Line(dc,points[0],p,tint,2);
            supportPins.Add((p,g));
            SymbolPainter.DrawSymbol(dc,p,UnitSymbols.Resolve("air",g.Units.FirstOrDefault()?.Type??""),0,tint,number>=0);
            chart.Badge(p,g.Name,tint);
        }
    }
}
