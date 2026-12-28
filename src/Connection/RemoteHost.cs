using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;

namespace Director;

internal sealed class RemoteGuest(int id, string name, TcpClient socket)
{
    internal int Id => id;
    internal string Name => name;
    internal string Address { get; } = socket.Client.RemoteEndPoint!.ToString()!;
    int generation;
    internal int Grant => Volatile.Read(ref generation);
    internal bool Controller => (Grant & 1) == 1;
    // The owner changes grants on the UI thread. Re-granting never makes an
    // earlier queued request valid again.
    internal void SetControl(bool enabled)
    {
        if (enabled != Controller) Interlocked.Increment(ref generation);
    }
    internal void Close() { SetControl(false); socket.Dispose(); }
}

internal sealed class RemoteHost : IDisposable
{
    internal const int Capacity = 12;
    readonly TcpListener listener;
    internal RemoteInvitations Invites { get; }
    readonly object historyGate=new();
    readonly Queue<(DateTime When,string Address,string State)> history=new();
    int attempts;

    void Record(string address,string status)
    {
        lock(historyGate)
        {
            if(history.Count==3) history.Dequeue();
            history.Enqueue((DateTime.Now,address,status));
        }
    }

    internal string Activity
    {
        get
        {
            lock(historyGate)
            {
                if(history.Count==0) return Ui.T("尚未收到 TCP 连接。若玩家超时，请核对转发目标、端口和防火墙。");
                return Ui.T("收到 TCP 连接")+"  "+attempts+"\n"+string.Join("\n",history.Reverse().Select(x=>
                    $"{x.When:HH:mm:ss}   {x.Address}   ·   {Ui.T(x.State)}"));
            }
        }
    }
    readonly CancellationTokenSource stop = new();
    readonly SemaphoreSlim slots = new(Capacity);
    readonly ConcurrentDictionary<int,RemoteGuest> guests = new();
    readonly Func<RemoteGuest,RemotePacket,Task<string>> dispatch;
    int serial, disposed;
    internal string Session { get; }
    internal IPEndPoint LocalEndpoint { get; }
    internal IPEndPoint PlayerEndpoint { get; }
    internal int Port => LocalEndpoint.Port;
    internal RemoteGuest[] Guests => guests.Values.OrderBy(x=>x.Id).ToArray();
    internal int Count => guests.Count;
    internal bool Stopped => stop.IsCancellationRequested;
    internal bool Contains(RemoteGuest guest) => !stop.IsCancellationRequested &&
        guests.TryGetValue(guest.Id,out var active) && active == guest;
    internal void Remove(RemoteGuest guest)
    {
        if (guests.TryRemove(guest.Id,out var removed)) removed.Close();
    }

    // No per-client queue of stale frames. Compress each update once on a
    // network worker, regardless of the number of connected viewers.
    static Lazy<byte[]> Frame(string kind, string data) => new(() => RemoteProtocol.Encode(new(kind,data)));
    volatile Lazy<byte[]> state;
    volatile Lazy<byte[]>? weapons;
    internal void Publish(string raw) => state = Frame("state",raw);
    internal void Weapons(string raw) => weapons = Frame("weapons",raw);

    internal RemoteHost(IPAddress bind, int port, string session, string initial, string root, string profile,
        Func<RemoteGuest,RemotePacket,Task<string>> dispatch, IPEndPoint? playerEndpoint = null)
    {
        Session = session;
        this.dispatch = dispatch;
        state = Frame("state",initial);
        listener = new TcpListener(bind,port) { ExclusiveAddressUse = true };
        Invites=new(root,profile);
        // Only the local endpoint is bound. The advertised address can be on a gateway.
        try
        {
            listener.Start(Capacity);
            LocalEndpoint=(IPEndPoint)listener.LocalEndpoint;
            PlayerEndpoint=playerEndpoint ?? LocalEndpoint;
        }
        catch { Invites.Dispose(); listener.Stop(); throw; }
        _ = Task.Run(Accept);
    }

