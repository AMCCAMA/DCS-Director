using System.Diagnostics;
using System.Windows.Threading;
using static System.Math;

namespace Director;

// UI-thread wheel clock and reversible pointer anchors. It supplies poses
// without retaining the map control, its visual tree or any terrain meshes.
internal sealed class WheelNavigation(Dispatcher dispatcher,Action tick)
{
    internal const double Ratio=.8;
    internal readonly record struct Lens(ProfileKey? Profile,bool Depth,double Yaw,double Pitch,double Vertical,Size Size);
    readonly record struct Step(View From,View To,Point Cursor,Lens Lens,double Notches);
    readonly List<Step> history=[];
    DispatcherTimer? timer;
    DispatcherOperation? arm;
    bool composition,throttle;
    long started,lastInterpolation,previous;
    View? origin;

    internal bool Active=>origin!=null;
    internal bool HasInput=>previous!=0;
    internal int Steps {get;private set;}
    internal double Record()
    {
        long now=Stopwatch.GetTimestamp();
        double gap=previous==0?double.PositiveInfinity:Stopwatch.GetElapsedTime(previous,now).TotalMilliseconds;
        previous=now;
        Steps=gap<115?Steps+1:1;
        return gap;
    }
    internal void ClearAnchors()=>history.Clear();
    internal void Reset()
    {
        history.Clear();
        previous=0;
        Steps=0;
    }

    // The full supported zoom range spans 38 standard wheel notches.
    // Keeping the reverse chain avoids cumulative drift from newly loaded heights.
    internal View At(View area,Point cursor,int delta,Lens lens,Terrain? scene,CameraView? active)
    {
        double notches=Clamp(delta/120d,-4,4);
        double width=Clamp(area.Width*Pow(Ratio,notches),390,1700000);
        if(history.Count!=0)
        {
            var last=history[^1];
            if(lens.Profile==null || last.To!=area || last.Cursor!=cursor || last.Lens!=lens)history.Clear();
            // A clipped final notch cannot be inverted by multiplication.
            // Restore it only for the matching opposite gesture at this lens.
            else if(Abs(width-last.From.Width)<1e-7 ||
                    area.Width is 390 or 1700000 && notches==-last.Notches)
            {
                history.RemoveAt(history.Count-1);
                return last.From;
            }
        }
        if(area.Width==width)return area;
        var next=scene==null?area with {Width=width}:Anchored(area,cursor,width,lens,scene,active);
        if(lens.Profile!=null)
        {
            if(history.Count==48)history.RemoveAt(0);
            history.Add(new(area,next,cursor,lens,notches));
        }
        return next;
    }

    static View Anchored(View area,Point cursor,double width,Lens lens,Terrain scene,CameraView? active)
    {
        double w=Max(1,lens.Size.Width),h=Max(1,lens.Size.Height);
        double yaw=lens.Depth?lens.Yaw*Nav.Rad:0,pitch=lens.Depth?lens.Pitch*Nav.Rad:PI/2;
        var camera=active??new CameraView(area,w,h,yaw,pitch,lens.Vertical,scene.Data,scene.Bounds);
        var target=camera.Unproject(cursor);
        double k=1-width/area.Width;
        var candidate=area.Offset(area.X(target)*k,area.Y(target)*k);
        if(!lens.Depth)return new(candidate,width);
        // Correct the projected position as the centre elevation changes.
        // Do not reuse a screen image as a terrain-height measurement.
        var altitude=camera.Surface.Height(target);
        var projected=camera.Project(target,altitude);
        double best=double.PositiveInfinity;
        var nearest=candidate;
        for(int i=0;i<8;i++)
        {
            var pose=new View(candidate,width);
            var next=new CameraView(pose,w,h,yaw,pitch,lens.Vertical,scene.Data);
            double error=(next.Project(target,altitude)-projected).Length;
            if(error<best){best=error;nearest=candidate;}
            if(error<.15)break;
            var under=next.OnPlane(projected.X-w*.5,projected.Y-h*.5,altitude);
            var corrected=pose.Offset(pose.X(target)-pose.X(under),pose.Y(target)-pose.Y(under));
            if(Abs(area.Y(corrected))>area.Width*1.75 || Abs(area.X(corrected))>area.Width*1.75)break;
            candidate=corrected;
        }
        return new(nearest,width);
    }

    internal void Start(View from,bool useComposition,bool limitRate)
    {
        origin=from;
        started=Stopwatch.GetTimestamp();
        throttle=limitRate;
        if(useComposition!=composition)
        {
            if(useComposition)CompositionTarget.Rendering+=Advance;
            else CompositionTarget.Rendering-=Advance;
            composition=useComposition;
        }
        timer?.Stop();
        tick();
        if(!useComposition)Queue();
    }

    void Advance(object? sender,EventArgs e)
    {
        if(throttle)
        {
            long now=Stopwatch.GetTimestamp();
            if(Stopwatch.GetElapsedTime(lastInterpolation,now).TotalMilliseconds<4)return;
            lastInterpolation=now;
        }
        tick();
    }

    // Dense range overlays use one deferred tick after layout instead of
    // requesting another expensive layout from inside a composition pass.
    void Queue()
    {
        if(arm!=null || !Active || composition)return;
        arm=dispatcher.InvokeAsync(()=>
        {
            arm=null;
            if(!Active || composition)return;
            if(timer==null)
            {
                timer=new DispatcherTimer(DispatcherPriority.Background,dispatcher)
                    {Interval=TimeSpan.FromMilliseconds(8)};
                timer.Tick+=(_,_)=>
                {
                    timer.Stop();
                    if(!Active || composition)return;
                    tick();
                    Queue();
                };
            }
            timer.Start();
        },DispatcherPriority.Background);
    }

    internal View Interpolate(View goal)
    {
        if(origin is not {} from)return goal;
        double left=.105*Pow(Max(0,1-Stopwatch.GetElapsedTime(started).TotalMilliseconds/66),2);
        if(left<.002){Stop();return goal;}
        return new(goal.Offset(goal.X(from.Center)*left,goal.Y(from.Center)*left),
            goal.Width+(from.Width-goal.Width)*left);
    }

    internal void Stop()
    {
        if(composition)CompositionTarget.Rendering-=Advance;
        composition=false;
        arm?.Abort();
        arm=null;
        timer?.Stop();
        origin=null;
    }
}
