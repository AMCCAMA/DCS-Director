namespace Director;

// UI commands own neither the camera state nor the list of map bookmarks.
internal sealed class MapNavigation(MapPane map)
{
    internal AtlasCache Atlases {get;}=new();
    static readonly string[] styles = ["relief", "contour", "grid", "sat"];
    internal static readonly Dictionary<string, Geo[]> Cities = new()
    {
        ["Caucasus"] = [new(41.644, 41.636), new(43.044, 42.725), new(41.656, 41.635)],
        ["Syria"] = [new(33.519, 36.302), new(36.199, 37.154), new(35.525, 35.784)],
        ["PersianGulf"] = [new(25.205, 55.273), new(25.26, 55.31), new(25.076, 55.141)],
        ["MarianaIslands"] = [new(13.508, 144.814), new(13.484, 144.783), new(15.207, 145.719)]
    };
    static readonly Dictionary<string, View[]> waterViews = new()
    {
        ["Caucasus"] = [new(new(42.751, 42.038), 23000), new(new(43.031, 42.720), 12900)],
        ["Syria"] = [new(new(35.91, 38.29), 72000), new(new(35.93, 39.035), 21500)],
        ["PersianGulf"] = [new(new(29.37, 53.82), 74000), new(new(25.235, 55.315), 20700)],
        ["MarianaIslands"] = [new(new(13.355, 144.70), 12500), new(new(13.51, 144.79), 70000)],
        ["MarianasWWII"] = [new(new(13.355,144.70),12500),new(new(15.185,145.714),20500)]
    };
    static readonly Geo[] marianas1944=[new(13.477,144.753),new(15.204,145.72),new(14.965,145.62)];
    int waterIndex, cityIndex, landscapeIndex;
    int viewIndex;
    Geo[] CityPoints=>map.Atlas?.Region is not {} name ? [] :
        name=="MarianasWWII"?marianas1944:Cities.GetValueOrDefault(name)??[];
    internal bool HasCities=>CityPoints.Length>0;
    internal bool HasWater=>map.Atlas!=null && waterViews.ContainsKey(map.Atlas.Region);
    internal void Attach(Atlas atlas,bool roads)
    {
        atlas.EnableRoads(roads);
        map.SetAtlas(atlas);
        waterIndex=cityIndex=landscapeIndex=0;
    }
    internal static int StyleIndex(string style)=>Math.Max(0,Array.IndexOf(styles,style));
    internal void SetStyle(int index,bool redraw)
    {
        if((uint)index>=styles.Length)return;
        map.Mode=styles[index];
        if(redraw)map.Schedule();
    }
    internal void SetTerrain(bool? roads=null,bool? buildings=null,bool? detail=null)
    {
        if(roads.HasValue)map.Atlas?.EnableRoads(roads.Value);
        if(buildings.HasValue)map.Buildings=buildings.Value;
        if(detail.HasValue)map.Ultra=detail.Value;
        map.Schedule();
    }

    internal Task ApplyGraphics(SceneProfile next)
    {
        SceneSettings.Change(next);
        Task change=Task.CompletedTask;
        if(next.Gpu!=map.Graphics.Gpu || next.Gpu && next.Adapter!=map.Graphics.Adapter)
            change=GpuTerrain.Configure(next);
        else if(next.Gpu)
            GpuTerrain.WarmShaders(next);
        map.UseProfile(next);
        return change;
    }

    internal void SetProjection(bool depth)
    {
        map.Depth=depth;
        map.Redraw();
        map.Schedule();
    }

    internal void Restore(Project project)
    {
        map.Offline=project.Mission;
        map.Statics=project.Mission.Groups.Where(g=>g.Category=="static").ToList();
        map.Mode=styles[StyleIndex(project.Style)];
        map.Names=project.Layers?.GetValueOrDefault("town",true)??true;
        map.Buildings=project.Layers?.GetValueOrDefault("build",true)??true;
        map.ShowStatic=project.Layers?.GetValueOrDefault("statics",true)??true;
    }

    internal Project Capture(Mission mission,string focusId)=>new(mission,
        mission.Groups.Where(g=>g.Selected).Select(g=>g.Id).ToArray(),focusId,map.Mode,
        Layers:new() {{"town",map.Names},{"build",map.Buildings},{"statics",map.ShowStatic}});

    internal void ShowCity()
    {
        var cities=CityPoints;
        if(cities.Length==0)return;
        map.Target=null;
        map.Buildings=true;
        map.Yaw=map.Depth?26:0;
        map.Pitch=37;
        map.Go(new(cities[cityIndex++%cities.Length],1250),false);
    }
    internal (int Number,int Total) ShowWater()
    {
        var views=waterViews[map.Atlas!.Region];
        int index=waterIndex;
        waterIndex=(index+1)%views.Length;
        map.Target=null;
        map.Go(views[index],false);
        return (index+1,views.Length);
    }
    internal void Explore()
    {
        var camera = (viewIndex++ % 3) switch
        {
            0 => (new Geo(42.723812, 42.789381), 12165, 39, 24),
            1 => (new Geo(43.031, 42.720), 12900, 42, -24),
            _ => (new Geo(42.723812, 42.789381), 1580, 46, 30)
        };
        map.Depth = true; map.Target = null;
        map.Pitch = camera.Item3; map.Yaw = camera.Item4;
        map.Go(new(camera.Item1, camera.Item2), false);
    }
    internal LandscapeView? NextLandscape
    {
        get
        {
            var views=LandscapeView.In(map.Atlas?.Region);
            return views.Length==0?null:views[landscapeIndex%views.Length];
        }
    }
    internal void ShowLandscape(LandscapeView target)
    {
        landscapeIndex++;
        map.Target=null;
        map.Depth=true;
        map.Pitch=target.Pitch;
        map.Yaw=target.Yaw;
        map.Go(new(target.Center,target.Span),false);
    }
    internal void CycleHeight()
    {
        map.Vertical=map.Vertical switch {1=>1.5,1.5=>2,2=>3,_=>1};
        map.Redraw();
        map.Schedule();
    }
    internal void North()
    {
        map.Yaw=0;map.Pitch=36;
        map.Redraw();
        map.Schedule();
    }
    internal bool Fit(bool live,Snapshot? state,Flight focus)
    {
        var points = live
            ? state?.Groups.Values.SelectMany(g=>g.Members.Where(m=>map.Shows(g,m)).Select(m=>(at:m.At,alt:m.Alt,agl:false))).ToArray() ?? []
            : map.Routes.Union(map.AvailableSupport().Where(s=>focus.SupportIds.Contains(s.Id))).Where(map.Shows)
                .SelectMany(g=>g.Points.Select(w=>(at:w.Pos,alt:w.Alt,agl:w.Agl))).ToArray();
        if(live && points.Length==0 && state?.Bullseye is {} bull)points=[(bull,0,true)];
        if(points.Length==0)return false;
        map.FrameMarkers(points,live?points.Select(p=>p.at).ToArray():focus.Points.Select(w=>w.Pos).ToArray());
        return true;
    }
}
