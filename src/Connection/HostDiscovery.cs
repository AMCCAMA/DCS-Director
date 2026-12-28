using System.Net;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Buffers;
using Microsoft.Win32.SafeHandles;

namespace Director;

internal sealed record RunningHost(string Profile, bool Dedicated, int ProcessId)
{
    internal string Label => (Dedicated ? Ui.T("DCS 专服") : Ui.T("DCS 客户端")) + " · " + Path.GetFileName(Profile);
}

// Existing hooks only publish snapshots after the console writes "active".
// Discovery must therefore be read-only and independent of the snapshot files.
internal sealed class HostDiscovery
{
    readonly Func<Dictionary<int,bool>> processes;
    readonly Dictionary<RunningHost,LogState> logs = new();
    internal HostDiscovery(Func<Dictionary<int,bool>>? processes = null) => this.processes = processes ?? DcsProcesses;

    static Dictionary<int,bool> DcsProcesses()
    {
        var result = new Dictionary<int,bool>();
        foreach (var name in new[] { "DCS_server", "DCS" })
            foreach (var process in Process.GetProcessesByName(name))
                using (process) result[process.Id] = name == "DCS_server";
        return result;
    }

    // FILE_PROCESS_IDS_USING_FILE_INFORMATION on Windows x64 has a DWORD
    // count, padding and an array of ULONG_PTR process IDs. Query the same
    // handle we read, so an old or rotated log cannot win by timestamp.
    [StructLayout(LayoutKind.Sequential)]
    struct IoStatus { public IntPtr Status; public nuint Information; }

    [DllImport("ntdll.dll")]
    static extern int NtQueryInformationFile(SafeFileHandle file, out IoStatus status,
        [Out] nuint[] result, uint bytes, int informationClass);

    static int Owner(SafeFileHandle handle, Dictionary<int,bool> dcs)
    {
        const int FileProcessIdsUsingFileInformation = 47;
        var data = new nuint[128];
        if (NtQueryInformationFile(handle, out _, data, (uint)(data.Length * IntPtr.Size),
                FileProcessIdsUsingFileInformation) != 0) return 0;
        int count = (int)(uint)data[0], owner = 0;
        if (count < 1 || count >= data.Length) return 0;
        for (int i = 1; i <= count; i++)
        {
            int pid = (int)data[i];
            if (!dcs.ContainsKey(pid)) continue;
            if (owner != 0 && owner != pid) return 0;
            owner = pid;
        }
        return owner;
    }

