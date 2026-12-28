using static Director.RangeRenderer;
using static System.Math;
using static Director.WorkspaceWidgets;

namespace Director;

public partial class Main
{
    TextBlock? selectedRange;
    void UpdateMemberRange(Unit? member)
    {
        if(selectedRange==null)return;
        double r=member==null||focus.Category=="static"?0:ReferenceRanges.Radius(member.Type,stores:member.Stores);
        selectedRange.Text=r>0?doc.Mission.Print.Distance(r):"—";
        selectedRange.ToolTip=(member?.Name??focus.Name)+(r>0?Ui.T(" · 当前单位参考射程"):Ui.T(" · 无已知射程"));
    }
    UIElement BriefRangeTools(Unit? member)
    {
        var toggle=new CheckBox{Content=Ui.T("攻击范围"),ToolTip=Ui.T("在膝板编辑地图和导演控制台上显示，导出文件不含攻击范围。")};
        toggle.SetBinding(CheckBox.IsCheckedProperty,new System.Windows.Data.Binding("IsChecked"){
            Source=RangeCheck,Mode=System.Windows.Data.BindingMode.TwoWay,
            UpdateSourceTrigger=System.Windows.Data.UpdateSourceTrigger.PropertyChanged});
        toggle.Click+=(_,_)=>ApplyRangeFilters();
        var filter=Link(Ui.T("筛选与颜色"),()=>{
            if(LayersPanel.Visibility!=Visibility.Visible)TapButton(LayerBtn);
            LayersPanel.UpdateLayout();RangeCheck.BringIntoView();RangeStyle.BringIntoView();
        });
        selectedRange=Hint("");
        UpdateMemberRange(member);
        return Columns((1.25,toggle),(.92,selectedRange),(1.12,filter));
    }
    void ApplyRangeFilters()
    {
        if(RangeCheck.IsChecked!=true)RangeSelection.IsChecked=false;
        bool pick=RangeSelection.IsChecked==true;
        if(!pick || !Map.Ranges.Selection)Map.ClearRangePick();
        RangePickHint.Visibility=pick?Visibility.Visible:Visibility.Collapsed;
        RangeCategoriesHint.Visibility=RangeCategories.Visibility=pick?Visibility.Collapsed:Visibility.Visible;
        Map.Ranges = new(RangeCheck.IsChecked==true, RangeSelection.IsChecked==true, ThreatRed.IsChecked==true,
            ThreatBlue.IsChecked==true, RangeDraft.IsChecked==true, RangeAir.IsChecked==true, RangeHelo.IsChecked==true,
            RangeShip.IsChecked==true, RangeSam.IsChecked==true, RangeGround.IsChecked==true);
        Map.Overlay();
    }
}
internal record RangeFilter(bool Enabled=false,bool Selection=false,bool Red=true,bool Blue=true,bool Draft=true,
    bool Air=true,bool Helo=true,bool Ship=true,bool Sam=true,bool Ground=true)
{
    internal bool Show(string side,string kind,bool selected,bool sam) =>
        Selection ? selected && kind!="static" : (side=="blue" ? Blue : side=="red" && Red) &&
        kind switch
        {
            "plane" or "air"=>Air,"helo" or "helicopter"=>Helo,"ship"=>Ship,
            "vehicle" or "ground"=>sam?Sam:Ground, _=>false
        };
}
internal static class ReferenceRanges
{
    // Metres from the DCS 2.9.34 editor and Quaggles/dcs-lua-datamine
    // 057822e31f59: ThreatRange, effective_fire_distance and missile Range_max.
    static readonly Dictionary<(char,string),int> reference=[];
    static ReferenceRanges()
    {
        using var source=typeof(ReferenceRanges).Assembly.GetManifestResourceStream("Director.Ranges.tsv");
        if(source==null)return;
        using var input=new StreamReader(source);
        while(input.ReadLine() is string line)
        {
            var a=line.Split('\t');
            reference[(a[0][0],a[1])]=int.Parse(a[2],CultureInfo.InvariantCulture);
        }
    }
    internal static bool Sam(string model,UnitType? type) => reference.ContainsKey(('S',model)) ||
        type?.Attributes.Contains("Air Defence")==true || type?.Attributes.Contains("AAA")==true;
    static string Key(string s)=>new string(s[(s.LastIndexOf('.')+1)..].Where(char.IsAsciiLetterOrDigit).ToArray()).ToLowerInvariant();
    internal static double Radius(string model, UnitType? type=null, Member? live=null, IEnumerable<string>? stores=null)
    {
        if(live?.Ammo==0) return 0;
        double r=type?.Threat>0 ? type.Threat : reference.GetValueOrDefault(('U',model));
        if(live!=null)
        {
            if(live.Threat>0) return live.Threat;
            foreach(var name in live.Weapons)
                r=Max(r,reference.GetValueOrDefault(('W',Key(name))));
        }
        if(stores!=null)
            foreach(var item in stores) r=Max(r,reference.GetValueOrDefault(('P',item)));
        return r;
    }
}

