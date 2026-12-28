using static Director.Ink;
using static System.Math;
namespace Director;

public partial record Book
{
    internal record Page(string Key,int Start=0,Unit? Aircraft=null,string Members="",int Radio=0,string BaseKey="")
    {
        internal string Title => Ui.T(Key);
    }
    static IEnumerable<(Leg leg,string remark,bool continuation)> Lines(Flight f)
    {
        foreach(var leg in f.Plan())
        {
            var lines=new List<string>();
            foreach(var text in leg.P.Remark.Replace("\r","").Split('\n'))
            {
                if(text.Length==0)lines.Add("");
                var chars=System.Globalization.StringInfo.GetTextElementEnumerator(text);
                var line="";int count=0;
                while(chars.MoveNext())
                {
                    if(count==14){lines.Add(line);line="";count=0;}
                    line+=chars.GetTextElement();count++;
                }
                if(count>0)lines.Add(line);
            }
            for(int n=0;n<lines.Count;n+=4)yield return (leg,string.Join("\n",lines.Skip(n).Take(4)),n!=0);
        }
    }
    internal static IEnumerable<Page> Layout(Flight f)
    {
        if(f.Support)yield break;
        yield return new("航线图");
        int n=Lines(f).Count();
        for(int i=0;i<n;i+=10)yield return new("航路表",i);
        if(f.Category is "plane" or "helicopter")
        {
            var configs=f.Units.Where(u=>u.Card!=null || u.Stores?.Length>0).GroupBy(u=>(u.Type,BriefData.Card(u).Key()));
            foreach(var members in configs)
            {
                var unit=members.First();
                var card=BriefData.Card(unit);
                var names=members.Count()==f.Units.Count?Ui.F($"全组通用   /   {members.Count()} 架"):string.Join("  ·  ",members.Select(u=>u.Name));
                int stations=Slots(unit).Length;
                for(int i=0;i<Max(stations,1);i+=12)yield return new("飞机挂载",i,unit,names);
                if(card.Channels.Count==0)yield return new("无线电",0,unit,names);
                else if(card.Channels.GroupBy(c=>c.Radio).Count()==2 && card.Channels.GroupBy(c=>c.Radio).All(x=>x.Count()<=20))
                    yield return new("无线电",0,unit,names,-1);
                else foreach(var chunk in card.Channels.GroupBy(c=>c.Radio))
                    for(int i=0;i<chunk.Count();i+=32)yield return new("无线电",i,unit,names,chunk.Key);
            }
        }
        for(int i=0;i<f.SupportIds.Count;i+=4)yield return new("支援机",i);
        foreach(var key in new[]{f.Departure,f.Arrival}.Where(k=>k!="").Distinct())
            yield return new(f.Departure==f.Arrival?"起降场":key==f.Departure?"起飞场":"降落场",0,BaseKey:key);
    }
    static int[] Slots(Unit u)=>BriefData.Card(u).Stations.Keys.Concat(BriefData.Type(u.Type)?.Slots.Keys.AsEnumerable()??[]).Distinct().Order().ToArray();
    internal static int CountFor(Flight f)=>Layout(f).Count();
    Flight[] Support(Flight f)=>f.SupportIds.Select(id=>Mission.Groups.FirstOrDefault(g=>g.Id==id)).OfType<Flight>().ToArray();
    void SupportMap(DrawingContext dc,Chart chart,CameraView camera,Flight f,Flight[] support)
    {
        var tracks=support.Select((g,i)=>(route:SupportTrack.Read(g),tint:SupportTrack.Color(f,i),
            pts:g.Points.Select(p=>camera.Project(p.Pos)).ToArray())).ToArray();
        for(int i=0;i<tracks.Length;i++)
        {
            var (route,tint,pts)=tracks[i];
            route.Draw(dc,pts,tint,1,i,background:true);
            chart.KeepRouteClear(pts);
            if(route.Loop)chart.KeepRouteClear([pts[route.End],pts[route.Entry]]);
        }
        var markers=new List<(Point position,string label,string color)>();
        for(int i=0;i<tracks.Length;i++)
        {
            var (route,tint,pts)=tracks[i];
            route.Draw(dc,pts,tint,1,i);
            markers.Add((pts[route.Entry],$"S{i+1}   {route.Role}   {route.Name}",tint));
        }
        foreach(var marker in markers)SupportTrack.Ring(dc,marker.position,marker.color,34);
        if(support.Length>0)chart.KeepRouteClear(f.Points.Select(p=>camera.Project(p.Pos)).ToArray());
        chart.Route(f);
        foreach(var marker in markers)chart.SupportLabel(marker.position,marker.label,marker.color);
    }
    void Body(DrawingContext dc,Flight f,Page page)
    {
        var units=Mission.Print;
        void Rect(double x,double y,double width,double h,string fill,double radius=0)=>
            dc.DrawRoundedRectangle(B(fill),null,new(x,y,width,h),radius,radius);
        void T(string s,double x,double y,double size,double w,string color=White,bool bold=false)=>Text(dc,s,x,y,size,color,bold,w);
        void Wrap(string s,double x,double y,double width,double size,int lines,string colour=White)
        {
            var text=Label(s,size,colour);
            text.MaxTextWidth=width;text.MaxLineCount=lines;text.LineHeight=size*1.33;
            text.Trimming=TextTrimming.CharacterEllipsis;dc.DrawText(text,new(x,y));
        }
        void Headers(int y,int[] columns,params string[] captions)
        {
            Rect(60,y,1416,68,"#1A3646",10);
            for(int i=0;i<columns.Length;i++)T(captions[i],columns[i],y+15,25, (i+1<columns.Length?columns[i+1]:1474)-columns[i]-3,Aqua,true);
        }
        void Image(ImageSource picture,Rect box)
        {
            var scale=Min(box.Width/Max(1,picture.Width),box.Height/Max(1,picture.Height));
            var w=picture.Width*scale;var h=picture.Height*scale;
            dc.DrawImage(picture,new(box.X+(box.Width-w)/2,box.Y+(box.Height-h)/2,w,h));
        }
        if(page.BaseKey!=""){DrawBase(dc,page.BaseKey);return;}
        if(page.Key=="航路表")
        {
            Headers(260,[79,167,538,699,827,990,1160],Ui.T("编号"),Ui.T("名称、信息与位置"),units.Feet?Ui.T("高度 ft"):Ui.T("高度 m"),units.Knots?Ui.T("节 kt"):"km/h",Ui.T("航向 / 距离"),units.Zulu?Ui.T("抵达 Z"):Ui.T("抵达 L"),Ui.T("航路点备注"));
            int i=0;
            foreach(var (leg,remark,more) in Lines(f).Skip(page.Start).Take(10))
            {
                int y=331+i++*135;
                Rect(60,y,1416,132,i%2==1?"#13283B":"#0E1D2D",6);
                var p=leg.P;T(f.PointLabel(leg.Index),79,y+38,30,85,f.Color,true);
                if(more)T(Ui.T("续"),168,y+35,24,80,Muted);
                else
                {
                    T(p.Name==""?Ui.T("航路点"):p.Name,167,y+9,27,358,White,true);
                    T(p.Info==""?"—":p.Info,167,y+49,22,355,Aqua);
                    T(p.Pos.ToString(),167,y+86,20,362,Muted);
                    T(units.Level(p.Alt),538,y+20,28,154);
                    T(p.Agl?"AGL":"MSL",538,y+69,22,126,Muted);
                    T(units.Speed(p.Speed),699,y+40,26,123);
                    T(leg.Index==0?"—":$"{leg.Heading:000}°",827,y+17,27,152);
                    T(units.Distance(leg.Dist),827,y+68,22,160,Muted);
                    T(Mission.ClockAt(leg.T),990,y+40,Mission.ClockAt(leg.T).Length>8?21:25,163);
                }
                Wrap(remark==""?"—":remark,1160,y+9,302,20,4,remark==""?Muted:White);
            }
            T(Ui.T("MSL 海拔高度    /    AGL 离地高度    ·    距离取自上一航点    ·    抵达时间按")+Mission.ClockMode+Ui.T("显示，缺失时按航速估算    /    当地 ")+Mission.ZoneName(Mission.ZoneMinutes),60,1712,24,1416,Muted);
            return;
        }
        if(page.Key=="支援机")
        {
            int i=0;
            foreach(var g in Support(f).Skip(page.Start).Take(4))
            {
                int n=page.Start+i,y=268+i++*369;
                string accent=SupportTrack.Color(f,n);
                var track=SupportTrack.Read(g);
                var entry=track.Anchor;
                var nearest=Enumerable.Range(0,f.Points.Count).MinBy(k=>Nav.Inverse(f.Points[k].Pos,entry.Pos).Item1);
                var (distance,bearing)=Nav.Inverse(f.Points[nearest].Pos,entry.Pos);
                var level=entry.Order?.Altitude is >0?entry.Order.Altitude.Value:entry.Alt;
                var altitude=units.Level(level)+(units.Feet?" ft":" m")+(entry.Agl?" AGL":" MSL");
                Rect(60,y,1416,348,"#11263B",21);
                T(Ui.F($"S{n+1}    {track.Name}   /   {track.Role}机"),92,y+17,34,746,accent,true);
                T($"{g.Name}   ·   {g.Units.FirstOrDefault()?.Type}    /    {altitude}",92,y+76,24,737);
                T(Ui.T("联系频率"),92,y+130,22,349,Muted);T("TACAN",480,y+130,22,300,Muted);
                T(g.Contact==""?Ui.T("未提供"):g.Contact,92,y+161,30,375,White,true);
                T(g.Tacan==""?Ui.T("未提供"):g.Tacan,480,y+161,30,347,White,true);
                string relative=distance<1?Ui.T("重合"):$"{Round(bearing)%360:000}°   {units.Distance(distance)}";
                T(Ui.F($"本组 {f.PointLabel(nearest)}  →  {track.Reference}    {relative}"),92,y+225,26,739,accent,true);
                T($"{entry.Pos}    /    {track.Detail(units)}",92,y+279,23,749,Muted);
                MiniRoute(dc,f,track,accent,y,nearest);
            }
            T(Ui.T("实线为本组航线，虚线为支援航线。圆环为参考位置，方位和距离从最近的本组航点量起。实际会合位置随飞行时间变化。"),60,1726,22,1416,Muted);
            return;
        }
        var aircraft=page.Aircraft!;var card=BriefData.Card(aircraft);
        var model=BriefData.Type(aircraft.Type);
        T(aircraft.Type+"     /     "+page.Members,65,254,31,1400,Aqua,true);
        if(page.Key=="无线电")
        {
            var dual=page.Radio==-1;
            var channels=card.Channels.Where(x=>dual || x.Radio==page.Radio).OrderBy(x=>x.Radio).ThenBy(x=>x.Channel).Skip(page.Start).Take(dual?40:32).ToArray();
            Rect(60,325,1416,129,"#13283B",15);
            if(dual)
            {
                int j=0;
                foreach(var r in channels.DistinctBy(c=>c.Radio))T(Ui.F($"电台 {r.Radio}    {r.Device}"),91,341+j++*48,27,797,White,true);
            }
            else T(channels.Length>0?Ui.F($"电台 {page.Radio}    {channels[0].Device}"):Ui.T("未提供频道预设"),91,355,35,780,White,true);
            T(Ui.T("编组  ")+(f.Contact==""?"—":f.Contact),915,345,26,534);
            T("TACAN  "+(f.Tacan==""?"—":f.Tacan),915,392,25,534,Gold);
            int columns=dual||channels.Length>16?2:1;
            int perColumn=(int)Ceiling((double)channels.Length/columns);
            int step=dual?57:71;
            for(int col=0;col<columns;col++)
            {
                int left=60+col*715,width=columns==1?1416:701;
                Rect(left,484,width,61,"#1A3646",9);
                var x=left+21;
                var slice=dual?channels.GroupBy(c=>c.Radio).ElementAt(col).ToArray():channels.Skip(col*perColumn).Take(perColumn).ToArray();
                T(dual?Ui.F($"电台 {slice[0].Radio}"):Ui.T("频道"),x,498,23,117,Aqua,true);T("MHz",x+132,498,23,170,Aqua,true);
                T(Ui.T("调制"),x+325,498,23,110,Aqua,true);T(Ui.T("标识"),x+443,498,23,210,Aqua,true);
                int row=0;
                foreach(var r in slice)
                {
                    int y=549+row++*step;
                    Rect(left,y,width,step-2,row%2==1?"#112436":"#0F1F30",5);
                    T($"CH{r.Channel:00}",x,y+14,25,128,White,true);
                    T(r.Frequency.ToString("0.000###"),x+132,y+13,26,188,Aqua,true);
                    T(r.Mode==""?"—":r.Mode,x+325,y+15,24,108,Muted);
                    T(r.Label==""?"—":r.Label,x+443,y+15,23,width-477);
                }
            }
            T(channels.Any(c=>c.Default)?Ui.T("含机型默认预设，请与当前任务和座舱核对。"):Ui.T("取自任务 / 工程编辑    ·    未指定调制方式时显示 —"),60,1712,25,1416,Muted);
            return;
        }
        var all=Slots(aircraft);
        var slots=all.Skip(page.Start).Take(12).ToArray();
        Rect(60,321,1416,280,"#12283D",18);
        Image(UnitSymbols.Profile(UnitSymbols.Resolve(f.Category=="plane"?"air":"helo",aircraft.Type)),new Rect(85,335,302,247));
        var gross=card.Gross();
        var values=new (string label,string value)[]{(Ui.T("内油"),AircraftCard.Kg(card.Fuel)),(Ui.T("外挂"),AircraftCard.Kg(card.PayloadMass())),(Ui.T("估算总重"),AircraftCard.Kg(gross)),(Ui.T("箔条 / 热焰弹"),$"{card.Chaff?.ToString()??"—"}  /  {card.Flare?.ToString()??"—"}"),(Ui.T("机炮余量"),card.Gun.HasValue?$"{card.Gun:0.#}%":"—"),(Ui.T("空重"),AircraftCard.Kg(card.Empty))};
        for(int i=0;i<values.Length;i++)
        {
            int x=411+(i%3)*348,y=350+i/3*123;
            T(values[i].label,x,y,23,320,Muted);
            T(values[i].value,x,y+41,33,320,i==2 && gross>model?.MaxMass?"#FF9889":White,true);
        }
        int widthSlot=Min(130,1416/Max(slots.Length,1));
        for(int j=0;j<slots.Length;j++)
        {
            var slot=slots[^(j+1)];var x=768+widthSlot*(j-slots.Length*.5);
            Rect(x+3,623,widthSlot-6,116,"#DDEBF6",10);
            if(card.Stations.TryGetValue(slot,out var id))Image(StoreArt.Icon(BriefData.Info(id)),new Rect(x+(widthSlot-70)/2,632,70,65));
            else T("—",x+widthSlot/2-11,644,25,56,"#627A8F");
            T(slot>0?$"{slot:00}":"?",x+widthSlot/2-15,699,22,64,"#143451",true);
        }
        Headers(757,[80,198,310,1044,1258],Ui.T("挂点"),Ui.T("图示"),Ui.T("名称"),Ui.T("数量"),Ui.T("重量 kg"));
        int k=0;
        foreach(var slot in slots)
        {
            int y=829+k++*73;
            Rect(60,y,1416,71,k%2==1?"#13283B":"#0E1D2D",5);
            T(slot>0?$"{slot:00}":"?",81,y+15,27,95,White,true);
            if(!card.Stations.TryGetValue(slot,out var id)){T(Ui.T("空挂"),310,y+18,23,514,Muted);continue;}
            var data=BriefData.Info(id);
            Rect(199,y+6,63,59,"#DFEEF9",8);Image(StoreArt.Icon(data),new Rect(204,y+9,53,53));
            Wrap(BriefData.StoreName(model,slot,id),310,y+5,716,22,2);
            T(data.Count>0?$"× {data.Count}":"—",1044,y+15,26,189);
            T(data.Weight?.ToString("N1")??"—",1258,y+15,25,196,Aqua,true);
        }
        if(slots.Length==0)T(Ui.T("任务未提供外挂，机型目录无可用挂点。"),82,870,28,1130,Muted);
        T(Ui.T("估重 = 空重 + 内油 + 外挂    ·    缺少重量数据时不计算总重    ·    图标按挂载或类别显示"),60,1726,24,1416,Muted);
    }
}
