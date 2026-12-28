using static Director.WorkspaceWidgets;
namespace Director;

public partial class Main
{
    // Review windows never inspect real profiles. The discovery review supplies
    // its own process list and temporary Saved Games tree.
    HostDiscovery? discovery = SceneSettings.SavePreferences ? new() : null;
    Task<RunningHost[]>? hostScan;
    RunningHost[] runningHosts = [];
    RunningHost? chosenHost;
    bool automaticHost = true, connecting, waitingForHost;
    long nextHostScan;
    int hostRevision;

    CheckBox AutomaticHostSwitch(Action? refresh = null)
    {
        var box = new CheckBox
        {
            Name = "AutomaticHost", Content = Ui.T("自动识别本机主机"), IsChecked = automaticHost,
            IsEnabled = !server.Connected && !sending, Margin = new(4, 5, 3, 5),
            ToolTip = Ui.T("识别正在开服的专服或客户端。关闭后可手动选择目录。")
        };
        box.Click += async (_, _) =>
        {
            if (server.Connected || sending) return;
            automaticHost = box.IsChecked == true;
            ClearHostChoice();
            if (live) LiveEditor();
            if (automaticHost) await DetectHosts();
            refresh?.Invoke();
        };
        return box;
    }

    void ClearHostChoice()
    {
        hostRevision++;
        chosenHost = null;
        runningHosts = [];
        nextHostScan = 0;
    }

    void HostOptions()
    {
        FixedHead.Children.Add(AutomaticHostSwitch());
        FixedHead.Children.Add(HostSwitch());
        FixedHead.Children.Add(Rule(10));
        if (automaticHost && runningHosts.Length > 1 && !server.Connected)
        {
            Add(Heading(Ui.T("多台主机运行中，请选择")));
            foreach (var host in runningHosts)
            {
                var button = Btn(host.Label, () => TryUi(() =>
                {
                    if (server.Connected || sending) return;
                    server.Configure(host.Profile, host.Dedicated);
                    chosenHost = host;
                    hostRevision++;
                    LiveEditor();
                }));
                button.ToolTip = host.Profile;
                Accent(button, chosenHost == host);
                Add(button);
            }
        }
        var detected = automaticHost && chosenHost != null;
        if (automaticHost && runningHosts.Length == 0 && discovery != null)
            Add(Hint(Ui.T("尚未识别到开服实例，暂用当前目录。")));
        Add(Heading(detected ? Ui.T("已识别运行中的主机") : Ui.T("当前配置目录")));
        Add(Tip(server.Profile));
    }

    // Called on the UI timer. No filesystem or process enumeration on this thread.
    void WatchHosts()
    {
        if (server.Current != null) waitingForHost = false;
        if (!live || !automaticHost || discovery == null || connecting || sending || busy ||
            (server.Connected && !waitingForHost) || Environment.TickCount64 < nextHostScan ||
            hostScan is { IsCompleted: false } || OwnedWindows.Count != 0) return;
        _ = DetectHosts();
    }

    async Task<bool> DetectHosts()
    {
        if (!automaticHost || discovery == null) return true;
        if (server.Connected && !waitingForHost) return true;
        int revision = ++hostRevision;
        nextHostScan = Environment.TickCount64 + 3000;
        try
        {
            if (hostScan is not { IsCompleted: false }) hostScan = server.FindHosts(discovery);
            var hosts = await hostScan;
            if (revision != hostRevision || !IsLoaded || sending || server.Current != null ||
                (server.Connected && !waitingForHost)) return false;

            bool changed = !runningHosts.SequenceEqual(hosts);
            runningHosts = hosts;
            // A new set of simultaneous hosts needs an explicit choice.
            if (changed) chosenHost = hosts.Length == 1 ? hosts[0] : null;
            if (hosts.Length > 1 && chosenHost == null)
            {
                if (waitingForHost) { server.Disconnect(); waitingForHost = false; }
                if (live && changed) LiveEditor();
                return false;
            }

            if (chosenHost is { } host)
            {
                bool switchProfile = host.Dedicated != server.Dedicated ||
                    !string.Equals(host.Profile, server.Profile, StringComparison.OrdinalIgnoreCase);
                bool resume = waitingForHost && server.Connected;
                waitingForHost = false;
                if (switchProfile)
                {
                    if (resume) server.Disconnect();
                    server.Configure(host.Profile, host.Dedicated);
                    RefreshHostButton();
                    if (resume) server.Connect();
                }
            }
            if (live && changed) LiveEditor();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException
                                  or EntryPointNotFoundException or DllNotFoundException or System.ComponentModel.Win32Exception)
        {
            if (revision != hostRevision) return false;
            ClearHostChoice();
            nextHostScan = Environment.TickCount64 + 5000;
            if (live) LiveEditor();
            Say(e.Message, true);
            return false;
        }
    }
}
