using System.Net;
using System.Net.Security;
using System.Net.Sockets;

namespace Director;

internal sealed class RemoteLink : IDisposable
{
    readonly TcpClient socket;
    readonly SslStream stream;
    readonly CancellationTokenSource stop = new();
    readonly SemaphoreSlim requestGate = new(1);
    volatile TaskCompletionSource<RemotePacket>? pending;
    volatile Snapshot? latest;
    volatile WeaponFrame? weapons;
    volatile int grant, sequence;
    long weaponAt;
    int disposed;
    internal string Session { get; }
    internal string Address { get; }
    internal bool Closed => stop.IsCancellationRequested;
    internal bool Controller => !Closed && (grant & 1) == 1;
    internal Snapshot? Latest => latest;
    internal WeaponFrame? Weapons => latest?.Paused == true || Environment.TickCount64 - Interlocked.Read(ref weaponAt) < 2000
        ? weapons : null;

    RemoteLink(TcpClient tcp, SslStream tls, string session)
    {
        socket = tcp;
        stream = tls;
        Session = session;
        Address = tcp.Client.RemoteEndPoint!.ToString()!;
        _ = Task.Run(Receive);
    }

    internal static async Task<RemoteLink> Join(IPAddress ip, int port, string code, string name, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        var tcp = new TcpClient(ip.AddressFamily);
        bool reached=false, sent=false;
        try
        {
            var tls = await RemoteProtocol.Authenticate(tcp,ip,port,code,name,timeout.Token,()=>reached=true).ConfigureAwait(false);
            sent=true;
            var hello = await RemoteProtocol.Read(tls,1024,timeout.Token).ConfigureAwait(false);
            if (hello.Kind=="rejected") throw new IOException(Ui.T("邀请码无效或已使用"));
            if (hello.Kind=="invalid") throw new IOException(Ui.T("协议版本或昵称无效"));
            if (hello.Kind!="ready" || hello.Session.Length is <1 or >128) throw new InvalidDataException();
            return new(tcp,tls,hello.Session);
        }
        catch (Exception e)
        {
            tcp.Dispose();
            ct.ThrowIfCancellationRequested();
            if(!reached)
            {
                if(e is OperationCanceledException or SocketException {SocketErrorCode:SocketError.TimedOut})
                    throw new IOException(Ui.T("TCP 连接超时，请房主查看连接记录并核对 TCP 转发。"),e);
                if(e is SocketException {SocketErrorCode:SocketError.ConnectionRefused})
                    throw new IOException(Ui.T("TCP 连接被拒绝，请确认已开启共享并检查监听地址和端口。"),e);
                if(e is SocketException socket)
                    throw new IOException(Ui.T("无法建立 TCP 连接")+" · "+socket.SocketErrorCode,e);
            }
            else if(!sent)
                throw new IOException(Ui.T("TCP 已接通，TLS 验证失败。请核对邀请码、共享名额和转发目标。"),e);
            else if(e is OperationCanceledException or EndOfStreamException or InvalidDataException or SocketException)
                throw new IOException(Ui.T("已连接主机，登录未完成。请核对邀请码和程序版本。"),e);
            throw;
        }
    }

    async Task Receive()
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            while (!Closed)
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(12));
                var packet = await RemoteProtocol.Read(stream,RemoteProtocol.MaxFrame,timeout.Token);
                switch (packet.Kind)
                {
                    case "state":
                        var snap = Snapshot.Read(packet.Text);
                        if (snap.Session != Session || snap.Theatre.Length > 64 || !snap.Theatre.All(c=> char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                            throw new InvalidDataException();
                        if (latest == null || snap.Frame >= latest.Frame) latest = snap;
                        break;
                    case "weapons":
                        var frame = WeaponFrame.Parse(packet.Text,Session);
                        if (frame != null) { weapons=frame; Interlocked.Exchange(ref weaponAt,Environment.TickCount64); }
                        break;
                    case "role": grant = packet.Grant; break;
                    case "ok" or "denied" or "error":
                        if (packet.Id==sequence) pending?.TrySetResult(packet);
                        break;
                    default: throw new InvalidDataException();
                }
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.WriteLine($"Director client stopped ({e.GetType().Name})");
        }
        finally { Dispose(); }
    }

    internal async Task<string> Request(string kind, string text)
    {
        int permission = grant;
        if (kind=="command" && (permission & 1)==0) throw new IOException(Ui.T("当前为只读，需房主授权指挥"));
        if (!await requestGate.WaitAsync(0)) throw new IOException(Ui.T("请等待上一个操作完成"));
        try
        {
            if (Closed) throw new IOException(Ui.T("远程连接已断开"));
            int id = ++sequence;
            var reply = new TaskCompletionSource<RemotePacket>(TaskCreationOptions.RunContinuationsAsynchronously);
            pending = reply;
            var bytes = RemoteProtocol.Encode(new(kind,text,Session,id,permission),false);
            if (bytes.Length-8 > RemoteProtocol.MaxRequest) throw new IOException(Ui.T("远程数据超出大小限制"));
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await stream.WriteAsync(bytes,timeout.Token).ConfigureAwait(false);
            var result = await reply.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            return result.Kind switch
            {
                "ok" => result.Text,
                "denied" => throw new IOException(Ui.T("当前为只读，需房主授权指挥")),
                _ => throw new IOException(result.Text.Length == 0 ? Ui.T("主机未确认，请核对实际状态后再操作") : Ui.HostText(result.Text))
            };
        }
        catch (OperationCanceledException)
        {
            Dispose();
            throw new TimeoutException(Ui.T("主机未确认，请核对实际状态后再操作"));
        }
        finally { pending = null; requestGate.Release(); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed,1) != 0) return;
        stop.Cancel();
        socket.Dispose();
        stream.Dispose();
    }
}
