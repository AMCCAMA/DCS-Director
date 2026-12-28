using System.Net;
using System.Windows.Threading;
using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

// One modal view per opening. Hosting belongs to Server and outlives this view.
internal sealed class SharingDialog(Server server, Action<string> copy, Action<IPEndPoint?> changed)
{
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    readonly StackPanel root = new() { Margin = new(18, 8, 18, 16) };
    readonly string? mission = server.Current?.Session;
    (IPAddress? Address, int Port) previous;
    RemoteHost? displayedRoom;
    (int Id, int Grant)[]? roster;
    Action? refreshConnection;

    internal UIElement Content => new ScrollViewer { Content=root, VerticalScrollBarVisibility=ScrollBarVisibility.Auto };

    internal void Show(Window sheet, IPAddress? address, int port)
    {
        previous = (address, port);
        timer.Tick += Refresh;
        try
        {
            timer.Start();
            Render();
            sheet.ShowDialog();
        }
        finally
        {
            timer.Stop();
            timer.Tick -= Refresh;
        }
    }

    void Refresh(object? sender, EventArgs args) => Render();

    void Render()
    {
        if (server.Current is not { } current || current.Session != mission || server.Remote)
        {
            timer.Stop();
            refreshConnection = null;
            root.Children.Clear();
            root.Children.Add(Tip(Ui.T("任务已结束或切换，共享已停止。")));
            return;
        }

        var room = server.Sharing;
        var users = room?.Guests ?? [];
        var grants = users.Select(x => (x.Id, x.Grant)).ToArray();
        // Keep partially entered addresses and clipboard feedback across timer ticks.
        if (room == displayedRoom && roster != null && roster.SequenceEqual(grants))
        {
            refreshConnection?.Invoke();
            return;
        }

        displayedRoom = room;
        roster = grants;
        refreshConnection = null;
        root.Children.Clear();
        if (room == null) ShowSetup(current.Title);
        else ShowActive(room, users);
    }

    void ShowSetup(string title)
    {
        root.Children.Add(Heading(Ui.T("共享当前任务")+"  ·  "+title));
        var fields = new ShareAddressForm(root, server.Profile, previous.Address, previous.Port);
        root.Children.Add(Hint(Ui.T("持邀请码者可查看双方单位和玩家昵称。授权指挥后可执行放置、移除、航路和特效等操作。")));
        var error = Hint("");
        error.Foreground = B(Hot);
        root.Children.Add(error);
        var start = Btn(Ui.T("开启共享"), () =>
        {
            try
            {
                if (server.Current?.Session != mission || server.Remote) throw new IOException(Ui.T("任务已切换"));
                var (local, player) = fields.Endpoints();
                server.StartSharing(local.Address, local.Port, player);
                previous = (local.Address, local.Port);
                Render();
                changed(local);
            }
            catch (Exception e) when (e is not OutOfMemoryException) { error.Text = e.Message; }
        }, true);
        start.Name = "StartSharing";
        start.MinHeight = 42;
        start.SetBinding(UIElement.IsEnabledProperty, new System.Windows.Data.Binding(nameof(UIElement.IsEnabled)) { Source=fields.Refresh });
        root.Children.Add(start);
    }

