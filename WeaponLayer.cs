using static Director.Ink;
using static System.Math;
using System.Windows.Threading;

namespace Director;

public sealed partial class MapPane
{
    readonly Layer weaponLayer=new(){IsHitTestVisible=false};
    readonly DispatcherTimer weaponAnimation=new(DispatcherPriority.Render){Interval=TimeSpan.FromMilliseconds(32)};
    WeaponFrame? weapons, previousWeapons;
    long arrived;
    double blendMs;
    bool missiles=true,rockets,bombs;
    readonly List<(int id,Point center,Point tail)> weaponHits=[];
    int? pressedWeapon;
    internal int WeaponCount=>weapons?.Items.Count??0;
    internal int? SelectedWeapon {get;private set;}
    internal InFlightWeapon? TrackedWeapon=>SelectedWeapon is int id ? weapons?.Items.GetValueOrDefault(id) : null;
    internal bool VisibleWeapon(InFlightWeapon w)=>w.Kind switch {"missile"=>missiles,"rocket"=>rockets,"bomb"=>bombs,_=>false};
    internal void FilterWeapons(bool missile,bool rocket,bool bomb)
    {
        missiles=missile;rockets=rocket;bombs=bomb;
        if(TrackedWeapon is {} w && !VisibleWeapon(w))ClearWeaponSelection();
        weaponHits.Clear();
        if(!ground.Deferred)weaponLayer.InvalidateVisual();
    }
    internal void ClearWeaponSelection()
    {
        SelectedWeapon=null;
        if(!ground.Deferred)weaponLayer.InvalidateVisual();
    }
    internal void SetWeapons(WeaponFrame? next)
    {
        if(!Live || next?.Session!=State?.Session)next=null;
        if(ReferenceEquals(next,weapons))return;
        if(next?.Session!=weapons?.Session)
        {
            SelectedWeapon=pressedWeapon=null;
            weaponHits.Clear();
        }
        previousWeapons=next?.Session==weapons?.Session ? weapons : null;
        weapons=next;
        if(TrackedWeapon==null)SelectedWeapon=null;
        arrived=Environment.TickCount64;
        double dt=next!=null && previousWeapons!=null ? next.Time-previousWeapons.Time : 0;
        blendMs=dt>0 && dt<.6 && previousWeapons!.Items.Count>0 && next!.Items.Count>0 ? Min(155,dt*1000) : 0;
        if(blendMs>0 && IsLoaded)weaponAnimation.Start();else weaponAnimation.Stop();
        if(next==null || next.Items.Count==0)weaponHits.Clear();
        if(!ground.Deferred)weaponLayer.InvalidateVisual();
    }
    void AnimateWeapons(object? sender,EventArgs e)
    {
        if(Environment.TickCount64-arrived>=blendMs)weaponAnimation.Stop();
        if(!ground.Deferred)weaponLayer.InvalidateVisual();
    }

