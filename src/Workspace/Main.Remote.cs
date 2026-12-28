using System.Net;
using System.Windows.Automation;
using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

public partial class Main
{
    (string Host, string Nickname, int Port) lastJoin = ("", "", RemoteProtocol.DefaultPort);
    (bool Remote, bool Control, int Guests) remoteStatus = (false, true, -1);
    int sharePort = RemoteProtocol.DefaultPort;
    IPAddress? shareAddress;

    void InitRemote()
    {
        MenuRemote.Click += (_,_) => { ModeFly.Visibility = Visibility.Collapsed; OpenRemote(); };
        ShareBtn.Click += (_,_) => OpenRemote();
    }

    void OpenRemote()
    {
        if ((!live && server.Sharing == null) || connecting) return;
        if (!server.Connected) JoinDialog();
        else if (server.Remote)
            MessageBox.Show(this, server.AccessLabel + "\n" + server.RemoteAddress + "\n" + Ui.T("远程模式使用本机地图数据"),
                Ui.T("远程连接"));
        else if (server.Current == null) Say(Ui.T("请先连接本机运行中的任务"),true);
        else TryUi(ShareDialog);
    }

    void RemoteLabels()
    {
        bool hosting = live && !server.Remote && server.Current != null;
        MenuRemote.Visibility = Vis(live || server.Sharing != null);
        MenuRemote.Content = server.Sharing is { } active ? Ui.F($"共享中 {active.Count}")
            : hosting ? Ui.T("远程共享") : Ui.T("远程连接");
        ServerInfo.Visibility = Vis(live || server.Sharing != null);
        ShareBtn.Visibility = Vis(hosting);
        ShareBtn.Content = server.Sharing is { } room ? Ui.F($"共享中 {room.Count}") : Ui.T("远程共享");
        ShareBtn.Foreground = B(server.Sharing == null ? Blue : Green);
        LibraryTab.IsEnabled = PreviewTab.IsEnabled = DirectorTab.IsEnabled = server.CanControl;
        LibraryTab.Visibility = PreviewTab.Visibility = DirectorTab.Visibility = Vis(server.CanControl);
        ViewerLabel.Visibility = Vis(!server.CanControl);
        ViewerLabel.Text = Ui.T("只读监看");
        Sample.IsEnabled = Dense.IsEnabled = !server.Remote;
        if (live && server.Remote) LiveGroupTitle.Text = server.AccessLabel;
        else LiveGroupTitle.Text = Ui.T("任务编组");
    }

    void RemoteTick()
    {
        if (server.Sharing is { Stopped:true }) server.StopSharing();
        int count = server.Sharing?.Count ?? -1;
        var previous = remoteStatus;
        remoteStatus = (server.Remote, server.CanControl, count);
        if (remoteStatus == previous) return;
        bool changed = previous.Control != remoteStatus.Control || previous.Remote != remoteStatus.Remote;
        RemoteLabels();
        if (previous.Guests >= 0 && count < 0) Say(Ui.T("共享已停止"));
        if (!live) return;
        if (changed)
        {
            RefreshHostButton();
            if (server.Remote && !server.CanControl)
            {
                SetTool("选择");
                Map.Draft.Clear();
                Map.Previews.Clear();
                Map.DraftSelection = selectedDraft = null;
                panel = 2; commandPage = 0;
            }
            if (server.Current != null && server.Current.Session == lastSession) LiveEditor();
            if (server.Remote) Say(server.AccessLabel);
            else if (previous.Remote && server.RemoteError != null) Say(server.RemoteError,true);
        }
        else if (count > 0) Say(Ui.F($"远程在线 {count} 人，点击「远程共享」管理权限"));
    }

