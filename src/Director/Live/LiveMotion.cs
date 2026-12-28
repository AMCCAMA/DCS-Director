using static System.Math;
using static Director.Ink;
using System.Diagnostics;
namespace Director;

public sealed partial class MapPane
{
    readonly Layer motionLayer=new(){IsHitTestVisible=false};
    readonly LiveTimeline liveTimeline=new();
    long lastMotionDraw;
    bool rendering;
    public bool ShowHealth;
    internal int TrailSeconds;
    internal bool TrailSelectedOnly;
    public Snapshot? State
    {
        get=>liveTimeline.Current;
        set
        {
            var prior=liveTimeline.Current;
            if(ReferenceEquals(prior,value))return;
            if(Live && (value==null || value.Session!=prior?.Session || value.Theatre!=prior?.Theatre))
            {
                ClearRangePick();
                ResetRanges();
            }
            bool animate=liveTimeline.Update(value,Live,TrailSeconds,Stopwatch.GetTimestamp());
            RenderMotion(animate && IsLoaded);
            if(!ground.Deferred)motionLayer.InvalidateVisual();
        }
    }
    void InitMotion()
    {
        motionLayer.Draw=DrawLive;
        Unloaded+=(_,_)=>RenderMotion(false);
    }
    void RenderMotion(bool on)
    {
        if(on==rendering)return;
        rendering=on;
        if(on)CompositionTarget.Rendering+=AdvanceMotion;
        else CompositionTarget.Rendering-=AdvanceMotion;
    }
    void AdvanceMotion(object? sender,EventArgs args)
    {
        if(!Live || State==null){RenderMotion(false);return;}
        long now=Stopwatch.GetTimestamp();
        if(Stopwatch.GetElapsedTime(lastMotionDraw,now).TotalMilliseconds<11)return;
        lastMotionDraw=now;
        if(!liveTimeline.Advance(now))RenderMotion(false);
        if(!ground.Deferred)motionLayer.InvalidateVisual();
    }
    Member DisplayMember(Member m)=>liveTimeline.Display(m);

    LiveProjection LayoutAt(CameraView cam)=>new(liveTimeline,Shows,cam,RenderSize,WorkArea,Presented.Width,Depth);

    void DrawLasers(DrawingContext dc,CameraView cam)
    {
        if(LaserPreview?.Find(State!) is {} preview && Shows(preview.group,preview.member) &&
            !State!.Lasers.Values.Any(l=>l.Target.Key==LaserPreview.Key))
        {
            var unit=DisplayMember(preview.member);
            dc.DrawEllipse(null,new Pen(B(Gold),2.4){DashStyle=DashStyles.Dash},cam.Project(unit.At,unit.Alt),22,22);
        }
        if(DirectorPin is {} pin)
        {
            var mark=cam.Project(pin);
            dc.DrawEllipse(B("#442F1B00"),new Pen(B(Gold),2.5),mark,12,12);
            dc.DrawEllipse(B(Gold),null,mark,3,3);
        }
        foreach(var (code,laser) in State!.Lasers)
        {
            // A green marker requires an actual Spot readback. A target's
            // interpolated map position cannot prove the simulator moved the spot.
            var hit = laser.Target.Find(State);
            if (laser.Point==null && (hit is not {} unit || !Shows(unit.group,unit.member))) continue;
            Point p;
            if (laser.Spot is {} spot) p=cam.Project(spot,laser.SpotAltitude ?? 0);
            else if (laser.Point is {} at) p=cam.Project(at);
            else if (hit is {} target)
            {
                var to=DisplayMember(target.member);
                p=cam.Project(to.At,to.Alt);
            }
            else continue;
            var pen=new Pen(B(laser.Confirmed ? "#19EE87" : "#FFB52D"),2.5);
            if (!laser.Confirmed) pen.DashStyle=DashStyles.Dash;
            dc.DrawEllipse(null,pen,p,23,23);
            dc.DrawRoundedRectangle(B(laser.Confirmed ? "#E30C3329" : "#E34B3107"),null,new Rect(p.X+18,p.Y-34,45,20),5,5);
            dc.DrawText(PinLabel(code,12,White,40),new(p.X+24,p.Y-32));
        }
    }
    LiveUnitBatch? unitBatch;
    // For the common unselected live view prepare the same projected
    // symbols before submitting terrain. Selection stems, health bars and
    // intervening routes keep their original order on the separate path.
    OverlayMailbox.Job? PrepareUnitFrame(OverlayMailbox slot)
    {
        if(!Live || State==null || !Depth || Camera is not {} cam || Scene==null ||
            Atlas?.Region!=State.Theatre || Current!=null || Draft.Count>0 || RangeGroupId!=null ||
            ShowHealth || unitBatch is not {} batch)return null;
        using var timing=RenderTrace.Measure("units.collect");
        batch.Begin();
        var layout=LayoutAt(cam);
        layout.Trails(TrailSeconds,TrailSelectedOnly,Current,null,batch);
        if(!batch.FinishTrails())return null;
        var visible=layout.Visible;
        foreach(var group in State.Groups.Values)
        {
            if(!ShowStatic && group.Kind=="static")continue;
            var color=SymbolPainter.SideColor(group.Side);
            var (_,dense)=layout.Project(group);
            for(int i=visible.Count-1;i>=0;i--)
            {
                var (u,p)=visible[i];
                batch.Symbol(p,IconFor(group,u),u.Heading-Yaw,color,false,dense && i>0 ? .68 : 1);
            }
        }
        return batch.Pair(slot,RenderSize,VisualTreeHelper.GetDpi(this));
    }