    async Task Accept()
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var socket = await listener.AcceptTcpClientAsync(stop.Token);
                var address=(socket.Client.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? "?";
                Interlocked.Increment(ref attempts);
                if (!slots.Wait(0)) { Record(address,"连接名额已满"); socket.Dispose(); continue; }
                Record(address,"已到达主机，正在验证 TLS");
                _ = Serve(socket,address);
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or OperationCanceledException)
        {
            if (!stop.IsCancellationRequested) Dispose();
        }
    }

    async Task Serve(TcpClient socket,string address)
    {
        using var life = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        using var registration = life.Token.Register(socket.Dispose);
        RemoteGuest? guest = null;
        bool tlsReady=false;
        try
        {
            socket.NoDelay = true;
            using var tls = new SslStream(socket.GetStream());
            using var login = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
            login.CancelAfter(TimeSpan.FromSeconds(8));
            await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = Invites.Certificate, AllowTlsResume = false, AllowRenegotiation = false
            },login.Token);
            tlsReady=true;
            var hello = await RemoteProtocol.Read(tls, 1024,login.Token);
            var name = hello.Text.Trim();
            if (hello.Kind != RemoteProtocol.Version || name.Length is <1 or >32 || name.Any(char.IsControl))
            {
                Record(address,"协议版本或昵称无效");
                await tls.WriteAsync(RemoteProtocol.Encode(new("invalid")),login.Token);
                return;
            }
            if(!Invites.Admit(hello.Session))
            {
                Record(address,"邀请码无效或已使用");
                await tls.WriteAsync(RemoteProtocol.Encode(new("rejected")),login.Token);
                return;
            }
            guest = new RemoteGuest(Interlocked.Increment(ref serial),name,socket);
            if (!guests.TryAdd(guest.Id, guest)) return;
            await tls.WriteAsync(RemoteProtocol.Encode(new("ready",Session:Session)),login.Token);
            Record(address,"已通过验证，默认只读");
            using var sendLock = new SemaphoreSlim(1);
            async Task Send(byte[] bytes)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                await sendLock.WaitAsync(timeout.Token);
                try { await tls.WriteAsync(bytes, timeout.Token); }
                finally { sendLock.Release(); }
            }
            async Task StreamFrames()
            {
                Lazy<byte[]>? previous = null, ammo = null;
                int permission = 0;
                long keepalive=Environment.TickCount64+4000;
                while (!life.IsCancellationRequested)
                {
                    int grant = guest.Grant;
                    // Existing clients understand role frames. Keep idle or paused
                    // missions connected without resending an entire snapshot.
                    if (grant != permission || Environment.TickCount64>=keepalive)
                    {
                        keepalive=Environment.TickCount64+4000;
                        permission = grant;
                        await Send(RemoteProtocol.Encode(new("role",Grant:grant)));
                    }
                    var current = state;
                    if (previous != current) { previous = current; await Send(current.Value); }
                    var next = weapons;
                    if (next != null && ammo != next) { ammo = next; await Send(next.Value); }
                    await Task.Delay(45,life.Token);
                }
            }
            async Task Requests()
            {
                int last = 0;
                long catalogAt = long.MinValue;
                while (!life.IsCancellationRequested)
                {
                    var call = await RemoteProtocol.Read(tls,RemoteProtocol.MaxRequest,life.Token);
                    if (call.Id <= last || call.Session != Session || call.Kind is not ("command" or "catalog")) return;
                    last = call.Id;
                    if (call.Kind == "catalog")
                    {
                        if (Environment.TickCount64 < catalogAt)
                        {
                            await Send(RemoteProtocol.Encode(new("error",Id:call.Id)));
                            await Task.Delay(200,life.Token);
                            continue;
                        }
                        catalogAt = Environment.TickCount64 + 2000;
                    }
                    RemotePacket result;
                    try
                    {
                        if (!Contains(guest) || (call.Kind=="command" && (!guest.Controller || call.Grant != guest.Grant)))
                            throw new UnauthorizedAccessException();
                        result = new("ok", await dispatch(guest,call), Id:call.Id);
                    }
                    catch (UnauthorizedAccessException) { result = new("denied",Id:call.Id); }
                    catch (Exception e) when (e is IOException or InvalidOperationException or TimeoutException)
                    {
                        // Do not send local filesystem paths or stack traces.
                        result = new("error", e is InvalidOperationException ? e.Message : "", Id:call.Id);
                    }
                    await Send(RemoteProtocol.Encode(result));
                    await Task.Delay(75,life.Token);
                }
            }
            var stream = StreamFrames();
            var requests = Requests();
            await Task.WhenAny(stream,requests);
            life.Cancel();
            await Task.WhenAll(stream,requests);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            if(guest==null && !stop.IsCancellationRequested)
                Record(address,tlsReady ? "登录中断或超时" : "TLS 未完成，请检查邀请码和转发服务");
            System.Diagnostics.Trace.WriteLine($"Director link closed ({e.GetType().Name})");
        }
        finally
        {
            if (guest != null) Remove(guest);
            socket.Dispose();
            slots.Release();
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed,1) != 0) return;
        stop.Cancel();
        listener.Stop();
        foreach (var guest in Guests) Remove(guest);
        Invites.Dispose();
    }
}
