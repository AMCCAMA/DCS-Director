using System.Diagnostics;
using System.Runtime.InteropServices;
using static System.Math;

namespace Director;

// One simulation clock for symbols, hit testing, ranges and trails. Callers
// supply Stopwatch ticks, so receiving a snapshot needs no WPF render loop.
internal sealed class LiveTimeline
{
    internal readonly record struct Sample(double Time,Geo At,double Alt,double Heading);

    sealed class Track(Group group,Member member)
    {
        readonly string groupId=group.Id,native=group.Native,name=member.Name,model=member.Model;
        internal readonly List<Sample> Points=[];
        internal double LastMove {get;private set;}=double.NegativeInfinity;

        internal bool Matches(Group g,Member m)=>
            groupId==g.Id && native==g.Native && name==m.Name && model==m.Model;

        internal void Append(Member m,double seconds,double anchor,int history)
        {
            if(Points.Count>0)
            {
                var last=Points[^1];
                if(Abs(last.At.Lat-m.At.Lat)>.04 || Abs(last.At.Lon-m.At.Lon)>.1 || Abs(last.Alt-m.Alt)>3000)
                    Points.Clear();
                else if(last.At!=m.At || last.Heading!=m.Heading || last.Alt!=m.Alt)
                    LastMove=seconds;
                if(Points.Count>0 && last.Time==seconds)Points.RemoveAt(Points.Count-1);
            }
            Points.Add(new(seconds,m.At,m.Alt,m.Heading));
            // Keep the preceding fix to interpolate the left boundary.
            int cut=Max(0,Points.Count-(history>0?2400:5));
            while(cut+1<Points.Count && Points[cut+1].Time<anchor-history)cut++;
            if(cut>0)Points.RemoveRange(0,cut);
        }
    }

    readonly Dictionary<string,Track> tracks=[];
    readonly HashSet<string> present=[];
    long started;
    double anchor,cadence=.5,playRate=1;
    internal Snapshot? Current {get;private set;}
    internal double DisplayTime {get;private set;}

    internal bool Update(Snapshot? next,bool live,int trailSeconds,long now)
    {
        var prior=Current;
        double interval=Stopwatch.GetElapsedTime(started,now).TotalSeconds;
        double dt=(next?.Seconds??0)-(prior?.Seconds??0);
        bool same=live && next!=null && prior!=null && prior.Session==next.Session &&
            prior.Theatre==next.Theatre && dt is >=0 and <3;
        if(!same){tracks.Clear();cadence=.5;}
        bool animate=same && !next!.Paused && !prior!.Paused && dt>0 && interval<2;
        if(animate)
        {
            if(interval>.1)cadence=.8*cadence+.2*interval;
            anchor=Clamp(DisplayTime,prior!.Seconds-dt,prior.Seconds);
            playRate=(next!.Seconds-anchor)/Clamp(cadence+.14,.24,1.25);
        }
        else anchor=next?.Seconds??0;
        Current=next;
        started=now;
        bool moving=UpdateTracks(live?next:null,trailSeconds);
        DisplayTime=moving?anchor:next?.Seconds??0;
        return animate && moving;
    }

    bool UpdateTracks(Snapshot? snapshot,int trailSeconds)
    {
        present.Clear();
        if(snapshot==null)return false;
        bool moving=false;
        foreach(var group in snapshot.Groups.Values)
        {
            if(group.Kind=="static")continue;
            int history=trailSeconds>0 && group.Kind is "air" or "helo" ? trailSeconds : 0;
            foreach(var member in group.Members)
            {
                present.Add(member.Id);
                if(!tracks.TryGetValue(member.Id,out var track) || !track.Matches(group,member))
                    tracks[member.Id]=track=new(group,member);
                track.Append(member,snapshot.Seconds,anchor,history);
                moving|=track.Points.Count>1 && track.LastMove>anchor;
            }
        }
        foreach(var id in tracks.Keys.Where(id=>!present.Contains(id)).ToArray())tracks.Remove(id);
        return moving;
    }

    // Never extrapolate beyond the newest fix or play through a pause.
    internal bool Advance(long now)
    {
        if(Current is not {} current)return false;
        DisplayTime=Min(current.Seconds,anchor+Stopwatch.GetElapsedTime(started,now).TotalSeconds*playRate);
        return DisplayTime<current.Seconds;
    }

    internal bool Moving(Member m)=>m.Speed>.01 ||
        tracks.TryGetValue(m.Id,out var track) && track.LastMove>=anchor;

    // Borrowed only for the current synchronous draw, up to the next Update.
    internal ReadOnlySpan<Sample> History(string id)=>
        tracks.TryGetValue(id,out var track)?CollectionsMarshal.AsSpan(track.Points):ReadOnlySpan<Sample>.Empty;

    internal Member Display(Member m)
    {
        if(Current==null || DisplayTime>=Current.Seconds ||
           !tracks.TryGetValue(m.Id,out var track) || track.LastMove<=DisplayTime)return m;
        var points=track.Points;
        int end=points.Count-1;
        while(end>1 && points[end-1].Time>DisplayTime)end--;
        if(end<1)return m;
        var a=points[end-1]; var b=points[end];
        return Interpolate(m,a,b,Clamp((DisplayTime-a.Time)/(b.Time-a.Time),0,1));
    }

    internal static Member Interpolate(Member m,Sample a,Sample b,double t)
    {
        double Mix(double x,double y)=>x+(y-x)*t;
        return m with { At=new(Mix(a.At.Lat,b.At.Lat),Mix(a.At.Lon,b.At.Lon)),
            Alt=Mix(a.Alt,b.Alt),Heading=(a.Heading+IEEERemainder(b.Heading-a.Heading,360)*t+360)%360 };
    }
}
