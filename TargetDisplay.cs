namespace Director;

public partial class Main
{
    void InitTargetDisplay()
    {
        CheckBox[] boxes=[TargetRed,TargetBlue,TargetNeutral,TargetCustom,TargetAir,TargetHelo,
            TargetShip,TargetSam,TargetGround,StaticCheck];
        void Apply()
        {
            Map.ShowStatic=StaticCheck.IsChecked==true;
            Map.SetTargets(new(TargetRed.IsChecked==true,TargetBlue.IsChecked==true,
                TargetNeutral.IsChecked==true,TargetCustom.IsChecked==true,TargetAir.IsChecked==true,
                TargetHelo.IsChecked==true,TargetShip.IsChecked==true,TargetSam.IsChecked==true,
                TargetGround.IsChecked==true));
            RefreshMeasures();
        }
        foreach(var box in boxes)box.Click+=(_,_)=>Apply();
        AllTargets.Click+=(_,_)=>{
            foreach(var box in boxes)box.IsChecked=true;
            Apply();
        };
        Map.RangeNotice=text=>Say(text);
    }
}

internal sealed record TargetDisplay(bool Red=true,bool Blue=true,bool Neutral=true,bool Custom=true,
    bool Air=true,bool Helo=true,bool Ship=true,bool Sam=true,bool Ground=true)
{
    internal bool Allows(string side,string kind,string model,UnitType? type=null)
    {
        if(!(side switch {"red"=>Red,"blue"=>Blue,"custom"=>Custom,_=>Neutral}))return false;
        return kind switch
        {
            "plane" or "air"=>Air,"helicopter" or "helo"=>Helo,"ship"=>Ship,"static"=>true,
            _=>Sam==Ground?Ground:ReferenceRanges.Sam(model,type)?Sam:Ground
        };
    }
}

public sealed partial class MapPane
{
    internal TargetDisplay Targets {get;private set;}=new();
    internal void SetTargets(TargetDisplay filter)
    {
        Targets=filter;
        ResetRanges(rangeFrames.Ready==null?null:Camera);
        Overlay();
    }
    internal bool Shows(Group group,Member member)=>(ShowStatic || group.Kind!="static") &&
        Targets.Allows(group.Side,group.Kind,member.Model,Targets.Sam==Targets.Ground?null:Types?.GetValueOrDefault(member.Model));
    bool Shows(Flight group,Unit unit)=>(ShowStatic || group.Category!="static") &&
        Targets.Allows(group.Side,group.Category,unit.Type);
    internal bool Shows(Flight g)=>g.Units.Count==0? (ShowStatic || g.Category!="static") &&
        Targets.Allows(g.Side,g.Category,""):g.Units.Any(u=>Shows(g,u));
    bool Shows(Deployment d)=>Targets.Allows(d.Country.Side,d.Type.Kind,d.Type.Model,d.Type);
    bool ShowsCurrent=>Current!=null && Current.Members.Any(m=>Shows(Current,m));

