using static Director.Ink;
using static System.Math;
namespace Director;
public partial class Main
{
    TextBlock? draftText;
    internal async Task Switch(bool target)
    {
        if (target == live || busy) return;
        hostRevision++;
        busy = true;
        try
        {
            if (live) serverView = Map.Area; else projectView = Map.Area;
            Map.SetWeapons(null);
            if(!target)Map.State=null;
            Map.ClearRangePick();
            live = target; Map.Live = target; playback.Stop(); Map.Time = null;
            RosterHint.Text=target?Ui.T("搜索玩家、编组、单位或型号"):Ui.T("搜索编组、单位、型号");
            Tabs(); ResetFilters(); Map.Draft.Clear(); Map.Target = null;
            if (!target)
            {
                await Region(doc.Mission.Theatre);
                Populate(); Editor(); Map.Go(projectView ?? View.Fit(focus.Points.Select(w => w.Pos)));
                return;
            }
            Map.State = server.Current;
            if (server.Current is { } same && same.Session == lastSession)
            {
                await Region(same.Theatre);
                if (server.Current?.Session == same.Session)
                {
                    SyncLive(); Populate(); LiveEditor();
                    if (serverView != null) Map.Go(serverView, false); else FitTo();
                }
                else SyncLive();
            }
            else if (server.Current != null) SyncLive();
            else
            {
                SyncLive();
                Say(Ui.T("连接本机主机或远程控制台后显示实时单位。"));
                await DetectHosts();
            }
        }
        catch (Exception ex) { Say(ex.Message, true); }
        finally { busy = false; }
    }
    async void Connect() => await ConnectHost();
    async Task ConnectHost()
    {
        if (connecting || !live) return;
        connecting = true;
        try
        {
            if (server.Connected)
            {
                bool remote = server.Remote;
                hostRevision++;
                waitingForHost = false;
                server.Disconnect();
                SyncLive();
                Say(remote ? Ui.T("远程连接已断开") : Ui.T("已断开，主机继续运行"));
            }
            else
            {
                if (!await DetectHosts())
                {
                    if (live && runningHosts.Length > 1) Say(Ui.T("多台主机运行中，请选择"), true);
                    return;
                }
                if (!live || server.Connected) return;
                server.Connect();
                waitingForHost = automaticHost && chosenHost == null && server.Current == null;
                Say(Ui.T("正在等待主机任务快照…"));
                SyncLive();
            }
        }
        catch (Exception ex) { Say(ex.Message, true); }
        finally { connecting = false; }
        Tabs();
    }
    void LiveLabels()
    {
        var s = server.Current;
        var unassigned=s==null ? "" : string.Join("、",s.Online);
        OnlineNames.Text=s is {Roster:false} ? Ui.T("玩家名单需要升级主机插件") : unassigned=="" ? "" : Ui.T("在线 · 未关联单位    ")+unassigned;
        OnlineNames.ToolTip=OnlineNames.Text;
        OnlineNames.Visibility=Vis(OnlineNames.Text!="");
        WeaponHint.Text = s is { WeaponFeed:false } ? Ui.T("当前主机插件不支持弹药跟踪，请在设置中升级。") : Ui.T("平移模式点击弹药，查看实时速度与海拔。");
    }
    async void SyncLive()
    {
        var s = server.Current;
        var prior=Map.State;
        bool redrawBase=Map.Measuring || Map.State?.BlueBull!=s?.BlueBull || Map.State?.RedBull!=s?.RedBull;
        Map.State = s;
        LiveLabels();
        if (s==null || s.Session!=lastSession) Map.SetWeapons(null);
        bool reset = (s?.Session ?? "") != lastSession;
        lastSession = s?.Session ?? "";
        if (reset)
        {
            ResetCommandPanel();
            Map.Draft.Clear(); liveId = ""; Map.Current = null; Map.Target = null;
            Map.Cancel(); SetTool("选择");
        }
        if (s == null) { Map.Current = null; Populate(); LiveEditor(); Map.Overlay(); return; }
        if (reset)
        {
            try
            {
                var atlas=await navigation.Atlases.Load(s.Theatre);
                if (!live || server.Current?.Session != s.Session) return;
                BindRegion(atlas);
                if(!live || server.Current is not {} latest || latest.Session!=s.Session)return;
                s=latest;
                liveId = s.Groups.Keys.FirstOrDefault() ?? "";
                if (serverView != null && s.Theatre == doc.Mission.Theatre) Map.Go(serverView); else FitTo();
                Say(Ui.T("正在显示 DCS 主机快照 · 选择编组查看各成员"));
            }
            catch (Exception ex) { Say(ex.Message, true); return; }
        }
        var previous = Map.Current;
        Map.Current = s.Groups.GetValueOrDefault(liveId);
        if (reset && Map.Current != null) SelectOrders(Map.Current);
        if (reset || !s.SameRoster(prior))
        {
            Populate();
            if (reset || panel == 2 && previous?.Native != Map.Current?.Native) LiveEditor();
        }
        if (panel == 2 && previous!=null && Map.Current!=null)
        {
            if(previous.Kind!=Map.Current.Kind || previous.Model!=Map.Current.Model ||
               previous.Members.Count!=Map.Current.Members.Count ||
               commandPage==3 && !previous.Members.Select(m=>m.Id).SequenceEqual(Map.Current.Members.Select(m=>m.Id)) ||
               previous.Lock!=Map.Current.Lock || previous.CrewKey!=Map.Current.CrewKey)
                LiveEditor();
            else if(!previous.Route.SequenceEqual(Map.Current.Route) || !previous.Levels.SequenceEqual(Map.Current.Levels))
            {
                Map.CurrentLeg=-1;
                if(commandPage==0)LiveEditor();
            }
        }
        RefreshMeasures();
        ConfirmDeployments(s);
        if (s.Protocol == 2 && catalogSession != s.Session) _ = LoadCatalog(s.Session);
        UpdateTelemetry(); UpdateDirectorStatus();
        if(redrawBase || reset)Map.Overlay();
    }
    void SelectLive(Group g, bool go)
    {
        Map.ClearRangePick();
        layout.SelectGroup();
        if(panel==3 && directorPage==2 && g.Kind!="static" && g.Members.Count>0)
        {
            recipient=OrderTarget.For(g,g.Members[0],true);
            SetTool("选择");ShowInspector();LiveEditor();if(go){Populate();FitGroup(g);}return;
        }
        ShowInspector();
        Map.ClearWeaponSelection();
        liveId = g.Id; Map.Current = g; Map.Draft.Clear(); SetTool("选择");
        commandPage=g.Kind=="static" ? 3 : 0;
        panel = 2; Map.CurrentLeg=-1; SelectOrders(g);DetailsScroll.ScrollToHome();
        Populate(); LiveEditor(); if (go) FitGroup(g); else Map.Overlay();
    }
}
