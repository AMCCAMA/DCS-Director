using Microsoft.Win32;
using static Director.Ink;
using static Director.WorkspaceWidgets;

namespace Director;

public partial class Main
{
    // Run before loading even a project passed on the command line. Discovery
    // suggests an install, but only the user's confirmation saves a preference.
    internal void ConfirmDcsFolder()
    {
        var saved = Gazetteer.Custom;
        if (DcsInstallations.Valid(saved) && DcsInstallations.Theatres(saved).Length > 0) return;
        DcsFolderDialog(Gazetteer.Roots().ToArray(), saved.Length != 0, Gazetteer.Configure).ShowDialog();
    }

    internal Window DcsFolderDialog(string[] candidates, bool moved, Action<string> save)
    {
        var content = new StackPanel { Margin = new(20, 8, 20, 14) };
        var dialog = Dialog(Ui.T("选择 DCS 安装目录"), new ScrollViewer
        {
            Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        }, 640, 394);
        content.Children.Add(Tip(Ui.T("建筑、道路和水系从本机 DCS 战区读取，远程连接也需要这些文件。请选择包含 Mods\\terrains 的游戏或专服安装目录。")));
        content.Children.Add(Heading(moved ? Ui.T("原安装目录已失效，请重新选择") : Ui.T("DCS 游戏根目录")));
        var path = new ComboBox { Name = "DcsInstallations", MinHeight = 38 };
        foreach (var root in candidates) path.Items.Add(root);
        var detail = Hint("");
        detail.MinHeight = 45;
        var confirm = new Button { Content = Ui.T("确认并继续"), Name = "ConfirmFolder", IsDefault = true, MinHeight = 39 };
        confirm.SetResourceReference(StyleProperty, "Primary");
        confirm.Click += (_, _) => Confirm();
        var later = Link(Ui.T("稍后设置"), dialog.Close);
        later.Name = "DeferFolder";
        var browse = IconBtn(Ui.T("选择文件夹"), "\uE8B7", Browse);
        content.Children.Add(Beside(path, browse));
        content.Children.Add(detail);
        content.Children.Add(Hint(Ui.T("以后可从「设置 → 目录与主机插件」更改。")));
        content.Children.Add(Rule(6));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        actions.Children.Add(later);
        actions.Children.Add(confirm);
        content.Children.Add(actions);
        path.SelectionChanged += (_, _) => Describe();
        if (path.Items.Count > 0) path.SelectedIndex = 0;
        else Describe();
        return dialog;

        void Describe()
        {
            var root = path.SelectedItem as string;
            path.ToolTip = root;
            var maps = root == null ? [] : DcsInstallations.Theatres(root);
            confirm.IsEnabled = maps.Length > 0;
            detail.Foreground = B(confirm.IsEnabled ? Green : Hot);
            detail.Text = root == null ? Ui.T("未自动找到 DCS。请选择安装目录，不要选择 Saved Games。")
                : maps.Length == 0 ? Ui.T("没有找到战区文件，请检查安装目录和已安装的战区。")
                : Ui.F($"已找到 {maps.Length} 个战区 · {string.Join(", ", maps)}");
        }
        void Browse()
        {
            var picker = new OpenFolderDialog { Title = dialog.Title, InitialDirectory = path.SelectedItem as string ?? "" };
            if (picker.ShowDialog(dialog) != true) return;
            var folder = picker.FolderName;
            if (!DcsInstallations.Valid(folder))
            {
                path.SelectedIndex = -1;
                detail.Foreground = B(Hot);
                detail.Text = Ui.T("请选择含 Mods\\terrains 的 DCS 安装根目录");
                return;
            }
            if (!path.Items.Contains(folder)) path.Items.Add(folder);
            if (Equals(path.SelectedItem, folder)) Describe();
            else path.SelectedItem = folder;
        }
        void Confirm()
        {
            if (path.SelectedItem is not string folder) return;
            Describe();
            if (!confirm.IsEnabled) return;
            try
            {
                save(folder);
                dialog.DialogResult = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                detail.Foreground = B(Hot);
                detail.Text = e.Message;
            }
        }
    }
}
