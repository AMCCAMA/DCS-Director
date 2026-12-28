using static Director.Ink;
using static System.Math;

namespace Director;

public partial record Book
{
    sealed record TaxiMap(Airfield Field,List<(Point A,Point B)> Lines,double? Altitude);
    readonly Dictionary<string,TaxiMap> diagrams=[];
    async Task PrepareDiagram(string key,CancellationToken ct)
    {
        if(diagrams.ContainsKey(key))return;
        var field=Atlas.Places.Airports.FirstOrDefault(a=>"air:"+a.Id==key);
        if(field==null)return;
        var db=await Atlas.Roads.WaitAsync(ct);
        var map=await Task.Run(async ()=>{
            var lines=new List<(Point,Point)>();
            if(db!=null)
            {
                var v=field.Fit();
                var (n,e)=db.Native(field.Center);
                var proj=Nav.Projection(Atlas.Region);
                Point Local(System.Numerics.Vector2 p)
                {
                    var g=Nav.Unproject(e+p.Y,n+p.X,proj);
                    return new(v.X(g),-v.Y(g));
                }
                db.Visit(v,ct,(a,b,style)=>{
                    if(style!=4)return;
                    var l=Local(a);var r=Local(b);
                    if(Abs(l.X)<v.Width*.47 && Abs(l.Y)<v.Width*.47)lines.Add((l,r));
                });
                ct.ThrowIfCancellationRequested();
            }
            var altitude=await FlightWeather.RunwayAltitude(Atlas,field,ct);
            return new TaxiMap(field,lines,altitude);
        },ct);
        diagrams[key]=map;
    }
    void DrawBase(DrawingContext dc,string key)
    {
        var deck=Mission.Groups.SelectMany(g=>g.Decks).FirstOrDefault(d=>d.Key==key);
        diagrams.TryGetValue(key,out var chart);
        var field=chart?.Field;
        void T(string s,double x,double y,double size,double w,string color=White,bool bold=false)=>Text(dc,s,x,y,size,color,bold,w);
        void Panel(Rect r,string color="#11263B")=>dc.DrawRoundedRectangle(B(color),null,r,18,18);
        if(field==null && deck==null)
        {
            T(Ui.T("无法读取起降场资料    /    ")+key,62,316,36,1390,Gold,true);
            T(Ui.T("请在飞行简报中重新选择机场或航母，并确认本机已安装该战区。"),62,399,28,1400,Muted);
            return;
        }
        T(field?.ToString()??deck!.Type+"    /    "+deck.Name,60,254,43,1400,Aqua,true);
        T((field?.Center??deck!.Position).ToString(),63,326,28,935);
        T(field!=null?Ui.F($"DCS   /   场站 {field.Id}"):Ui.F($"任务初始舰艏向   {deck!.Heading:000.0}°"),1038,326,27,428,Gold,true);
        Panel(new(60,395,1416,715),"#112839");
        if(chart!=null)DrawRunways(dc,chart);
        else DrawDeck(dc,deck!);
        void Column(int x,string heading,IEnumerable<string> values)
        {
            var rows=values.Where(s=>!string.IsNullOrWhiteSpace(s)).Select(s=>s.Trim()).Distinct().ToArray();
            Panel(new(x,1131,695,350));
            T(heading,x+29,1144,29,635,Aqua,true);
            Line(dc,new(x+29,1199),new(x+667,1199),"#335065",2);
            double h=Min(52,252d/Max(1,rows.Length)),size=Min(28,h*.76);
            if(rows.Length==0)T(Ui.T("未提供"),x+29,1250,30,630,Muted);
            for(int i=0;i<rows.Length;i++)
            {
                var text=rows[i];
                var width=Label(text,size,White).Width;
                T(text,x+29,1210+i*h,Min(size,size*626/Max(1,width)),638,
                    text.Contains("MHz")||text.Contains("CH ")?White:Gold);
            }
        }
        DrawWeather(dc,deck!=null?0:chart?.Altitude,deck!=null);
        if(field!=null)
        {
            var radio=field.Radio.Split('\n',StringSplitOptions.RemoveEmptyEntries);
            var nav=field.Navigation.Split('\n',StringSplitOptions.RemoveEmptyEntries);
            var lines=nav.Where(x=>x.Contains("ILS")||x.Contains("TACAN")||x.Contains("VORTAC"));
            if(!nav.Any(s=>s.Contains("TACAN")||s.Contains("VORTAC")))lines=lines.Append(Ui.T("TACAN    未提供"));
            if(!nav.Any(s=>s.Contains("ILS")))lines=lines.Append(Ui.T("ILS    未提供"));
            Column(60,Ui.T("通信频率   /   COM"),radio);
            Column(781,Ui.T("进近与导航   /   NAV"),lines.Concat(nav.Except(lines).Take(Max(0,10-lines.Count()))));
            T(Ui.T("DCS 战区资料    ·    航向为真航向    ·    ≈ 表示推算的跑道配对"),61,1749,22,1414,Muted);
        }
        else if(deck!=null)
        {
            string OrDash(string s)=>s==""?Ui.T("未设置"):s;
            var ship=Mission.Groups.First(g=>g.Decks.Contains(deck));
            Column(60,Ui.T("舰船通信   /   COM"),[Ui.T("联系频率"),OrDash(deck.Contact),Ui.T("所属舰队"),ship.Name,Ui.T("舰船型号"),deck.Type]);
            Column(781,Ui.T("舰载导航   /   NAV"),["TACAN",OrDash(deck.Tacan),"ICLS",OrDash(deck.Icls),Ui.T("初始航速"),Mission.Print.Speed(ship.Points[0].Speed)+(Mission.Print.Knots?" kt":" km/h")]);
            T(Ui.T("任务初始位置与通信设置    ·    舰船航行、任务触发器和脚本可能改变实际状态"),61,1749,22,1414,Muted);
        }
    }

