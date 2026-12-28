using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

internal sealed class ShareAddressForm
{
    internal static int PortNumber(string input) => int.TryParse(input, out int p) && p is >= 1 and <= 65535
        ? p : throw new IOException(Ui.T("端口须为 1 至 65535"));

    sealed record Adapter(IPAddress Address,string Name)
    {
        public override string ToString() => Address.Equals(IPAddress.Any) ? Name : $"{Address}   ·   {Name}";
    }

    readonly ComboBox bind=new() { Name="ShareIP" };
    readonly TextBox port, playerIp=Input(""), playerPort=Input("");
    readonly TextBlock status=Hint("");
    readonly Button useDcs;
    internal Button Refresh { get; }
    readonly string profile;
    IPAddress? registered;
    bool editing,customIp,customPort,localOnly;
    IPAddress Local => ((Adapter)bind.SelectedItem).Address;

    readonly Adapter[] adapters;
    IPAddress DirectAddress => Local.Equals(IPAddress.Any) ? adapters[1].Address : Local;
    internal static string LocalList()
    {
        try
        {
            var ips=Adapters().Where(x=>!IPAddress.IsLoopback(x.Address)).Select(x=>x.Address.ToString());
            var list=string.Join("   /   ",ips);
            return list.Length==0 ? Ui.T("无可用网卡") : list;
        }
        catch(NetworkInformationException) { return Ui.T("无法读取网卡"); }
    }

    static Adapter[] Adapters() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(x=>x.OperationalStatus==OperationalStatus.Up && x.NetworkInterfaceType!=NetworkInterfaceType.Loopback)
        .SelectMany(x=>x.GetIPProperties().UnicastAddresses.Select(a=>new Adapter(a.Address,x.Name)))
        .Where(a=>a.Address.AddressFamily==AddressFamily.InterNetwork)
        .DistinctBy(a=>a.Address)
        .OrderByDescending(a=>a.Address.GetAddressBytes() is
            [10,_,_,_] or [172,>=16 and <=31,_,_] or [192,168,_,_])
        .Append(new(IPAddress.Loopback,Ui.T("仅本机测试"))).ToArray();

    internal ShareAddressForm(StackPanel root,string profile,IPAddress? previous,int lastPort)
    {
        this.profile=profile;
        var active=Adapters();
        adapters=active.Length==1 ? active : [new(IPAddress.Any,Ui.T("自动 · 所有本机 IPv4 网卡")),..active];
        bind.ItemsSource=adapters;
        // Multi-homed hosts may receive a forwarded TCP connection on a VPN
        // while the route used by DCS goes through a different adapter.
        bind.SelectedItem=adapters.FirstOrDefault(a=>a.Address.Equals(previous)) ?? adapters[0];
        port=Input(lastPort.ToString()); port.Name="SharePort";
        playerIp.Name="PlayerIP"; playerPort.Name="PlayerPort";
        root.Children.Add(Columns((2.3,Caption(Ui.T("本机监听 IP"),bind)),(1,Caption(Ui.T("监听端口 TCP"),port))));
        root.Children.Add(Columns((2.3,Caption(Ui.T("玩家连接 IP"),playerIp)),(1,Caption(Ui.T("对外端口 TCP"),playerPort))));
        useDcs=Link(Ui.T("使用 DCS 地址"),()=>{ localOnly=false; ResetPlayer(); });
        useDcs.Name="UseDcsAddress";
        var useLocal=Link(Ui.T("使用本机地址"),()=>{ localOnly=true; ResetPlayer(); });
        useLocal.Name="UseLocalAddress";
        Refresh=Link(Ui.T("重新识别"),()=>_ = Detect());
        Refresh.Name="DetectAddress";
        root.Children.Add(Equal(useDcs,useLocal,Refresh));
        status.Name="DcsAddressStatus";
        status.Foreground=B(Blue);
        root.Children.Add(status);
        root.Children.Add(Tip(Ui.T("如使用网关转发，请将对外 TCP 端口映射到本机监听地址。控制台与 DCS 游戏使用不同端口。")));
        bind.SelectionChanged+=(_,_)=>Update();
        port.TextChanged+=(_,_)=>Update();
        playerIp.TextChanged+=(_,_)=>{ if(!editing) customIp=true; };
        playerPort.TextChanged+=(_,_)=>{ if(!editing) customPort=true; };
        _=Detect();
    }

    async Task Detect()
    {
        Refresh.IsEnabled=false;
        Update();
        registered=await Task.Run(()=>HostDiscovery.RegisteredAddress(profile));
        Refresh.IsEnabled=true;
        Update();
    }

    void ResetPlayer()
    {
        customIp=customPort=false;
        Update();
    }

    void Update()
    {
        bool loopback=IPAddress.IsLoopback(Local);
        useDcs.IsEnabled=!loopback && registered!=null;
        playerIp.IsEnabled=playerPort.IsEnabled=!loopback;
        if(loopback) customIp=customPort=false;
        editing=true;
        if(!customIp) playerIp.Text=(!localOnly && !loopback ? registered ?? DirectAddress : DirectAddress).ToString();
        if(!customPort) playerPort.Text=port.Text;
        editing=false;
        status.Text=loopback ? Ui.T("127.0.0.1 仅供本机测试，其他电脑无法连接。")
            : !Refresh.IsEnabled ? Ui.T("正在读取 DCS 登记地址…")
            : registered!=null ? Ui.T("DCS 登记 IP")+"   "+registered+"   ·   "+Ui.T("未验证外网连通性")
            : Ui.T("未找到 DCS 登记地址。可手填玩家连接 IP，或使用双方可达的局域网、VPN 地址。");
        if(Local.Equals(IPAddress.Any))
            status.Text+="\n"+Ui.T("同时监听所有 IPv4 网卡，含 VPN。当前地址")+"  "+
                string.Join("  /  ",adapters.Skip(1).SkipLast(1).Select(a=>a.Address));
    }

    internal (IPEndPoint local,IPEndPoint player) Endpoints()
    {
        var local=new IPEndPoint(Local,PortNumber(port.Text));
        if (IPAddress.IsLoopback(Local)) return (local,local);
        var text=playerIp.Text.Trim();
        if(!IPAddress.TryParse(text,out var ip) || ip.AddressFamily!=AddressFamily.InterNetwork ||
            ip.ToString()!=text || IPAddress.IsLoopback(ip) || ip.GetAddressBytes()[0] is 0 or >=224)
            throw new IOException(Ui.T("请输入有效的玩家连接 IPv4 地址"));
        return (local,new IPEndPoint(ip,PortNumber(playerPort.Text)));
    }
}
