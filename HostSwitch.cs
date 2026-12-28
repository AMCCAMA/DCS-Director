using Microsoft.Win32;
using System.Windows.Automation;
namespace Director;

public partial class Main
{
    void RefreshHostButton()
    {
        if (server.Remote)
        {
            ConnectBtn.Content = Ui.T("断开远程");
            ConnectBtn.ToolTip = server.AccessLabel+"\n"+server.RemoteAddress;
            return;
        }
        var type=server.Dedicated?Ui.T("专服"):Ui.T("客户端");
        ConnectBtn.Content=(server.Connected ? Ui.T("断开") : Ui.T("连接")) + (Ui.English ? " · " : "") + type;
        ConnectBtn.ToolTip=server.HostLabel+"\n"+server.Profile;
    }

    void SelectHost(bool dedicated, Window owner, bool browse = false, string? path = null)
    {
        if (sending) throw new IOException(Ui.T("请等待当前指令完成"));
        if (server.Connected) throw new IOException(Ui.T("请先断开当前主机再切换实例"));
        if (!browse && path==null) path=server.ProfileFor(dedicated);
        if (path == null)
        {
            var dialog = new OpenFolderDialog
            {
                Title = Ui.F($"选择 DCS {(dedicated ? Ui.T("专服") : Ui.T("客户端"))} 配置目录（含 Config）"),
                InitialDirectory = browse ? server.Profile : Path.GetDirectoryName(server.Profile)
            };
            if (dialog.ShowDialog(owner) != true) return;
            path = dialog.FolderName;
        }
        server.SwitchHost(dedicated,path);
        if (runningHosts.Length > 0) automaticHost = false;
        ClearHostChoice();
        RefreshHostButton();
        if (live) LiveEditor();
        Say(Ui.F($"已切换至 {server.HostLabel} · {Path.GetFileName(server.Profile)}"));
    }

    Slider HostSwitch(Window? owner = null, Action? changed = null)
    {
        var slider = new Slider
        {
            Name="HostMode", Minimum=0, Maximum=1, TickFrequency=1, SmallChange=1, LargeChange=1,
            IsSnapToTickEnabled=true, IsMoveToPointEnabled=true, Value=server.Dedicated ? 0 : 1,
            Margin=new(3,3,3,3), IsEnabled=!server.Connected && !sending
        };
        slider.SetResourceReference(StyleProperty,"HostSelector");
        AutomationProperties.SetName(slider,Ui.T("选择主机类型"));
        AutomationProperties.SetItemStatus(slider,server.HostLabel);
        slider.ValueChanged += (_,_) =>
        {
            if ((slider.Value==0)==server.Dedicated) return;
            try { SelectHost(slider.Value==0,owner ?? this); }
            catch(Exception ex)
            {
                if (owner == null) Say(ex.Message,true);
                else MessageBox.Show(owner,ex.Message);
            }
            slider.Value=server.Dedicated ? 0 : 1;
            AutomationProperties.SetItemStatus(slider,server.HostLabel);
            changed?.Invoke();
        };
        return slider;
    }
}
