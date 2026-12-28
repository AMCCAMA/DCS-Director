using System.Windows.Input;
using static System.Math;
namespace Director;

public sealed partial class MapPane
{
    readonly List<(Point Pin,Group Group,Member Unit)> sightTargets=[];
    bool probing;
    long nextProbe;
    internal async void UpdateRangeProbe(TextBlock label)
    {
        if(!Live || !Ranges.Enabled || (!Depth && !visibilityOptions.Ground) || RangeGroupId==null || !IsMouseOver ||
            Tool!="选择" || origin!=null || watching || State==null)
        {
            label.Visibility=Visibility.Collapsed;
            return;
        }
        long now=Environment.TickCount64;
        if(probing || now<nextProbe)return;
        nextProbe=now+125;
        probing=true;
        var cursor=Mouse.GetPosition(this);
        var selected=RangeGroupId;
        var settings=visibilityOptions;
        var filter=Ranges;
        var session=State.Session;
        try
        {
            var report=await ProbeAt(cursor);
            if(report==null || !Live || !IsMouseOver || RangeGroupId!=selected || settings!=visibilityOptions ||
               filter!=Ranges || session!=State?.Session || (Mouse.GetPosition(this)-cursor).Length>21 ||
               Tool!="选择" || origin!=null || watching)
            {
                label.Visibility=Visibility.Collapsed;
                return;
            }
            label.Text=report;
            label.Visibility=Visibility.Visible;
        }
        finally {probing=false;}
    }

    internal async Task<string?> ProbeAt(Point cursor)
    {
        if(Camera is not {} cam || RangeGroupId is not {} sourceId || State?.Groups.GetValueOrDefault(sourceId) is not {} source)return null;
        double near=21;
        Member? target=null;
        bool flying=false;
        foreach(var t in sightTargets)
        {
            double distance=(t.Pin-cursor).Length;
            if(distance>=near || t.Group.Id==source.Id)continue;
            near=distance;target=t.Unit;
            flying=t.Group.Kind is "air" or "plane" or "helo" or "helicopter";
        }
        if(target==null || !target.At.Valid)return null;
        var analysis=rangeFrames.Analysis;
        var sites=new List<RangeRenderer.RangeKey>();
        foreach(var original in source.Members)
        {
            if(!Shows(source,original))continue;
            var m=DisplayMember(original);
            var type=Types?.GetValueOrDefault(m.Model);
            if(!Ranges.Show(source.Side,source.Kind,true,ReferenceRanges.Sam(m.Model,type)))continue;
            double r=ReferenceRanges.Radius(m.Model,type,m);
            if(!m.At.Valid || !(r>0 && r<=2e6))continue;
            bool ground=source.Kind is "ground" or "vehicle" or "ship";
            double height=ground?(visibilityOptions.Draped(Depth)?visibilityOptions.Source:0):m.Alt;
            sites.Add(new(m.At,height,r,1){Agl=ground});
        }
        if(sites.Count==0)return Ui.T("当前编组无符合筛选的有效射程");
        var result=await Task.Run(()=>
        {
            var best=Sight.Outside;
            foreach(var s in sites)
            {
                double dx=(target.At.Lon-s.At.Lon)*Nav.XScale(s.At.Lat),dy=(target.At.Lat-s.At.Lat)*Nav.M;
                if(dx*dx+dy*dy>s.Radius*s.Radius)continue;
                if(analysis.For(s.At,s.Radius,default) is not {} data)return Sight.Unknown;
                double end=data.Height(target.At);
                end=flying?Max(end,target.Alt):end+2;
                var status=TraceSight(data,s.At,s.HeightOn(data),target.At,end,s.Radius);
                if(status>best)best=status;
                if(best==Sight.Clear)break;
            }
            return best;
        });
        if(!analysis.Current(Atlas) || Camera!=cam)return null;
        var text=result switch
        {
            Sight.Clear=>Ui.T("射程内 · 可通视"),Sight.Blocked=>Ui.T("射程内 · 地形遮挡"),
            Sight.Unknown=>Ui.T("高程数据不足"),_=>Ui.T("超出参考射程")
        };
        return Ui.F($"通视估算  {text}  /  {target.Name}");
    }

    // A direct profile at the displayed target height, independent of
    // the area's selected AGL, screen resolution and visible map bounds.
    enum Sight { Outside, Blocked, Unknown, Clear }
    static Sight TraceSight(SightSurface data,Geo from,double h0,Geo to,double h1,double radius)
    {
        double lat=to.Lat-from.Lat,lon=to.Lon-from.Lon;
        double dx=lon*Nav.XScale(from.Lat),dy=lat*Nav.M,rise=h1-h0;
        double d2=dx*dx+dy*dy;
        if(d2>radius*radius)return Sight.Outside;
        data.Sample(from.Lat,from.Lon,Nav.MercY(from.Lat),out var start);
        data.Sample(to.Lat,to.Lon,Nav.MercY(to.Lat),out var end);
        if(start<=0 || end<=0)return Sight.Unknown;
        if(d2+rise*rise>radius*radius)return Sight.Outside;
        int n=Clamp((int)Ceiling(Sqrt(d2)/Clamp((data.Near.Local?.Spacing??40)*.5,2,25)),2,4096);
        bool missing=false;
        for(int i=1;i<n;i++)
        {
            double t=(double)i/n,y=from.Lat+t*lat;
            double h=data.Sample(y,from.Lon+t*lon,Nav.MercY(y),out double step);
            if(step<=0)missing=true;
            else if(h>h0+rise*t+.001)return Sight.Blocked;
        }
        return missing?Sight.Unknown:Sight.Clear;
    }
}
