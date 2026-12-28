using static Director.Ink;
using static System.Math;
namespace Director;

public sealed record SupportOrder(int ReturnTo,string Orbit,double? Altitude,double? Length,double? Width);

// Each numbered waypoint retains its original mission key even after the route
// has been edited. DCS SwitchWaypoint targets that key, not the printed number.
internal readonly record struct SupportTrack(Flight Group,int Entry,int End)
{
    internal Waypoint Anchor=>Group.Points[Entry];
    internal bool Loop=>End>Entry;
    internal bool Orbit=>Anchor.Order?.Orbit.Length>0 || Anchor.Info.Contains("盘旋");
    internal string Role=>SupportComms.Awacs(Group)?Ui.T("预警"):Ui.T("加油");
    internal string Reference=>Loop?Ui.T("循环入口"):Orbit?Ui.T("盘旋锚点"):Ui.T("航路参考点");
    internal string Name=>Group.Callsign.Length>0?Group.Callsign:Group.Name;
    internal static SupportTrack Read(Flight g)
    {
        for(int end=1;end<g.Points.Count;end++)
        {
            if(g.Points[end].Order is not {ReturnTo:>0} order)continue;
            int first=g.Points.FindIndex(p=>p.SourceIndex==order.ReturnTo);
            if(first>=0 && first<end)return new(g,first,end);
        }
        int orbit=g.Points.FindIndex(p=>p.Order?.Orbit.Length>0 || p.Info.Contains("盘旋"));
        if(orbit>=0)return new(g,orbit,orbit);
        // Old projects only stored the text of the waypoint actions.
        int service=g.Points.FindIndex(1,p=>p.Info.Contains("加油")||p.Info.Contains("预警"));
        return new(g,Max(0,service),-1);
    }
    static readonly string[] Palette=["#FFCA52","#80C9FF","#E8A4FF","#FF9074","#B0E76F","#98B5FF","#F4AACE","#55E6D0"];
    internal static string Color(Flight player,int index)
    {
        // Avoid confusing a support route with a custom player route colour.
        var c=B(player.Color).Color;
        int distance(string hex)
        {
            var color=B(hex).Color;
            return Abs(c.R-color.R)+Abs(c.G-color.G)+Abs(c.B-color.B);
        }
        var allowed=Palette.Where(s=>distance(s)>=110).ToArray();
        return allowed[index%allowed.Length];
    }
    internal string Detail(SheetUnits units)
    {
        if(Loop)return Ui.F($"循环 {Group.PointLabel(Entry)} → {Group.PointLabel(End)} → {Group.PointLabel(Entry)}");
        if(Anchor.Order is {Length:>0,Width:>0} orbit)
            return $"{units.Distance(orbit.Length.Value)} × {units.Distance(orbit.Width.Value)}";
        return Group.Points.Count==1?Reference:Ui.F($"航程 {units.Distance(Group.Plan()[^1].Total)}");
    }
    internal void Draw(DrawingContext dc,Point[] pts,string color,double scale,int index=0,bool background=false)
    {
        // Dark casing keeps the dashes visible over bright terrain. The wider
        // support line remains visible on both sides of an overlapping player leg.
        var solid=new Pen(B("#E50B192D"),18*scale){LineJoin=PenLineJoin.Round};
        var dashed=new Pen(B(color),13*scale){DashStyle=new DashStyle([1.7,1.35],index%2*1.55)};
        var transit=new Pen(B(color),5*scale){DashStyle=new DashStyle([2,2],index%2*2)};
        void Leg(int a,int b,bool light)
        {
            if(background)
            {
                if(light)Line(dc,pts[a],pts[b],"#DF112033",8*scale);
                else dc.DrawLine(solid,pts[a],pts[b]);
            }
            else dc.DrawLine(light?transit:dashed,pts[a],pts[b]);
        }
        for(int i=1;i<pts.Length;i++)Leg(i-1,i,Loop&&(i<=Entry||i>End));
        if(Loop)Leg(End,Entry,false);
        if(background)return;
        for(int i=0;i<pts.Length;i++)
            if(i!=Entry)dc.DrawEllipse(B(color),new Pen(B(Back),3*scale),pts[i],8*scale,8*scale);
    }
    internal static void Ring(DrawingContext dc,Point p,string ink,double r)
    {
        dc.DrawEllipse(null,new Pen(B(Back),r*.35),p,r,r);
        dc.DrawEllipse(null,new Pen(B(ink),r*.19),p,r,r);
        dc.DrawEllipse(B(ink),new Pen(B(Back),1.5),p,Max(2,r*.23),Max(2,r*.23));
    }
}