    internal RunningHost[] Scan(string savedGames, params string[] preferred)
    {
        var dcs = processes();
        if (dcs.Count == 0) { logs.Clear(); return []; }
        var paths = new HashSet<string>(preferred, StringComparer.OrdinalIgnoreCase);
        try
        {
            if (Directory.Exists(savedGames))
                foreach (var path in Directory.EnumerateDirectories(savedGames)) paths.Add(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Trace.WriteLine(e.Message); }

        var seen = new HashSet<RunningHost>();
        var active = new List<RunningHost>();
        foreach (var path in paths.Order(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
                path.StartsWith(@"\\", StringComparison.Ordinal)) continue;
            var file = Path.Combine(path, "Logs", "dcs.log");
            if (!File.Exists(file) || !Directory.Exists(Path.Combine(path, "Config"))) continue;
            try
            {
                using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                int pid = Owner(stream.SafeFileHandle, dcs);
                if (pid == 0) continue;
                var host = new RunningHost(Path.TrimEndingDirectorySeparator(path), dcs[pid], pid);
                if (!seen.Add(host)) continue;
                if (!logs.TryGetValue(host, out var state)) logs[host] = state = new();
                if (state.Hosting(stream)) active.Add(host);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Trace.WriteLine(e.Message);
            }
        }
        foreach (var host in logs.Keys.Except(seen).ToArray()) logs.Remove(host);
        return active.ToArray();
    }

    // Use the selected host's current log only. The address registered with
    // DCS may be on a gateway. Its game port never belongs to our TCP listener.
    internal static IPAddress? RegisteredAddress(string profile)
    {
        try
        {
            using var log = File.Open(Path.Combine(profile,"Logs","dcs.log"), FileMode.Open,
                FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            IPAddress? address = null;
            ScanBackwards(log, 0, log.Length, line =>
            {
                if (Transition(line) != null) return true;
                var message = NetworkMessage(line);
                var prefix = "Registering server as "u8;
                if (!message.StartsWith(prefix)) return false;
                var endpoint = message[prefix.Length..];
                int space = endpoint.IndexOf((byte)' ');
                if (space >= 0) endpoint = endpoint[..space];
                int colon = endpoint.IndexOf((byte)':');
                if (colon > 0 && endpoint[..colon].Count((byte)'.') == 3 &&
                    ushort.TryParse(endpoint[(colon+1)..],out var port) && port > 0 &&
                    IPAddress.TryParse(System.Text.Encoding.ASCII.GetString(endpoint[..colon]),out var ip) &&
                    ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(ip) && ip.GetAddressBytes()[0] is > 0 and < 224)
                    address = ip;
                return true;
            });
            return address;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    // Only ASYNCNET host transitions count. A client joining somebody else's
    // server also loads the hook and starts a simulation. Pause is not a stop.
    sealed class LogState
    {
        long offset;
        bool hosting;
        DateTime created;

        internal bool Hosting(FileStream log)
        {
            var stamp = File.GetCreationTimeUtc(log.SafeFileHandle);
            long end = log.Length;
            if (stamp != created || end < offset)
            {
                offset = 0;
                hosting = false;
                created = stamp;
            }
            if (end == offset) return hosting;

            ScanBackwards(log, offset, end, line =>
            {
                if (Transition(line) is not bool state) return false;
                hosting = state;
                return true;
            });
            offset = end;
            return hosting;
        }
    }

    delegate bool InspectLine(ReadOnlySpan<byte> line);
    static void ScanBackwards(FileStream log, long offset, long end, InspectLine inspect)
    {
        // Scan backwards to the newest complete transition. Read only appended
        // bytes on later polls, with overlap for a transition split by a write.
        const int block = 64 * 1024, overlap = 256;
        var buffer = ArrayPool<byte>.Shared.Rent(block + overlap);
        try
        {
            for (long right = end; right > offset; right -= block)
            {
                long left = Math.Max(0, Math.Max(offset, right - block) - overlap);
                log.Position = left;
                var bytes = buffer.AsSpan(0, (int)(right - left));
                log.ReadExactly(bytes);
                int newline = bytes.LastIndexOf((byte)'\n');
                while (newline >= 0)
                {
                    var before = bytes[..newline];
                    int start = before.LastIndexOf((byte)'\n') + 1;
                    var line = before[start..].TrimEnd((byte)'\r');
                    if (inspect(line)) return;
                    newline = start - 1;
                }
            }
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    static ReadOnlySpan<byte> NetworkMessage(ReadOnlySpan<byte> line)
    {
        // Timestamp YYYY-MM-DD HH:mm:ss.fff precedes the log level.
        if (line.Length < 50 || line[4] != '-' || line[10] != ' ') return default;
        var entry = line[23..].TrimStart((byte)' ');
        if (!entry.StartsWith("INFO "u8)) return default;
        var message = entry[5..].TrimStart((byte)' ');
        var prefix = "ASYNCNET (Main): "u8;
        return message.StartsWith(prefix) ? message[prefix.Length..] : default;
    }

    static bool? Transition(ReadOnlySpan<byte> line)
    {
        if (line.StartsWith("=== Log opened"u8) || line.SequenceEqual("=== Log closed."u8)) return false;
        var message = NetworkMessage(line);
        if (message.SequenceEqual("server has started"u8)) return true;
        if (message.SequenceEqual("server has stopped"u8)) return false;
        return null;
    }
}
