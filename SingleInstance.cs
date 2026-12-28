using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows.Interop;

namespace Director;

internal sealed class SingleInstance : IDisposable
{
    // Also checked by the installer. Local\ scopes ownership to this Windows session.
    const string MutexName = @"Local\Polaris.DCSDirector.Singleton.v1";
    static readonly string PipeName = $"Polaris.DCSDirector.v1.{Process.GetCurrentProcess().SessionId}.{WindowsIdentity.GetCurrent().User}";
    const int MaxBytes = 65534;
    readonly Mutex gate;
    readonly CancellationTokenSource lifetime = new();
    readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    Task pending;
    int queued;

    SingleInstance(Mutex mutex)
    {
        gate = mutex;
        pending = ready.Task;

    }

    [DllImport("kernel32.dll")]
    static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(uint pid);

    static bool TryOwn(Mutex mutex)
    {
        try { return mutex.WaitOne(0); }
        catch (AbandonedMutexException) { return true; }
    }

    public static SingleInstance? Enter(string? argument)
    {
        var mutex = new Mutex(false, MutexName);
        if (TryOwn(mutex)) return new SingleInstance(mutex);
        try
        {
            // Wait for a racing first launch to bind its pipe, but never block indefinitely.
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut,
                PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            client.Connect(4000);
            if (GetNamedPipeServerProcessId(client.SafePipeHandle, out uint pid)) AllowSetForegroundWindow(pid);
            var path = IsProject(argument) ? Path.GetFullPath(argument!) : "";
            byte[] payload = Encoding.Unicode.GetBytes(path);
            if (payload.Length is 0 or > MaxBytes) payload = [0, 0];
            using var timeout = new CancellationTokenSource(2000);
            client.WriteAsync(payload.AsMemory(), timeout.Token).AsTask().GetAwaiter().GetResult();
            client.ReadAsync(payload.AsMemory(0, 1), timeout.Token).AsTask().GetAwaiter().GetResult();
        }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException)
        {
            if (TryOwn(mutex)) return new SingleInstance(mutex);
        }
        mutex.Dispose();
        return null;
    }

    static bool IsProject(string? path) => !string.IsNullOrWhiteSpace(path) && !path.Contains('\0') &&
        (path.EndsWith(".miz", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".knee.json", StringComparison.OrdinalIgnoreCase));

    public void Listen(Main window)
    {
        var stop = lifetime.Token;
        _ = Task.Run(() => Receive(window, stop), stop);
    }
    public void Ready() => ready.TrySetResult();

    async Task Receive(Main window, CancellationToken stop)
    {
        byte[] buffer = new byte[MaxBytes];
        while (!stop.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Message,
                    PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous, MaxBytes, 1);
                await pipe.WaitForConnectionAsync(stop);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(2000);
                int count = await pipe.ReadAsync(buffer.AsMemory(), timeout.Token);
                if (count < 2 || count % 2 != 0 || !pipe.IsMessageComplete) continue;
                var path = Encoding.Unicode.GetString(buffer, 0, count);
                // Accept only local drive paths. Never execute commands, resolve device names,
                // follow UNC links or interpret optional arguments sent by another process.
                bool import = IsProject(path) && path.Length > 3 && char.IsAsciiLetter(path[0])
                    && path[1] == ':' && path[2] == '\\' && path.IndexOf(':', 2) < 0 && File.Exists(path);
                _ = window.Dispatcher.BeginInvoke(new Action(() =>
                {
                    window.ActivateExisting();
                    if (import && queued < 8) pending = OpenAfter(pending, window, path, stop);
                }));

                await pipe.WriteAsync(buffer.AsMemory(0, 1), timeout.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { await Task.Delay(75); }
        }
    }

    async Task OpenAfter(Task previous, Main window, string path, CancellationToken stop)
    {
        queued++;
        try
        {
            await previous.WaitAsync(stop);
            await window.ImportWhenAvailable(path, stop);
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception ex) { window.Say(Ui.T("导入失败 · ") + ex.Message, true); }
        finally { queued--; }
    }

    public void Dispose()
    {
        lifetime.Cancel();

        gate.ReleaseMutex();
        gate.Dispose();
        lifetime.Dispose();
    }
}

public partial class Main
{
    [DllImport("user32.dll")] static extern nint GetLastActivePopup(nint window);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(nint window);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);

    internal void ActivateExisting()
    {
        var main = new WindowInteropHelper(this).Handle;
        if (main == 0) return;
        if (IsIconic(main)) ShowWindow(main, 9); // SW_RESTORE preserves a maximized window
        var popup = GetLastActivePopup(main);
        var target = IsWindowVisible(popup) && IsWindowEnabled(popup) ? popup : main;
        if (IsIconic(target)) ShowWindow(target, 9);
        SetForegroundWindow(target);
    }

    internal async Task ImportWhenAvailable(string path, CancellationToken stop)
    {
        var handle = new WindowInteropHelper(this).Handle;
        while (busy || !IsWindowEnabled(handle)) await Task.Delay(150, stop);
        stop.ThrowIfCancellationRequested();
        await Import(path); // Reuse the normal unsaved-project confirmation and error handling.
    }
}