    // Inspecting a range must not change the active route, group orders,
    // export selection, playback time or an unsent draft.
    sealed record RangePick(string? LiveId=null,Flight? MissionGroup=null,Deployment? Preview=null);
    RangePick? rangePick;
    internal Action<string>? RangeNotice;
    bool PickingRange=>Ranges.Enabled && Ranges.Selection && Tool=="选择";
    internal void ClearRangePick()=>rangePick=null;
    string? RangeGroupId=>Ranges.Selection && rangePick!=null ? rangePick.LiveId : Current?.Id;
    Flight? RangeFlight=>Ranges.Selection && rangePick!=null ? rangePick.MissionGroup : Active;
    string? RangeSelectionId=>!Ranges.Selection ? null : !Live ? RangeFlight?.Id :
        rangePick?.Preview is {} d?"draft:"+Previews.IndexOf(d):RangeGroupId;
    (RangePick? Pick,string Label) FindRange(Point cursor,CameraView cam)
    {
        double near=21*21;
        RangePick? found=null;
        string label="";
        void Hit(Point point,string name,string? id=null,Flight? flight=null,Deployment? preview=null)
        {
            double dist=(point-cursor).LengthSquared;
            if(dist>=near)return;
            near=dist;found=new(id,flight,preview);label=name;
        }
        if(Live && State!=null)
        {
            foreach(var g in State.Groups.Values)
                foreach(var m in g.Members)
                {
                    if(!Shows(g,m))continue;
                    var shown=DisplayMember(m);
                    Hit(cam.Project(shown.At,shown.Alt),g.Name,g.Id);
                }
            foreach(var d in Previews)
                if(!d.Frozen && Shows(d))foreach(var m in d.Members)
                    Hit(DraftPoint(cam,d,m),d.Type.Model,preview:d);
        }
        else if(!Live && Offline?.Theatre==Atlas?.Region && Offline!=null)
        {
            foreach(var (g,u,pos) in MissionUnits())
                if(Time==null || !g.Selected || g.Category=="static")
                    Hit(cam.Project(pos,u.Height),g.Name,flight:g);
            foreach(var g in Offline.Groups)
            {
                if(g.Points.Count==0 || !Shows(g) || g.Category=="static")continue;
                bool playing=Time.HasValue && g.Selected;
                if(!playing && g.Units.Any(u=>u.Location!=null))continue;
                var w=playing?Flight.At(g.Plan(),Time!.Value):g.Points[0];
                double h=cam.Surface.Height(w.Pos);
                Hit(cam.Project(w.Pos,w.Agl?h+w.Alt:Math.Max(h,w.Alt)),g.Name,flight:g);
            }
        }
        return (found,label);
    }
    // Start the terrain read on button-down. Only button-up commits the
    // selection, and dragging away can discard the speculative work.
    internal void PrimeRangePick(Point cursor,CameraView cam)
    {
        rangeFrames.CancelPrime();
        if(!PickingRange || Atlas==null || !Depth && !visibilityOptions.Ground)return;
        var (pick,_)=FindRange(cursor,cam);
        if(pick==null)return;
        Geo at=default;double radius=0;
        void Consider(Geo p,double r)
        {
            if(!p.Valid || !double.IsFinite(r) || r<=radius || r>2e6)return;
            at=p;radius=r;
        }
        if(pick.LiveId!=null && State?.Groups.GetValueOrDefault(pick.LiveId) is {} group)
        {
            foreach(var member in group.Members)
                if(Shows(group,member))Consider(DisplayMember(member).At,
                    ReferenceRanges.Radius(member.Model,Types?.GetValueOrDefault(member.Model),member));
        }
        else if(pick.MissionGroup is {} flight)
        {
            foreach(var unit in flight.Units)
                if(Shows(flight,unit) && (unit.Location??flight.Points.FirstOrDefault()?.Pos) is {} pos)
                    Consider(pos,ReferenceRanges.Radius(unit.Type,stores:unit.Stores));
        }
        if(radius>0)_=rangeFrames.Prime(at,radius);
    }
    internal bool TryPickRange(Point cursor,CameraView cam)
    {
        if(!PickingRange)return false;
        var (found,label)=FindRange(cursor,cam);
        if(found==null)return false;
        if(rangePick==found && rangeFrames.Request!=null)return true;
        rangePick=found;
        ResetRanges();
        Overlay();
        // InvalidateVisual posts the new draw. Read the new count only after
        // the render pass, and ignore a superseded click.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>
        {
            if(!ReferenceEquals(rangePick,found) || !PickingRange)return;
            RangeNotice?.Invoke(label+(RenderedRanges==0?Ui.T("  ·  无弹药或缺少射程数据"):Ui.F($"  ·  显示 {RenderedRanges} 个单位的攻击范围")));
        }));
        return true;
    }
}
