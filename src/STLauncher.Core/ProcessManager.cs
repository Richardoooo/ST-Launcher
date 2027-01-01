using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace STLauncher.Core;

public sealed class ManagedConsoleSession
{
    private const int MaxLines = 1500;
    private readonly object _gate = new();
    private readonly Queue<ConsoleLogLine> _buffer = new();

    public string ProfileId { get; }
    public bool IsManagedRunning { get; internal set; }
    public int? ActivePid { get; internal set; }

    public ManagedConsoleSession(string profileId) => ProfileId = profileId;

    internal void Append(string stream, string text)
    {
        var line = new ConsoleLogLine { Timestamp = DateTime.Now, Stream = stream, Text = StripAnsi(text) };
        lock (_gate)
        {
            _buffer.Enqueue(line);
            while (_buffer.Count > MaxLines) _buffer.Dequeue();
        }
        LineReceived?.Invoke(this, line);
    }

    public List<ConsoleLogLine> Snapshot()
    {
        lock (_gate) return _buffer.ToList();
    }

    public void Clear()
    {
        lock (_gate) _buffer.Clear();
    }

    public event EventHandler<ConsoleLogLine>? LineReceived;

    private static string StripAnsi(string input) =>
        string.IsNullOrEmpty(input) ? string.Empty : AnsiRegex.Replace(input, string.Empty);

    private static readonly Regex AnsiRegex = new(@"\x1B\[[0-?]*[ -/]*[@-~]", RegexOptions.Compiled);
}

public sealed class NativeProcessMatchResult
{
    public List<ProfileInfo> Profiles { get; set; } = [];
    public List<UnmanagedStProcess> UnmanagedProcs { get; set; } = [];
    public List<ProfileInfo> RunningProfiles => Profiles.Where(p => p.Runtime.Running).ToList();
}

public sealed partial class ProcessManager
{
    private readonly ConcurrentDictionary<int, bool> _managedPids = new();
    private readonly ConcurrentDictionary<int, string> _cmdLineCache = new();
    private readonly ConcurrentDictionary<string, ManagedConsoleSession> _consoles = new(StringComparer.OrdinalIgnoreCase);
    private DateTime _lastCmdScanUtc = DateTime.MinValue;

    public ManagedConsoleSession GetConsole(string profileId) =>
        _consoles.GetOrAdd(profileId, id => new ManagedConsoleSession(id));