public sealed partial class MapPane
{
    internal RangeFilter Ranges = new();
    void ResetRanges(CameraView? reuseAt=null)
    {
        RenderedRanges=0;
        rangeFrames.Reset(reuseAt);
    }
    internal string RangeReadout(Member m)
    {
        double radius=ReferenceRanges.Radius(m.Model,Types?.GetValueOrDefault(m.Model),m);
        return m.Ammo==0 ? Ui.T("无可用弹药") : (radius>0 ? Ui.F($"参考射程 {radius/1000:0.##} km") : Ui.T("无已知射程")) +
            (m.Ammo is int n ? Ui.F($"   ·   弹药 {n:N0}") : "");
    }
    internal int RenderedRanges { get; private set; }
    internal int ShadedRanges=>rangeFrames.Shaded;
    internal int CutRanges=>rangeFrames.Cut;
    void DrawRanges(DrawingContext dc,CameraView cam)
    {
        RenderedRanges=0;
        var items=rangeItems;
        items.Clear();
        // A new supersampled still does not change a sphere's projection.
        // Only a draped overlay needs the current camera mesh to locate pixels.
        var surface=visibilityOptions.Draped(Depth)?cam.Surface:Scene!.Data;
        double pad=RangePadding;
        void Draw(string team,string kind,bool chosen,string model,Geo pos,double? alt,Member? u=null,
            UnitType? type=null,IEnumerable<string>? stores=null,bool draft=false,bool playback=false,bool agl=false)
        {
            if(!Ranges.Show(team,kind,chosen,!Ranges.Selection && Ranges.Sam!=Ranges.Ground && ReferenceRanges.Sam(model,type)))return;
            double r=ReferenceRanges.Radius(model,type,u,stores);
            if(!pos.Valid || !double.IsFinite(r) || r<=0 || r>2e6 || r*cam.Scale<.5)return;

            var paint=team switch {"red"=>RedEnvelope,"blue"=>BlueEnvelope,_=>NeutralEnvelope};
            bool moving=draft || playback || u!=null && liveTimeline.Moving(u);
            if(!Depth)
            {
                var center=cam.Project(pos,0);
                double px=r*cam.Scale*Max(1,Nav.XScale(Presented.Center.Lat)/Nav.XScale(pos.Lat));
                px+=pad;
                if(center.X < -px || center.X>ActualWidth+px || center.Y< -px || center.Y>ActualHeight+px)return;
            }
            else if(Abs(Presented.X(pos))>r+Presented.Width*3 || Abs(Presented.Y(pos))>r+Presented.Width*5+50000)return;
            int steps=0;
            double height=0;
            if(Depth || visibilityOptions.Ground)
            {
                bool slice=visibilityOptions.Draped(Depth);
                bool ground=kind is "ground" or "vehicle" or "ship";
                agl=ground || agl || !alt.HasValue;
                height=ground ? (slice?visibilityOptions.Source:0) : alt??0;
                // The displayed surface is only a culling hint. Resolve the
                // actual source altitude on the analysis lattice off the UI thread.
                double hint=surface.Height(pos);
                double z=agl?hint+height:Max(hint,height);
                if(Depth && !RangeOnScreen(cam,pos,z-(slice?visibilityOptions.Target:0),r,pad))return;
                steps=slice?1:192;
            }
            items.Add(new(new(pos,height,r,steps){Agl=agl},paint,draft,moving));
            RenderedRanges++;
        }
        if(Live && State!=null)
        {
            foreach(var g in State.Groups.Values)
            {
                if(g.Kind=="static" || Ranges.Selection && g.Id!=RangeGroupId)continue;
                foreach(var member in g.Members)
                {
                    if(!Shows(g,member))continue;
                    var m=DisplayMember(member);
                    Draw(g.Side,g.Kind,g.Id==RangeGroupId,m.Model,m.At,m.Alt,m,Types?.GetValueOrDefault(m.Model));
                }
            }
            if(Ranges.Draft || Ranges.Selection)
                foreach(var d in Previews.Where(p=>!p.Frozen && Shows(p) && (!Ranges.Selection || p==rangePick?.Preview)))
                    foreach(var m in d.Members)
                    {
                        Draw(d.Country.Side,d.Type.Kind,d==rangePick?.Preview,d.Type.Model,m.At,
                            m.Alt,null,d.Type,d.Stores.Values.Select(x=>x.Clsid),true,agl:d.Agl);
                    }
        }
        else if(!Live && Offline?.Theatre==Atlas?.Region && Offline!=null)
        {
            foreach(var g in Offline.Groups)
            {
                if(g.Category=="static" || Ranges.Selection && g!=RangeFlight) continue;
                var w=g.Points.Count==0?null:Time is double t && g.Selected ? Flight.At(g.Plan(),t) : g.Points[0];
                foreach(var u in g.Units)
                {
                    if(!Shows(g,u))continue;
                    Geo? at=u.Location;
                    double? alt=u.Height;
                    bool agl=false;
                    if(w!=null && (at==null || Time!=null && g.Selected))
                    {
                        at=w.Pos;
                        agl=w.Agl;alt=w.Alt;
                    }
                    if(at is Geo p) Draw(g.Side,g.Category,g==RangeFlight,u.Type,p,alt,stores:u.Stores,playback:Time!=null && g.Selected,agl:agl);
                }
            }
        }
        if(visibilityOptions.Ground || Depth || items.Count>64)
        {
            PresentRanges(dc,cam,surface,items,pad);
            return;
        }
        rangeFrames.Reset();
        // Small plans stay native. In the briefing, composite each side's
        // fill only once even where several launchers share a site.
        if(!Live)
        {
            foreach(var side in items.GroupBy(i=>i.Paint))
            {
                dc.PushOpacity(side.Key.Opacity);
                foreach(var item in side)Circle(item,side.Key.Solid,null);
                dc.Pop();
            }
        }
        foreach(var item in items)Circle(item,Live?item.Paint.Fill:null,item.Draft?item.Paint.Dash:item.Paint.Edge);
        void Circle(RangeItem item,Brush? fill,Pen? edge)
        {
            double pixels=item.Key.Radius*cam.Scale;
            dc.DrawEllipse(fill,edge,cam.Project(item.Key.At,0),pixels,pixels);
        }
    }
    Envelope NeutralEnvelope=new(Color.FromRgb(153,111,34),86);
    Envelope BlueEnvelope=new(Color.FromRgb(15,108,255),86),RedEnvelope=new(Color.FromRgb(255,49,62),86);
    internal void StyleRanges(Color red,Color blue,int transparency)
    {
        if(RedEnvelope.Color==red && BlueEnvelope.Color==blue && RedEnvelope.Opacity==1-transparency/100d)return;
        NeutralEnvelope=new(Color.FromRgb(153,111,34),transparency);
        RedEnvelope=new(red,transparency);BlueEnvelope=new(blue,transparency);
        Overlay();
    }
    ShadowPaint? shadowPaint;
    internal void StyleShadow(bool enabled,Color color,int transparency)
    {
        if(enabled && shadowPaint is {} old && old.Color==color && old.Alpha==1-transparency/100d)return;
        if((!enabled || transparency==100) && shadowPaint==null)return;
        shadowPaint=null;
        if(enabled && transparency<100)
        {
            shadowPaint=new(color,1-transparency/100d);
        }
        Overlay();
    }
}