    static void DrawRunways(DrawingContext dc,TaxiMap chart)
    {
        var field=chart.Field;var v=field.Fit();
        Point Relative(Geo g)=>new(v.X(g),-v.Y(g));
        var primary=field.Runways.MaxBy(r=>r.Length)!;
        Vector axis=Relative(primary.End)-Relative(primary.Start);
        axis.Normalize();
        if(axis.X<0)axis=-axis;
        Point Rotate(Point p)=>new(p.X*axis.X+p.Y*axis.Y,p.Y*axis.X-p.X*axis.Y);
        var extents=field.Runways.SelectMany(r=>new[]{Relative(r.Start),Relative(r.End)})
            .Concat(chart.Lines.SelectMany(l=>new[]{l.A,l.B})).Select(Rotate).ToArray();
        double left=extents.Min(p=>p.X),right=extents.Max(p=>p.X),top=extents.Min(p=>p.Y),bottom=extents.Max(p=>p.Y);
        double scale=Min(1150/Max(1,right-left),467/Max(1,bottom-top));
        Point P(Point p){var q=Rotate(p);return new(768+(q.X-(left+right)/2)*scale,728+(q.Y-(bottom+top)/2)*scale);}
        dc.PushClip(new RectangleGeometry(new(65,400,1406,701)));
        for(int i=0;i<19;i++)Line(dc,new(80+i*78,410),new(80+i*78,1002),"#193647",1);
        for(int i=0;i<8;i++)Line(dc,new(65,431+i*78),new(1470,431+i*78),"#193647",1);
        foreach(var (a,b) in chart.Lines)Line(dc,P(a),P(b),"#6D98AC",Clamp(22*scale,4,12));
        foreach(var (a,b) in chart.Lines)Line(dc,P(a),P(b),"#F6CE73",1.6);
        foreach(var r in field.Runways)
        {
            var a=P(Relative(r.Start));var b=P(Relative(r.End));var dir=b-a;dir.Normalize();
            double width=Clamp(r.Width*scale,15,42);
            Line(dc,a,b,"#E1EDF6",width+4);Line(dc,a,b,"#364E60",width);
            dc.DrawLine(new Pen(B(White),2.7){DashStyle=new DashStyle([6,5],0)},a,b);
            void LabelEnd(Point pos,string label)
            {
                dc.DrawRoundedRectangle(B("#D7F0FF"),null,new(pos.X-35,pos.Y-21,70,42),9,9);
                var glyph=Label(label,25,Back,true);dc.DrawText(glyph,new(pos.X-glyph.Width/2,pos.Y-glyph.Height/2));
            }
            LabelEnd(a-dir*49,r.EndA);LabelEnd(b+dir*49,r.EndB);
        }
        var north=Rotate(new(0,-1));Vector arrow=new(north.X,north.Y);
        var c=new Point(1387,483);
        dc.DrawEllipse(B("#112839"),new Pen(B("#608295"),2),c,54,54);
        Line(dc,c-arrow*27,c+arrow*27,White,4);
        var mark=c+arrow*29;
        var n=new Vector(arrow.Y,-arrow.X);
        Line(dc,mark,mark-arrow*16+n*9,Gold,5);Line(dc,mark,mark-arrow*16-n*9,Gold,5);
        Text(dc,"N",c.X-10,c.Y-90,25,White,true);
        Text(dc,chart.Lines.Count>0?Ui.T("跑道   /   滑行道     ·     DCS RN5"):Ui.T("跑道示意   /   未读取到滑行道"),94,420,25,Gold,true);
        var strips=field.Runways.Select(r=>$"{r.EndA} / {r.EndB}    {r.Length:0} × {r.Width:0} m    {Nav.Inverse(r.Start,r.End).Item2:000.0}°");
        var caption=string.Join("      ·      ",strips);
        Text(dc,caption,94,1031,Min(31,31*1330/Max(1,Label(caption,31,White).Width)),White,true,1340);
        dc.Pop();
    }
    static void DrawDeck(DrawingContext dc,ShipBase deck)
    {
        var model=deck.Type;
        bool angled=model.StartsWith("CVN_")||model is "Stennis" or "VINSON" or "Forrestal";
        Text(dc,Ui.T("飞行甲板示意     /     舰艏向右"),95,430,27,Gold,true);
        if(!angled && model!="LHA_Tarawa")
        {
            if(UnitSymbols.Find(model) is {} symbol)
            {
                var image=UnitSymbols.Profile(symbol);
                double s=Min(1190d/image.PixelWidth,400d/image.PixelHeight);
                dc.DrawImage(image,new(768-image.PixelWidth*s/2,740-image.PixelHeight*s/2,image.PixelWidth*s,image.PixelHeight*s));
            }
            Text(dc,Ui.T("舰型侧视图    ·    未提供该舰的甲板布局"),95,1011,26,Muted);
            return;
        }
        string plan=angled?
          "M 171,630 L 328,630 438,566 781,566 947,642 1011,666 1328,666 1364,699 1364,831 1310,859 1024,859 931,918 731,918 682,887 359,887 257,848 171,848 Z":
          "M 180,639 L 1278,639 1350,676 1350,830 1278,864 180,864 Z";
        var shape=Geometry.Parse(plan);
        dc.DrawGeometry(B("#385369"),new Pen(B("#CADFED"),4),shape);
        dc.PushClip(shape);
        for(int i=0;i<48;i++)Line(dc,new(190+i*25,530),new(190+i*25,931),"#577288",1);
        if(angled)
        {
            var a=new Point(138,776);var b=new Point(985,637);
            Line(dc,a,b,"#B8C7C9",138);Line(dc,a,b,"#223D51",129);
            dc.DrawLine(new Pen(B(White),4){DashStyle=new DashStyle([6,4],0)},a,b);
            for(int i=0;i<4;i++)Line(dc,new(350+i*31,683-i*5),new(370+i*31,800-i*5),Gold,4);
            foreach(var (start,end) in new (Point,Point)[]{(new(995,709),new(1334,706)),(new(995,805),new(1334,809)),(new(556,628),new(849,600)),(new(584,703),new(878,651))})
            {
                Line(dc,start,end,Gold,5);dc.DrawEllipse(B(Gold),null,start,8,8);
            }
        }
        else
        {
            for(int i=0;i<9;i++)
            {
                var c=new Point(254+i*122,731);
                dc.DrawEllipse(null,new Pen(B(White),3),c,43,43);
                Line(dc,c-new Vector(55,0),c+new Vector(55,0),Gold,2);
                Text(dc,(9-i).ToString(),c.X-11,c.Y-25,24,White,true);
            }
        }
        var island=angled?new Rect(680,825,146,45):new Rect(610,804,337,43);
        dc.DrawRoundedRectangle(B("#9DB4C8"),new Pen(B(White),3),island,10,10);
        dc.Pop();
        Text(dc,Ui.T("舰艉"),93,716,24,Muted,true);
        Text(dc,Ui.T("舰艏"),1387,716,24,Muted,true);
        Text(dc,angled?Ui.T("斜角着舰区     /     拦阻索     /     弹射轨道"):Ui.T("直通式甲板     /     起降点"),100,1002,28,White,true);
        Text(dc,Ui.T("右舷舰岛    ·    非等比例"),1097,1002,25,Muted);
    }
}
