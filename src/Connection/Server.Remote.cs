using System.Net;
using System.Windows.Threading;

namespace Director;

public sealed partial class Server
{
    RemoteLink? link;
    internal RemoteHost? Sharing { get; private set; }
    internal bool Remote => link != null;
    internal bool CanControl => link == null || link.Controller;
    internal string? RemoteAddress => link?.Address;
    internal string AccessLabel => CanControl ? Ui.T("协同指挥") : Ui.T("远程只读");
    string? localState, localWeapons;
    internal string? RemoteError { get; private set; }

    internal void StartSharing(IPAddress address, int port, IPEndPoint? playerEndpoint = null)
    {
        if (owner == null || Current == null || localState == null || Sharing != null)
            throw new IOException(Ui.T("请先连接本机运行中的任务"));
        var dispatcher = Dispatcher.CurrentDispatcher;
        // The local console owns the only DCS file lock. Marshal remote commands
        // onto its dispatcher and use the same command gate as local actions.
        Sharing = new RemoteHost(address,port,Current.Session,localState,settingsRoot,Profile,
            (guest,request) => dispatcher.InvokeAsync(() => ServeRemote(guest,request)).Task.Unwrap(), playerEndpoint);
        if (localWeapons != null) Sharing.Weapons(localWeapons);
    }

    internal void StopSharing()
    {
        Sharing?.Dispose();
        Sharing = null;
    }

    async Task<string> ServeRemote(RemoteGuest guest, RemotePacket call)
    {
        if (Sharing?.Contains(guest) != true || owner == null || call.Session != Current?.Session)
            throw new UnauthorizedAccessException();
        if (call.Kind == "catalog")
        {
            var path = FileAt("catalog");
            var raw = await Task.Run(() => ReadShared(path));
            if (!raw.StartsWith("CAT2\t"+call.Session+"\n",StringComparison.Ordinal) &&
                !raw.StartsWith("CAT2\t"+call.Session+"\r\n",StringComparison.Ordinal))
                throw new IOException();
            return raw;
        }
        if (call.Kind != "command" || !guest.Controller || guest.Grant != call.Grant || !ValidRemoteOrder(call.Text))
            throw new UnauthorizedAccessException();
        return await Send(call.Text);
    }

    internal static bool ValidRemoteOrder(string body)
    {
        // Only mission operations already supported by the Director hook.
        // No filenames, shell commands, raw Lua or arbitrary request channels.
        if (body.Length is < 3 or > 32000 ||
            body.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not (' ' or '.' or '-'))) return false;
        var args = body.Split(' ');
        if (args.Any(a => a.Length==0)) return false;
        return args[0] switch
        {
            "message" => args.Length == 5,
            "order" => args.Length is 6 or 7,
            "roe" or "delete" => args.Length == 5,
            "route" => args.Length is >= 7 and <= 53 && args.Length % 2 == 1,
            "place" => args.Length >= 15,
            "blast" => args.Length == 3,
            "autolase" => args.Length is 3 or 5,
            "unlase" => args.Length == 4,
            "plume" or "smoke" or "flare" => args.Length == 7,
            _ => false
        };
    }

    internal async Task JoinRemote(IPAddress address, int port, string invite, string nickname, CancellationToken ct)
    {
        if (Connected) throw new IOException(Ui.T("请先断开当前主机再切换实例"));
        var client = await RemoteLink.Join(address,port,invite,nickname,ct);
        if (ct.IsCancellationRequested || Connected)
        {
            client.Dispose();
            throw new OperationCanceledException();
        }
        link = client;
        RemoteError = null;
        Status = Ui.T("等待任务快照");
    }

    bool PollRemote(RemoteLink client)
    {
        if (client.Closed)
        {
            Disconnect();
            Status = RemoteError = Ui.T("远程连接已断开");
            return true;
        }
        var snap = client.Latest;
        if (snap == null || ReferenceEquals(snap,Current)) return false;
        Current = snap;
        Status = $"{client.Address}  {snap.Theatre}  {Nav.Time(snap.Seconds)}  #{snap.Frame}";
        return true;
    }
}