public partial record Book
{
    static void MiniRoute(DrawingContext dc,Flight player,SupportTrack track,string accent,int y,int nearest)
    {
        var area=new Rect(857,y+21,593,306);
        dc.DrawRoundedRectangle(B("#091B2B"),null,area,14,14);
        var support=track.Group;
        var points=player.Points.Concat(support.Points).Select(w=>w.Pos);
        var fit=View.Fit(points,area.Width/(area.Height-33));
        Point Project(Waypoint w)=>new(area.X+area.Width/2+area.Width*fit.X(w.Pos)/fit.Width,
            area.Y+137-area.Width*fit.Y(w.Pos)/fit.Width);
        var own=player.Points.Select(Project).ToArray();
        var other=support.Points.Select(Project).ToArray();
        dc.PushClip(new RectangleGeometry(area));
        track.Draw(dc,other,accent,.55,background:true);
        track.Draw(dc,other,accent,.55);
        for(int i=1;i<own.Length;i++)
        {
            Line(dc,own[i-1],own[i],Back,5.8);
            Line(dc,own[i-1],own[i],player.Color,3.8);
        }
        foreach(var p in own)dc.DrawEllipse(B(player.Color),new Pen(B(Back),1.2),p,4.3,4.3);
        var anchor=other[track.Entry];
        SupportTrack.Ring(dc,anchor,accent,13);
        var at=own[nearest];
        double x=Clamp(at.X-55,area.Left+4,area.Right-48);
        double top=at.Y<area.Y+100?at.Y+15:at.Y-45;
        dc.DrawRoundedRectangle(B(Back),new Pen(B(player.Color),1.7),new(x,top,43,31),6,6);
        Text(dc,player.PointLabel(nearest),x+7,top+1,21,player.Color,true,32);
        Line(dc,new(882,y+300),new(932,y+300),player.Color,5);
        Text(dc,Ui.T("本组"),943,y+284,22,player.Color,true);
        dc.DrawLine(new Pen(B(accent),5){DashStyle=new DashStyle([3,1.5],0)},new(1022,y+300),new(1080,y+300));
        Text(dc,other.Length>1?track.Role+Ui.T("航线"):track.Reference,1091,y+284,22,accent,true);
        Text(dc,"N ↑",1385,y+284,22,Muted,true);
        dc.Pop();
    }
}

public sealed partial class Chart
{
    readonly List<Point> protectedRoute=[];
    internal void KeepRouteClear(Point[] line)
    {
        for(int i=1;i<line.Length;i++)
        {
            var leg=line[i]-line[i-1];
            int count=Clamp((int)Ceiling(leg.Length/24),1,160);
            for(int j=0;j<=count;j++)
            {
                var p=line[i-1]+leg*(j/(double)count);
                if(Inside(p))protectedRoute.Add(p);
            }
        }
    }
    bool CoversRoute(Rect box)
    {
        box.Inflate(9,12);
        return protectedRoute.Any(p=>box.Contains(p));
    }
    internal void SupportLabel(Point p,string text,string color)
    {
        if(!Inside(p))return;
        var label=PinLabel(text,27,color,430);
        var w=label.Width+36;
        const double h=51;
        for(int j=0;j<16;j++)
        {
            double dx=(j%4<2?1:-1);
            double dy=(j%2==0?-1:1);
            var x=Clamp(p.X+dx*52-(dx<0?w:0),7,width-w-7);
            var box=new Rect(x,p.Y+dy*(44+68*(j/4))-(dy<0?h:0),w,h);
            if(!Free(box)||j<12&&CoversRoute(box))continue;
            var tip=new Point(Clamp(p.X,box.Left+14,box.Right-14),dy<0?box.Bottom:box.Top);
            var dir=tip-p;dir.Normalize();
            Line(dc,p+dir*32,tip,Back,7);
            Line(dc,p+dir*32,tip,color,3);
            dc.DrawRoundedRectangle(B(Back),new Pen(B(color),2),box,10,10);
            dc.DrawText(label,new(box.Left+18,box.Top+(h-label.Height)/2));
            box.Inflate(6,6);occupied.Add(box);Reserve(p,35);return;
        }
        Pin(p,text,color,offset:true);
    }
}