    public NativeProcessMatchResult RefreshRuntime(List<ProfileInfo> profiles)
    {
        // 1. 毫秒级原生 TCP 监听端口表（Windows 使用 GetExtendedTcpTable）
        var listeners = GetListeningTcpPorts();
        var listenersByPid = new Dictionary<int, List<int>>();
        var listenersByPort = new Dictionary<int, List<int>>();

        foreach (var (port, pid) in listeners)
        {
            if (!listenersByPid.TryGetValue(pid, out var pList))
                listenersByPid[pid] = pList = [];
            if (!pList.Contains(port)) pList.Add(port);

            if (!listenersByPort.TryGetValue(port, out var pidList))
                listenersByPort[port] = pidList = [];
            if (!pidList.Contains(pid)) pidList.Add(pid);
        }

        // 2. 枚举当前 node.exe 进程，并按需刷新命令行缓存（避免每次都调外部命令）
        var nodePids = Process.GetProcessesByName("node")
            .Select(p =>
            {
                try { return p.Id; } catch { return -1; }
                finally { p.Dispose(); }
            })
            .Where(id => id > 0)
            .ToHashSet();

        foreach (var cachedPid in _cmdLineCache.Keys.ToList())
        {
            if (!nodePids.Contains(cachedPid))
            {
                _cmdLineCache.TryRemove(cachedPid, out _);
                _managedPids.TryRemove(cachedPid, out _);
            }
        }

        var missingCmd = nodePids.Any(id => !_cmdLineCache.ContainsKey(id));
        if (OperatingSystem.IsWindows() && (missingCmd || (DateTime.UtcNow - _lastCmdScanUtc).TotalSeconds > 15))
        {
            RefreshNodeCommandLinesWindows();
            _lastCmdScanUtc = DateTime.UtcNow;
        }

        var stProcs = new List<(int Pid, string Cmd, string? CfgPath, List<int> Ports, string Source)>();
        foreach (var pid in nodePids)
        {
            var cmd = _cmdLineCache.GetValueOrDefault(pid, string.Empty);
            if (!IsSillyTavernCmd(cmd)) continue;
            var cfg = ExtractConfigPath(cmd);
            var ports = listenersByPid.GetValueOrDefault(pid) ?? [];
            var src = _managedPids.ContainsKey(pid) ? "launcher" : "external";
            stProcs.Add((pid, cmd, cfg is null ? null : NormalizePath(cfg), ports, src));
        }

        var portOwners = profiles
            .GroupBy(p => p.Port)
            .ToDictionary(g => g.Key, g => g.Select(x => x.Id).ToList());

        var matchedPids = new HashSet<int>();
        foreach (var p in profiles)
        {
            var normCfg = NormalizePath(p.ConfigPath);
            (int Pid, string Cmd, string? CfgPath, List<int> Ports, string Source)? match = null;

            foreach (var sp in stProcs)
            {
                if (matchedPids.Contains(sp.Pid)) continue;
                if (p.IsMain && (sp.CfgPath is null || sp.CfgPath == normCfg)) { match = sp; break; }
                if (!p.IsMain && sp.CfgPath == normCfg) { match = sp; break; }
            }
            if (match is null)
            {
                foreach (var sp in stProcs)
                {
                    if (matchedPids.Contains(sp.Pid)) continue;
                    if (sp.Ports.Contains(p.Port)) { match = sp; break; }
                }
            }

            if (match is not null) matchedPids.Add(match.Value.Pid);

            var conflicts = new List<PortConflict>();
            if (portOwners.TryGetValue(p.Port, out var owners))
            {
                var dupes = owners.Where(id => id != p.Id).ToList();
                if (dupes.Count > 0)
                    conflicts.Add(new PortConflict
                    {
                        Type = "profile-duplicate",
                        Message = $"与 Profile「{string.Join("、", dupes)}」配置了相同端口 {p.Port}",
                    });
            }
            if (listenersByPort.TryGetValue(p.Port, out var portPids))
            {
                var foreign = portPids.FirstOrDefault(pid => match is null || pid != match.Value.Pid);
                if (foreign > 0)
                    conflicts.Add(new PortConflict
                    {
                        Type = "port-in-use",
                        Pid = foreign,
                        Message = $"端口 {p.Port} 正被其他进程占用 (PID {foreign})",
                    });
            }

            var activePort = match is not null
                ? (match.Value.Ports.Count > 0 ? match.Value.Ports[0] : p.Port)
                : (int?)null;

            p.Runtime = new ProfileRuntime
            {
                Running = match is not null,
                Pid = match?.Pid,
                ActivePort = activePort,
                Ports = match?.Ports ?? [],
                Source = match?.Source ?? string.Empty,
                Url = $"http://127.0.0.1:{activePort ?? p.Port}",
                Conflicts = conflicts,
            };
        }

        var unmanaged = stProcs
            .Where(sp => !matchedPids.Contains(sp.Pid))
            .Select(sp => new UnmanagedStProcess { Pid = sp.Pid, CommandLine = sp.Cmd, Ports = sp.Ports })
            .ToList();

        return new NativeProcessMatchResult { Profiles = profiles, UnmanagedProcs = unmanaged };
    }