    void JoinDialog()
    {
        var body = new StackPanel {Margin=new(18,8,18,16)};
        var sheet = Dialog(Ui.T("远程连接"), new ScrollViewer {Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto}, 540, 442);
        var ip = Input(lastJoin.Host); ip.Name = "RemoteIP";
        var port = Input(lastJoin.Port.ToString()); port.Name = "RemotePort";
        void SplitEndpoint()
        {
            var text=ip.Text.Trim();
            if (text.Count(c=>c==':')==1 && IPEndPoint.TryParse(text,out var endpoint) &&
                text.Count(c=>c=='.')==3 && endpoint.Port>0)
            {
                port.Text=endpoint.Port.ToString();
                ip.Text=endpoint.Address.ToString();
                ip.CaretIndex=ip.Text.Length;
            }
        }
        // Split a pasted endpoint at once. For typed ports, wait for the final digit.
        ip.TextChanged += (_,e)=>{ if (e.Changes.Any(c=>c.AddedLength>1)) SplitEndpoint(); };
        ip.LostKeyboardFocus += (_,_)=>SplitEndpoint();
        var name = Input(lastJoin.Nickname); name.Name = "RemoteName"; name.MaxLength = 32;
        var key = new PasswordBox { Name="Invitation", MaxLength=120, FontSize=15, MinHeight=36,
            VerticalContentAlignment=VerticalAlignment.Center, Padding=new(8,4,8,4), Margin=new(3), BorderBrush=B(Stroke) };
        AutomationProperties.SetName(key,Ui.T("邀请码"));
        var note = Hint(""); note.Foreground=B(Hot);
        body.Children.Add(Tip(Ui.T("在房主 IP 栏粘贴玩家连接地址可自动填写端口。连接后默认只读，房主可授权指挥。")));
        body.Children.Add(Columns((2.3,Caption(Ui.T("房主 IP"),ip)),(1,Caption(Ui.T("端口"),port))));
        body.Children.Add(Caption(Ui.T("显示昵称"),name));
        body.Children.Add(Caption(Ui.T("邀请码"),key));
        body.Children.Add(note);
        using var cancel = new CancellationTokenSource();
        sheet.Closed += (_,_) => cancel.Cancel();
        var join = new Button { Name="JoinRemote", Content=Ui.T("连接远程主机"), MinHeight=42, IsDefault=true };
        join.SetResourceReference(StyleProperty,"Primary");
        join.Click += async (_,_) =>
        {
            if (connecting || server.Connected) return;
            try
            {
                SplitEndpoint();
                if (!IPAddress.TryParse(ip.Text.Trim(),out var address) || address.Equals(IPAddress.Any) ||
                    address.Equals(IPAddress.IPv6Any)) throw new IOException(Ui.T("请输入有效的主机 IP 地址"));
                var nick = name.Text.Trim();
                if (nick.Length is <1 or >32 || nick.Any(char.IsControl)) throw new IOException(Ui.T("请输入 1 至 32 个字符的昵称"));
                lastJoin.Host = address.ToString();
                lastJoin.Nickname = nick;
                lastJoin.Port = ShareAddressForm.PortNumber(port.Text);
                connecting = true;
                hostRevision++; waitingForHost = false;
                join.IsEnabled=false;
                note.Text=Ui.T("正在验证主机…");
                await server.JoinRemote(address,lastJoin.Port,key.Password,nick,cancel.Token);
                key.Clear();
                sheet.Close();
                ClearHostChoice();
                SyncLive(); Tabs(); RemoteTick();
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                if (!cancel.IsCancellationRequested) note.Text=e.Message;
            }
            finally { connecting=false; join.IsEnabled=true; }
        };
        body.Children.Add(join);
        sheet.ShowDialog();
    }

    Action<string> copyShareText=Clipboard.SetText;

    void ShareDialog()
    {
        var sharing = new SharingDialog(server, text => copyShareText(text), Changed);
        sharing.Show(Dialog(Ui.T("远程共享"), sharing.Content, 660, 585), shareAddress, sharePort);

        void Changed(IPEndPoint? local)
        {
            if (local != null)
            {
                shareAddress = local.Address;
                sharePort = local.Port;
            }
            RemoteTick();
        }
    }
}