    void DrawLive(DrawingContext dc)
    {
        if(!Live || State==null || Camera is not {} cam || Scene==null || Atlas?.Region!=State.Theatre)
        {
            ResetUnitBatch();
            return;
        }
        using var drawing=RenderTrace.Measure("wpf.live");
        var chart=new Chart(dc,cam,Presented,ActualWidth,ActualHeight,1,Scene);
        if(WindowOverlay)chart.SetWorkspace(WorkArea);
        if(Ranges.Enabled)DrawRanges(dc,cam);
        else if(rangeFrames.Request!=null || RenderedRanges!=0)ResetRanges();
        var layout=LayoutAt(cam);
        void DrawTrails(LiveUnitBatch? target=null)=>layout.Trails(TrailSeconds,TrailSelectedOnly,Current,dc,target);
        LiveUnitBatch? batch=null;
        if(Depth && ground.UnitOverlay.Enabled)
        {
            batch=unitBatch??=new(Overlay);
            batch.Begin();
        }
        else ResetUnitBatch();
        // A single shared surface must not reorder the route or selected
        // aircraft stem between the history lines and the symbols.
        bool separate=Current!=null || Draft.Count>0 || RangeGroupId!=null;
        if(batch!=null)
        {
            if(!separate || ShowHealth)DrawTrails(batch);
            if(!batch.FinishTrails())
            {
                ResetUnitBatch();
                batch=null;
                DrawTrails();
            }
            else if(ShowHealth)
            {
                batch.Present(ground,dc,RenderSize,VisualTreeHelper.GetDpi(this));
                batch=null;
            }
            else if(separate)DrawTrails();
        }
        else DrawTrails();
        LiveChart(dc,cam,chart,layout,batch);
        DrawLasers(dc,cam);
        DrawOrders(dc,cam,chart);
    }

    void ResetUnitBatch()
    {
        unitBatch?.Reset(ground);
        unitBatch=null;
    }
    void DrawHealth(DrawingContext dc,Point p,Member m)
    {
        var x=p.X-22;var y=p.Y+20;
        dc.DrawRoundedRectangle(B("#EE10263D"),null,new Rect(x,y,44,20),5,5);
        var hp=m.Health;
        var title=hp.HasValue?$"{hp*100:0}%":$"{m.Life:0.#}";
        var label=PinLabel(title,10.5,White,42);
        dc.DrawText(label,new Point(p.X-label.Width*.5,y+1));
        if(hp.HasValue)Line(dc,new(x+4,y+17),new(x+4+36*hp.Value,y+17),
            hp<.3?"#FF6868":hp<.65?"#FFC646":"#38DBA3",2.4);
    }
}