    public static bool IsPortFreeOnHost(int port)
    {
        try
        {
            using var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static int FindNextAvailablePort(IEnumerable<ProfileInfo> profiles, int start = 12346, int end = 12450)
    {
        var reserved = profiles.Select(p => p.Port).ToHashSet();
        for (var port = start; port <= end; port++)
        {
            if (reserved.Contains(port)) continue;
            if (IsPortFreeOnHost(port)) return port;
        }
        throw new InvalidOperationException($"在端口范围 {start}-{end} 内未找到可用端口。");
    }

    public static PortCheckResult CheckPort(IEnumerable<ProfileInfo> profiles, int port, string? excludeId = null)
    {
        if (port < 1 || port > 65535)
            return new PortCheckResult { Port = port, Valid = false, Available = false, Reason = "端口范围须为 1–65535" };

        var dup = profiles.FirstOrDefault(p => p.Port == port && !string.Equals(p.Id, excludeId, StringComparison.OrdinalIgnoreCase));
        if (dup is not null)
            return new PortCheckResult { Port = port, Valid = true, Available = false, Reason = $"已被「{dup.DisplayName}」配置" };

        if (!IsPortFreeOnHost(port))
            return new PortCheckResult { Port = port, Valid = true, Available = false, Reason = "当前正被本机其他进程占用" };

        return new PortCheckResult { Port = port, Valid = true, Available = true, Reason = "端口可用" };
    }

    public int Launch(ProfileInfo profile, string stDir, string launchMode = "background")
    {
        if (!ConfigStore.IsValidStDir(stDir))
            throw new InvalidOperationException("SillyTavern 本体路径无效。");

        var args = profile.IsMain
            ? "server.js"
            : $"server.js --configPath \"{profile.ConfigPath}\"";

        if (launchMode == "terminal" && OperatingSystem.IsWindows())
        {
            var title = $"ST - {profile.DisplayName} ({profile.Port})".Replace("\"", string.Empty);
            var psi = new ProcessStartInfo("cmd.exe", $"/c start \"{title}\" cmd /k \"cd /d \"{stDir}\" && set NODE_ENV=production && node {args}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            _lastCmdScanUtc = DateTime.MinValue;
            return proc?.Id ?? 0;
        }

        // background 模式：无黑框进程托管 + 实时环形终端缓冲 + 落盘日志文件
        var session = GetConsole(profile.Id);
        var logDir = profile.IsMain ? Path.Combine(stDir, "data") : profile.ProfileDir;
        Directory.CreateDirectory(logDir);
        var outPath = Path.Combine(logDir, "server.out.log");
        var errPath = Path.Combine(logDir, "server.err.log");

        var startInfo = new ProcessStartInfo("node", args)
        {
            WorkingDirectory = stDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        startInfo.Environment["NODE_ENV"] = "production";
        startInfo.Environment["NO_COLOR"] = "1";

        var child = Process.Start(startInfo)
            ?? throw new InvalidOperationException("无法拉起 node.exe，请确认已安装 Node.js。");

        // 酒馆无需终端输入，立即关闭 stdin 防止子进程阻塞等待交互
        try { child.StandardInput.Close(); } catch { }

        child.EnableRaisingEvents = true;
        _managedPids[child.Id] = true;
        _cmdLineCache[child.Id] = $"node {args}";
        session.IsManagedRunning = true;
        session.ActivePid = child.Id;
        session.Append("sys", $"[CONTAINER STARTED] {profile.DisplayName}  PID={child.Id}  PORT=:{profile.Port}");
        try { File.WriteAllText(Path.Combine(logDir, "server.pid"), child.Id.ToString()); } catch { }

        var outLock = new object();
        var errLock = new object();
        child.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            session.Append("out", e.Data);
            try { lock (outLock) File.AppendAllText(outPath, e.Data + Environment.NewLine); } catch { }
        };
        child.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            session.Append("err", e.Data);
            try { lock (errLock) File.AppendAllText(errPath, e.Data + Environment.NewLine); } catch { }
        };
        child.Exited += (_, _) =>
        {
            int? code = null;
            try { code = child.ExitCode; } catch { }
            session.IsManagedRunning = false;
            session.ActivePid = null;
            session.Append("sys", $"[CONTAINER EXITED] {profile.DisplayName}  EXIT={code?.ToString() ?? "?"}");
            _managedPids.TryRemove(child.Id, out _);
            _cmdLineCache.TryRemove(child.Id, out _);
            try { child.Dispose(); } catch { }
        };
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();

        return child.Id;
    }

    public async Task StopAsync(int pid)
    {
        if (pid <= 0) return;
        try
        {
            using var proc = Process.GetProcessById(pid);
            proc.Kill(entireProcessTree: true);
            await Task.Run(() => proc.WaitForExit(4000));
        }
        catch (ArgumentException) { }
        _managedPids.TryRemove(pid, out _);
        _cmdLineCache.TryRemove(pid, out _);
    }

    public async Task<int> RestartAsync(ProfileInfo profile, string stDir, string launchMode = "background")
    {
        if (profile.Runtime.Running && profile.Runtime.Pid.HasValue)
        {
            await StopAsync(profile.Runtime.Pid.Value);
            for (var i = 0; i < 10; i++)
            {
                await Task.Delay(350);
                if (IsPortFreeOnHost(profile.Port)) break;
            }
        }
        return Launch(profile, stDir, launchMode);
    }

    public static (string Out, string Err) ReadLogs(ProfileInfo profile, string stDir, int lines = 160)
    {
        var logDir = profile.IsMain ? Path.Combine(stDir, "data") : profile.ProfileDir;
        return (Tail(Path.Combine(logDir, "server.out.log"), lines), Tail(Path.Combine(logDir, "server.err.log"), lines));
    }

    public static void ClearLogs(ProfileInfo profile, string stDir)
    {
        var logDir = profile.IsMain ? Path.Combine(stDir, "data") : profile.ProfileDir;
        foreach (var name in new[] { "server.out.log", "server.err.log" })
        {
            var p = Path.Combine(logDir, name);
            if (File.Exists(p)) File.WriteAllText(p, string.Empty);
        }
    }

    public static void OpenBrowser(string url)
    {
        if (!url.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase)
            && !url.StartsWith("http://localhost:", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("仅允许打开本地地址。");
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
    }

    public static void OpenFolder(string dirPath)
    {
        if (!Directory.Exists(dirPath))
            throw new InvalidOperationException($"目录不存在: {dirPath}");
        Process.Start(new ProcessStartInfo("explorer.exe", Path.GetFullPath(dirPath)) { UseShellExecute = true });
    }

    private static string Tail(string path, int lines)
    {
        if (!File.Exists(path)) return string.Empty;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            const int maxBytes = 64 * 1024;
            var start = Math.Max(0, fs.Length - maxBytes);
            fs.Seek(start, SeekOrigin.Begin);
            using var sr = new StreamReader(fs);
            var arr = sr.ReadToEnd().Split(["\r\n", "\n"], StringSplitOptions.None);
            return string.Join(Environment.NewLine, arr.TakeLast(lines));
        }
        catch { return string.Empty; }
    }

    private void RefreshNodeCommandLinesWindows()
    {
        try
        {
            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -Command \"[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; @(Get-CimInstance Win32_Process -Filter \\\"Name='node.exe'\\\" | Select-Object ProcessId, CommandLine) | ConvertTo-Json -Compress\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8,
            };
            using var proc = Process.Start(psi);
            if (proc is null) return;
            var stdout = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3500);
            if (string.IsNullOrWhiteSpace(stdout)) return;
            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in root.EnumerateArray()) StoreCmd(item);
            }
            else if (root.ValueKind == JsonValueKind.Object)
            {
                StoreCmd(root);
            }
        }
        catch { }
    }

    private void StoreCmd(JsonElement el)
    {
        if (el.TryGetProperty("ProcessId", out var pidEl) && pidEl.TryGetInt32(out var pid))
        {
            var cmd = el.TryGetProperty("CommandLine", out var cmdEl) ? cmdEl.GetString() ?? string.Empty : string.Empty;
            _cmdLineCache[pid] = cmd;
        }
    }

    private static bool IsSillyTavernCmd(string cmd) =>
        !string.IsNullOrWhiteSpace(cmd) && cmd.Contains("server.js", StringComparison.OrdinalIgnoreCase);

    private static string? ExtractConfigPath(string cmd)
    {
        var m = ConfigPathRegex().Match(cmd);
        return m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : (m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value)) : null;
    }

    private static string NormalizePath(string p) => p.Replace('\\', '/').TrimEnd('/').ToLowerInvariant();

    // ==================== Win32 原生 TCP 监听端口表（毫秒级） ====================

    private static List<(int Port, int Pid)> GetListeningTcpPorts()
    {
        var list = new List<(int, int)>();
        if (!OperatingSystem.IsWindows()) return list;

        const int afInet = 2;
        const int tcpTableOwnerPidListener = 3;
        int size = 0;
        _ = GetExtendedTcpTable(IntPtr.Zero, ref size, true, afInet, tcpTableOwnerPidListener, 0);
        if (size <= 0) return list;

        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            var ret = GetExtendedTcpTable(buffer, ref size, true, afInet, tcpTableOwnerPidListener, 0);
            if (ret != 0) return list;
            var count = Marshal.ReadInt32(buffer);
            var rowPtr = IntPtr.Add(buffer, 4);
            var rowSize = Marshal.SizeOf<MibTcpRowOwnerPid>();
            for (var i = 0; i < count; i++)
            {
                var row = Marshal.PtrToStructure<MibTcpRowOwnerPid>(rowPtr);
                var port = ((row.localPort & 0xFF) << 8) | ((row.localPort >> 8) & 0xFF);
                list.Add((port, (int)row.owningPid));
                rowPtr = IntPtr.Add(rowPtr, rowSize);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MibTcpRowOwnerPid
    {
        public uint state;
        public uint localAddr;
        public int localPort;
        public uint remoteAddr;
        public int remotePort;
        public uint owningPid;
    }

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(
        IntPtr pTcpTable,
        ref int pdwSize,
        bool bOrder,
        int ulAf,
        int tableClass,
        uint reserved);

    [GeneratedRegex(@"--configPath(?:=|\s+)(?:""([^""]+)""|'([^']+)'|(\S+))", RegexOptions.IgnoreCase)]
    private static partial Regex ConfigPathRegex();
}
