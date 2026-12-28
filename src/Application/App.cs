namespace Director;
public partial class App : Application
{
    public static string DisplayName => Ui.T(DirectorInfo.DisplayName);
    public static string DisplayVersion => DirectorInfo.DisplayVersion;
    public static string Assets => DirectorInfo.Assets;
    public static string Local => DirectorInfo.Local;
    static partial void RunLocalCommand(string[] args, ref int? exitCode);
    [STAThread]
    public static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        Directory.CreateDirectory(Local);
        try
        {
            int? exitCode = null;
            RunLocalCommand(args, ref exitCode);
            if (exitCode.HasValue) return exitCode.Value;
            var desktop = new App();
            var command=ReviewCommand.Resolve(args);
            bool verify=command!=null;
            bool preview=verify && args[0]=="--map-preview";
            if(verify && RendererOptions.Initialize(args))desktop.Exit+=(_,_) =>
            {
                var device=GpuTerrain.Status;
                RendererOptions.Report(args,device.Label,device.Id,device.Active);
            };
            if(preview || RendererOptions.Prototype)desktop.ShutdownMode=ShutdownMode.OnExplicitShutdown;
            using var instance = verify ? null : SingleInstance.Enter(args.FirstOrDefault());
            if (!verify && instance == null) return 0;
            SceneSettings.Initialize(verify,args);
            Ui.Initialize(verify,args);
            if(SceneSettings.Current.Gpu) _ = GpuTerrain.Configure(SceneSettings.Current);
            desktop.Exit += (_,_)=>GpuTerrain.Shutdown();
            var window = preview || args.FirstOrDefault() is "--placement-qa" or "--host-discovery-qa" or "--remote-qa"
                ? new Director.Main(new Server(Path.GetFullPath(Path.Combine(args[1],"profiles")),Path.GetFullPath(Path.Combine(args[1],"Saved Games"))))
                : new Director.Main();
            instance?.Listen(window);
            if(verify && (args.Contains("--visible") || args.Contains("--preview-smoke")))window.ShowActivated=false;
            if (verify && !preview)
            {
                window.ShowInTaskbar = false; window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -6000; window.Top = -4000;
            }
            else
            {
                if(preview)window.WindowStartupLocation=WindowStartupLocation.CenterScreen;
                window.Width = Math.Min(window.Width, SystemParameters.WorkArea.Width * .98);
                window.Height = Math.Min(window.Height, SystemParameters.WorkArea.Height * .98);
            }
            // A user may close a visible benchmark before its final step.
            // Keep the dispatcher available for pending D3DImage unlocks.
            bool stopping=false;
            if(RendererOptions.Prototype && !preview)window.Closed+=async (_,_) =>
            {
                if(stopping || desktop.Dispatcher.HasShutdownStarted)return;
                await window.Map.StopPresentationAsync();
                if(!stopping && !desktop.Dispatcher.HasShutdownStarted)desktop.Shutdown(1);
            };
            window.Loaded += async (_, _) =>
            {
                try
                {
                    if (command == null || command.StartWorkspace)
                    {
                        if (!verify) window.ConfirmDcsFolder();
                        await window.Start(verify ? null : args.FirstOrDefault());
                        instance?.Ready();
                    }
                    if (command != null)
                    {
                        try { await command.Run(window); }
                        finally
                        {
                            if(RendererOptions.Prototype)await window.Map.StopPresentationAsync();
                        }
                        stopping=true;
                        desktop.Shutdown(0);
                    }
                }
                catch (Exception ex)
                {
                    File.WriteAllText(Path.Combine(Local, "error.txt"), ex.ToString());
                    if (!verify) MessageBox.Show(ex.Message, DisplayName);
                    stopping=true;
                    desktop.Shutdown(1);
                }
            };
            return desktop.Run(window);
        }
        catch (Exception e) { File.WriteAllText(Path.Combine(Local, "error.txt"), e.ToString()); return 1; }
    }
}
