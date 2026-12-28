using static Director.Ink;
using static System.Math;

namespace Director;

// One camera, clip region and timeline per pass. Both the GPU snapshot and
// the WPF labels use the same leader, member order and visible trail samples.
internal sealed class LiveProjection(LiveTimeline timeline,Func<Group,Member,bool> shows,
    CameraView cam,Size viewport,Rect workArea,double span,bool depth)
{
    internal readonly List<(Member unit,Point p)> Visible=[];

    // Shared ordering and scale for the live chart and its GPU snapshot.
    internal (bool Separate,bool Dense) Project(Group group)
    {
        Visible.Clear();
        int first=-1,leaderIndex=-1;
        foreach(var original in group.Members)
        {
            if(!shows(group,original))continue;
            var unit=timeline.Display(original);
            var point=cam.Project(unit.At,unit.Alt);
            if(!(point.X>=-17 && point.Y>=-17 && point.X<=viewport.Width+17 && point.Y<=viewport.Height+17))continue;
            if(leaderIndex<0 && workArea.Contains(point))
            {
                if(first<0)first=Visible.Count;
                if(unit.Id==group.UnitId)leaderIndex=Visible.Count;
            }
            Visible.Add((unit,point));
        }

        if(leaderIndex>=0)first=leaderIndex;
        if(first>0)(Visible[0],Visible[first])=(Visible[first],Visible[0]);
        // Always draw and hit-test the real members. At formation scale
        // just label the leader and count until members have enough room.
        bool separate=span<8000 && Visible.Count<=12;
        int closePairs=0;
        for(int i=1;i<Visible.Count;i++)
        {
            if(separate && (Visible[i].p-Visible[0].p).LengthSquared<=86*86)separate=false;
            if(Visible.Count>3 && (Visible[i].p-Visible[i-1].p).LengthSquared<18*18)closePairs++;
        }
        bool dense=closePairs>Visible.Count*.4;
        return (separate,dense);
    }

    internal void Trails(int seconds,bool selectedOnly,Group? selected,DrawingContext? dc,LiveUnitBatch? batch)
    {
        if(seconds<=0 || timeline.Current is not {} state)return;
        double displayTime=timeline.DisplayTime;
        foreach(var group in state.Groups.Values)
        {
            if(group.Kind is not ("air" or "helo") || selectedOnly && group!=selected)continue;
            var color=SymbolPainter.SideColor(group.Side);
            var tint=batch==null?default:B(color).Color;
            foreach(var member in group.Members)
            {
                if(!shows(group,member))continue;
                var points=timeline.History(member.Id);
                if(points.Length<2)continue;
                var tip=timeline.Display(member);
                var last=cam.Project(tip.At,tip.Alt);
                Point? foot=null;
                var track=batch==null?new StreamGeometry():null;
                var stems=batch==null?new StreamGeometry():null;
                bool drawn=false;
                using(var path=track?.Open())
                using(var lines=stems?.Open())
                {
                    path?.BeginFigure(last,false,false);
                    for(int i=points.Length-1;i>=0;i--)
                    {
                        var fix=points[i];
                        if(fix.Time>=displayTime)continue;
                        if(displayTime-fix.Time>seconds)break;
                        var p=cam.Project(fix.At,fix.Alt);
                        if((p-last).LengthSquared<2.25)continue;
                        path?.LineTo(p,true,true);
                        batch?.Segment(last,p,tint,false,group==selected,!drawn);
                        drawn=true; last=p;
                        if(!depth || (foot is {} prev && (prev-p).LengthSquared<25*25))continue;
                        // Keep stems attached to fixed simulation samples as the tip advances.
                        if(i>0 && Floor(fix.Time)==Floor(points[i-1].Time))continue;
                        foot=p;
                        double elevation=cam.Surface.Height(fix.At);
                        if(fix.Alt<=elevation)continue;
                        var ground=cam.Project(fix.At,elevation);
                        if((p-ground).LengthSquared<9)continue;
                        lines?.BeginFigure(p,false,false); lines?.LineTo(ground,true,false);
                        batch?.Segment(p,ground,tint,true,group==selected);
                    }
                }
                if(drawn && dc!=null && track!=null && stems!=null)
                    LiveUnitBatch.PaintTrail(dc,track,stems,B(color),group==selected,depth);
            }
        }
    }
}