    internal int? WeaponAt(Point p)
    {
        if(!Live || Tool!="选择" || weapons==null || State?.Session!=weapons.Session)return null;
        double best=17;
        int? found=null;
        foreach(var (id,center,tail) in weaponHits)
        {
            if(!weapons.Items.ContainsKey(id))continue;
            // The short wake also accepts clicks as a fast round leaves the pointer.
            var v=tail-center;
            var nearest=center+v*Clamp(Vector.Multiply(p-center,v)/Max(1,v.LengthSquared),0,1);
            var distance=(p-nearest).Length+.07*(p-center).Length;
            if(distance<=best){found=id;best=distance;}
        }
        return found;
    }
    internal bool SelectWeapon(Point p,int? pressed=null)
    {
        if(!Live || Tool!="选择")return false;
        var id=pressed??WeaponAt(p);
        if(id!=null && weapons?.Items.ContainsKey(id.Value)!=true)return true;
        SelectedWeapon=id;
        if(!ground.Deferred)weaponLayer.InvalidateVisual();
        return id!=null;
    }
    static Geometry WeaponShape(string path)
    {
        var geometry=Geometry.Parse(path);geometry.Freeze();return geometry;
    }
    static readonly Geometry MissileShape=WeaponShape("M0,-16 Q2.5,-13 2.5,-8 L2.5,-2 6,4 6,6 2.5,4 2.5,9 5,12 5,14 0,12 -5,14 -5,12 -2.5,9 -2.5,4 -6,6 -6,4 -2.5,-2 -2.5,-8 Q-2.5,-13 0,-16 Z");
    static readonly Geometry BombShape=WeaponShape("M0,-12 C6,-12 7,-3 3,4 L5,11 -5,11 -3,4 C-7,-3 -6,-12 0,-12 Z");
    static readonly Geometry RocketShape=WeaponShape("M0,-12 L2,-8 2,5 5,11 0,9 -5,11 -2,5 -2,-8 Z");
    static readonly Pen WeaponBorder=new(B("#FFFFFF"),1.65){LineJoin=PenLineJoin.Round};
    static readonly Pen WeaponShadow=new(B("#9C102036"),3.5){LineJoin=PenLineJoin.Round};
    void DrawWeapons(DrawingContext dc)
    {
        weaponHits.Clear();
        if(!Live || weapons==null || State?.Session!=weapons.Session || Camera is not {} cam || State.Theatre!=Atlas?.Region)return;
        double t=blendMs<=0?1:Clamp((Environment.TickCount64-arrived)/blendMs,0,1);
        var bounds=new Rect(-25,-25,ActualWidth+50,ActualHeight+50);
        Point? selectedPoint=null;
        foreach(var w in weapons.Items.Values.OrderBy(w=>w.Id==SelectedWeapon))
        {
            if(!VisibleWeapon(w))continue;
            var p=cam.Project(w.At,w.Height);
            var v=cam.Project(w.Direction,w.Height+w.Climb)-p;
            bool selected=w.Id==SelectedWeapon;
            Point ground=selected && cam.Three ? cam.Project(w.At) : default;
            if(previousWeapons?.Items.GetValueOrDefault(w.Id) is {} old && t<1)
            {
                var a=cam.Project(old.At,old.Height);
                p=a+(p-a)*t;
                if(selected && cam.Three)
                {
                    var start=cam.Project(old.At);
                    ground=start+(ground-start)*t;
                }
            }
            if(!bounds.Contains(p))continue;
            if(selected)selectedPoint=p;
            var color=SymbolPainter.SideColor(w.Side);
            if(v.LengthSquared<1e-8)v=new Vector(0,-1);
            v.Normalize();
            var tail=p-v*(w.Kind=="missile"?35:23);
            weaponHits.Add((w.Id,p,tail));
            if(selected)
            {
                if(cam.Three && Scene!=null)
                    new Chart(dc,cam,Presented,ActualWidth,ActualHeight,1,Scene).Stem(p,ground,color);
                dc.DrawEllipse(B("#72051C37"),new Pen(B(White),1.8),p,20,20);
                dc.DrawEllipse(null,new Pen(B(color),2),p,22,22);
            }
            if(w.Kind!="bomb")
            {
                Line(dc,tail,p,White,3.4);
                Line(dc,tail,p,color,1.8);
            }
            dc.PushTransform(new TranslateTransform(p.X,p.Y));
            dc.PushTransform(new RotateTransform(Atan2(v.X,-v.Y)/Nav.Rad));
            var icon=w.Kind=="missile"?MissileShape:w.Kind=="rocket"?RocketShape:BombShape;
            dc.DrawGeometry(null,WeaponShadow,icon);
            dc.DrawGeometry(B(color),WeaponBorder,icon);
            dc.Pop();dc.Pop();
        }
        if(TrackedWeapon is {} tracked && VisibleWeapon(tracked))DrawWeaponInfo(dc,cam,tracked,selectedPoint);
    }
    internal string WeaponSpeed(InFlightWeapon w)=>Knots?$"{w.MetresPerSecond*3.6/1.852:N0} kt":$"{w.MetresPerSecond*3.6:N0} km/h";
    internal string WeaponAltitude(InFlightWeapon w)=>Feet?$"{w.Height/.3048:N0} ft":$"{w.Height:N0} m";
    void DrawWeaponInfo(DrawingContext dc,CameraView cam,InFlightWeapon w,Point? p)
    {
        var area=WorkArea;
        double width=Min(268,area.Width-12),height=95;
        if(width<145 || area.Height<height+12)return;
        // Dock the readout in usable map space so it stays readable as the round travels.
        double x=area.Left+6, y=area.Top+58;
        var avoid=new Rect(x-26,y-26,width+52,height+52);
        if(p is Point point && avoid.Contains(point) ||
            Current?.Members.Any(m=>avoid.Contains(cam.Project(m.At,m.Alt)))==true && !(p is Point pos && pos.Y>area.Bottom-height-42))
            y=area.Bottom-height-12;
        y=Clamp(y,area.Top+6,area.Bottom-height-6);
        var card=new Rect(x,y,width,height);
        dc.DrawRoundedRectangle(B("#F710223A"),new Pen(B("#91FFFFFF"),1),card,15,15);
        var color=w.Side=="blue"?"#61BBFF":w.Side=="red"?"#FF827D":Gold;
        dc.DrawEllipse(B(color),null,new Point(x+17,y+19),4,4);
        Text(dc,w.Model,x+29,y+8,14,White,true,width-42);
        Line(dc,new(x+13,y+36),new(x+width-13,y+36),"#455B7791",1);
        var half=width*.5;
        double size=width>=235?16:12;
        Text(dc,Ui.T("速度"),x+13,y+43,12,"#B7CDE5");
        Text(dc,Ui.T("海拔高度"),x+half+5,y+43,12,"#B7CDE5");
        Text(dc,WeaponSpeed(w),x+13,y+61,size,White,true,half-14);
        Text(dc,WeaponAltitude(w),x+half+5,y+61,size,White,true,half-10);
    }
}