    void ShowActive(RemoteHost room, RemoteGuest[] users)
    {
        var stop = Destructive(Btn(Ui.T("停止共享"), () =>
        {
            if (server.Sharing != room) return;
            server.StopSharing();
            Render();
            changed(null);
        }));
        root.Children.Add(Beside(Heading(Ui.T("玩家连接地址")+"   "+room.PlayerEndpoint), stop));
        var copyNote = Hint(Ui.T("请私下发送邀请码。新成员默认只读，授权前请核实身份。"));
        var copyAddress = Btn(Ui.T("复制连接地址"), () =>
        {
            try { copy(room.PlayerEndpoint.ToString()); copyNote.Text=Ui.T("已复制地址和端口，请另发邀请码。"); }
            catch (System.Runtime.InteropServices.COMException e) { copyNote.Text=e.Message; }
        });
        copyAddress.Name = "CopyAddress";
        var listening = Hint("");
        listening.Name = "ListeningAddresses";
        root.Children.Add(Beside(listening, copyAddress));
        var updateInvites = AddInvitationControls(room.Invites, copyNote);
        var activity = Hint("");
        activity.Name = "ConnectionHistory";
        root.Children.Add(new Border { Child=activity, Background=B("#EFF5FC"), Padding=new(9,4,9,4),
            Margin=new(3,6,3,0), CornerRadius=new(9) });
        long refreshNetwork = 0;
        refreshConnection = () =>
        {
            if (Environment.TickCount64 >= refreshNetwork)
            {
                refreshNetwork = Environment.TickCount64 + 3000;
                var endpoint = room.LocalEndpoint;
                listening.Text = (endpoint.Address.Equals(IPAddress.Any)
                    ? Ui.T("自动 · 所有本机 IPv4 网卡")+"   TCP "+endpoint.Port
                    : Ui.T("本机监听 IP")+"   "+endpoint)+"\n"+Ui.T("当前网卡地址")+"  "+ShareAddressForm.LocalList();
            }
            activity.Text = room.Activity;
            updateInvites();
        };
        refreshConnection();
        root.Children.Add(Heading(Ui.F($"远程成员  {users.Length} / {RemoteHost.Capacity}")));
        if (users.Length == 0) root.Children.Add(Hint(Ui.T("等待远程玩家连接…")));
        foreach (var guest in users) AddGuest(room, guest);
    }

    void AddGuest(RemoteHost room, RemoteGuest guest)
    {
        var toggle = Btn(guest.Controller ? Ui.T("撤销指挥") : Ui.T("授权指挥"), () =>
        {
            if (room.Contains(guest)) guest.SetControl(!guest.Controller);
            Render();
        });
        toggle.Name = "GrantControl";
        var kick = Destructive(Btn(Ui.T("断开"), () => { room.Remove(guest); Render(); }));
        var label = Pair($"#{guest.Id}   {guest.Name}", guest.Address+"   ·   "+(guest.Controller ? Ui.T("协同指挥") : Ui.T("只读")));
        label.ToolTip = guest.Address;
        root.Children.Add(Columns((2.1,label),(1.15,toggle),(.8,kick)));
    }

    Action AddInvitationControls(RemoteInvitations invites,TextBlock note)
    {
        Button? revoke=null,clear=null;
        var pending=Hint("");
        var permanent=Hint("");
        void Update()
        {
            if(revoke==null || clear==null) return;
            clear.IsEnabled=invites.Pending>0;
            revoke.IsEnabled=invites.HasLong || invites.Unreadable;
            pending.Text=Ui.T("每码限用一次，停止共享后失效。待用")+" "+invites.Pending;
            permanent.Text=invites.Unreadable ? Ui.T("长期码无法读取，请先撤销再重新生成。") :
                invites.HasLong ? Ui.T("已启用，重开共享后仍有效。") : Ui.T("尚未启用。首次复制后可跨任务复用。");
        }
        void Change(Action action,string message)
        {
            try { action(); note.Text=message; }
            catch(Exception e) when(e is not OutOfMemoryException) { note.Text=e.Message; }
            Update();
        }
        var once=Btn(Ui.T("复制新单次码"),()=>Change(()=>invites.SingleCode(copy),Ui.T("已复制新的单次码。")));
        once.Name="CopySingle";
        clear=Link(Ui.T("清空单次码"),()=>Change(invites.ClearSingles,Ui.T("单次码已清空，现有连接不受影响。")));
        clear.Name="ClearSingle";
        var reusable=Btn(Ui.T("复制长期码"),()=>Change(()=>copy(invites.LongCode()),Ui.T("已复制长期码，请仅发给长期成员。")));
        reusable.Name="CopyLong";
        revoke=Link(Ui.T("撤销长期码"),()=>Change(invites.RevokeLong,Ui.T("长期码已撤销，现有连接不受影响。")));
        revoke.Name="RevokeLong";
        root.Children.Add(Columns((2.3,pending),(1.2,once),(1,clear)));
        root.Children.Add(Columns((2.3,permanent),(1.2,reusable),(1,revoke)));
        root.Children.Add(note);
        Update();
        return Update;
    }
}
