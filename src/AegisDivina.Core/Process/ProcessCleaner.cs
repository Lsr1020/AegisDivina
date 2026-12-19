using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AegisDivina.Core.Models;
using AegisDivina.Core.Paths;
using AegisDivina.Core.Security;

namespace AegisDivina.Core.Process;

public enum ProcessQueryStatus
{
    Complete,
    Partial,
    Failed
}

public sealed record ProcessSnapshot(
    int Pid,
    int ParentPid,
    string Name,
    string? ExecutablePath,
    string? CommandLine,
    DateTime? StartTimeUtc);

public sealed record ProcessListResult(
    ProcessQueryStatus Status,
    IReadOnlyList<ProcessSnapshot> Processes,
    string? Error = null);

public interface IProcessRuntime
{
    int CurrentProcessId { get; }
    ProcessListResult ListProcesses(IEnumerable<string>? filterExeNames = null);
    bool IsAlive(int pid, DateTime? expectedStartTimeUtc = null);
    bool TryGracefulClose(int pid, DateTime? expectedStartTimeUtc = null);
    bool TryKillSingle(int pid, DateTime? expectedStartTimeUtc = null, string? expectedExecutablePath = null);
}

public sealed record KillTarget(
    int Pid,
    int ParentPid,
    string Name,
    string? ExecutablePath,
    DateTime? StartTimeUtc,
    string Reason,
    bool IsTrackedChild,
    int TreeDepth);

public sealed record KillSkipped(int Pid, string Name, string Reason);

public sealed record KillPreview(
    string AppId,
    string AppName,
    ProcessQueryStatus QueryStatus,
    string? QueryError,
    IReadOnlyList<KillTarget> Targets,
    IReadOnlyList<KillSkipped> Skipped);

public sealed record KillReport(
    int RequestedCount,
    int GracefulClosedCount,
    int ForceKilledCount,
    int SkippedCount,
    int FailedCount,
    IReadOnlyList<string> Messages);

/// <summary>
/// Production Windows process runtime using targeted Win32_Process CIM queries and leaf-to-root
/// single-process termination (never entireProcessTree).
/// </summary>
public sealed class WindowsProcessRuntime : IProcessRuntime
{
    private static readonly Regex SafeExeNamePattern = new(@"^[A-Za-z0-9._\- ]+\.exe$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public int CurrentProcessId => Environment.ProcessId;

    public ProcessListResult ListProcesses(IEnumerable<string>? filterExeNames = null)
    {
        try
        {
            var filterClause = BuildCimFilter(filterExeNames);
            var query = string.IsNullOrEmpty(filterClause)
                ? "Get-CimInstance Win32_Process"
                : $"Get-CimInstance Win32_Process -Filter \"{filterClause}\"";

            var script = "$ProgressPreference='SilentlyContinue'; " +
                "[Console]::OutputEncoding=[System.Text.UTF8Encoding]::new($false); " +
                "$ErrorActionPreference='Stop'; " +
                "$rows=@(" + query +
                " | Select-Object ProcessId,ParentProcessId,Name,ExecutablePath,CommandLine," +
                "@{Name='StartTimeUtc';Expression={ if ($_.CreationDate) { $_.CreationDate.ToUniversalTime().ToString('o') } else { $null } }}); " +
                "ConvertTo-Json -InputObject $rows -Compress -Depth 3";

            var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

            var psExe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(psExe)) psExe = "powershell.exe";

            var psi = new ProcessStartInfo
            {
                FileName = psExe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-EncodedCommand");
            psi.ArgumentList.Add(encoded);

            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc is null)
                return new ProcessListResult(ProcessQueryStatus.Failed, Array.Empty<ProcessSnapshot>(), "无法启动 PowerShell 进程枚举器。");

            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            var stderrTask = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(10000))
            {
                try { proc.Kill(entireProcessTree: false); } catch { }
                return new ProcessListResult(ProcessQueryStatus.Failed, Array.Empty<ProcessSnapshot>(), "进程列表查询超时（>10s）。");
            }

            var stdout = stdoutTask.GetAwaiter().GetResult();
            var stderr = stderrTask.GetAwaiter().GetResult();

            if (proc.ExitCode != 0)
            {
                var detail = string.IsNullOrWhiteSpace(stderr) ? string.Empty : $"：{stderr.Trim()}";
                if (detail.Length > 200)
                    detail = detail[..200];
                return new ProcessListResult(ProcessQueryStatus.Failed, Array.Empty<ProcessSnapshot>(), $"进程列表查询失败（退出码 {proc.ExitCode}{detail}）。");
            }

            if (string.IsNullOrWhiteSpace(stdout))
                return new ProcessListResult(ProcessQueryStatus.Failed, Array.Empty<ProcessSnapshot>(), "进程列表查询返回空结果（退出码 0）。");

            using var doc = JsonDocument.Parse(stdout);
            var root = doc.RootElement;
            var items = root.ValueKind == JsonValueKind.Array
                ? root.EnumerateArray().ToArray()
                : (root.ValueKind == JsonValueKind.Object ? new[] { root } : Array.Empty<JsonElement>());

            var list = new List<ProcessSnapshot>(items.Length);
            foreach (var item in items)
            {
                if (!item.TryGetProperty("ProcessId", out var pidEl) || pidEl.ValueKind != JsonValueKind.Number)
                    continue;
                var pid = pidEl.GetInt32();
                var ppid = item.TryGetProperty("ParentProcessId", out var ppidEl) && ppidEl.ValueKind == JsonValueKind.Number
                    ? ppidEl.GetInt32()
                    : 0;
                var name = item.TryGetProperty("Name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
                    ? nameEl.GetString() ?? string.Empty
                    : string.Empty;
                var exePath = item.TryGetProperty("ExecutablePath", out var exeEl) && exeEl.ValueKind == JsonValueKind.String
                    ? exeEl.GetString()
                    : null;
                var cmdLine = item.TryGetProperty("CommandLine", out var cmdEl) && cmdEl.ValueKind == JsonValueKind.String
                    ? cmdEl.GetString()
                    : null;

                DateTime? startUtc = null;
                if (item.TryGetProperty("StartTimeUtc", out var dtEl) && dtEl.ValueKind == JsonValueKind.String &&
                    DateTime.TryParse(dtEl.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsedDt))
                {
                    startUtc = parsedDt.ToUniversalTime();
                }

                list.Add(new ProcessSnapshot(pid, ppid, name, exePath, cmdLine, startUtc));
            }

            return new ProcessListResult(ProcessQueryStatus.Complete, list);
        }
        catch (Exception ex)
        {
            return new ProcessListResult(ProcessQueryStatus.Failed, Array.Empty<ProcessSnapshot>(), $"进程枚举异常：{ex.Message}");
        }
    }

    public bool IsAlive(int pid, DateTime? expectedStartTimeUtc = null)
    {
        if (pid <= 0) return false;
        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById(pid);
            if (proc.HasExited) return false;

            if (expectedStartTimeUtc is { } expected)
            {
                try
                {
                    var actual = proc.StartTime.ToUniversalTime();
                    if (Math.Abs((actual - expected).TotalSeconds) > 2)
                        return false;
                }
                catch
                {
                    return false;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool TryGracefulClose(int pid, DateTime? expectedStartTimeUtc = null)
    {
        if (expectedStartTimeUtc is null)
            return false;

        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById(pid);
            if (proc.HasExited) return true;
            if (Math.Abs((proc.StartTime.ToUniversalTime() - expectedStartTimeUtc.Value).TotalSeconds) > 2)
                return false;

            return proc.MainWindowHandle != IntPtr.Zero && proc.CloseMainWindow();
        }
        catch
        {
            return false;
        }
    }

    public bool TryKillSingle(int pid, DateTime? expectedStartTimeUtc = null, string? expectedExecutablePath = null)
    {
        if (pid <= 4 || expectedStartTimeUtc is null)
            return false;

        try
        {
            using var proc = System.Diagnostics.Process.GetProcessById(pid);
            if (proc.HasExited) return true;

            var actualStart = proc.StartTime.ToUniversalTime();
            if (Math.Abs((actualStart - expectedStartTimeUtc.Value).TotalSeconds) > 2)
                return false;

            if (!string.IsNullOrWhiteSpace(expectedExecutablePath))
            {
                try
                {
                    var modulePath = proc.MainModule?.FileName;
                    if (!string.IsNullOrWhiteSpace(modulePath) &&
                        !NormalizePath(modulePath).Equals(NormalizePath(expectedExecutablePath), StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }
                catch
                {
                    // MainModule may be inaccessible across architectures/MSIX ACLs; StartTime + CIM pre-check already ran.
                }
            }

            proc.Kill(entireProcessTree: false);
            proc.WaitForExit(1500);
            return proc.HasExited;
        }
        catch
        {
            return !IsAlive(pid, expectedStartTimeUtc);
        }
    }

    private static string NormalizePath(string path) => path.Trim().Replace('/', '\\');

    private static string BuildCimFilter(IEnumerable<string>? filterExeNames)
    {
        if (filterExeNames is null) return string.Empty;

        var clauses = new List<string>();
        foreach (var raw in filterExeNames)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var name = Path.GetFileName(raw.Trim());
            if (!name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                name += ".exe";
            if (!SafeExeNamePattern.IsMatch(name))
                continue;
            clauses.Add($"Name = '{name}'");
        }

        return string.Join(" OR ", clauses.Distinct(StringComparer.OrdinalIgnoreCase));
    }
}

/// <summary>
/// Previews and executes identity-verified, leaf-to-root process termination for individual apps or
/// all managed entries. Automatically skips any branch containing protected or unverifiable descendants.
/// </summary>
public sealed class ProcessCleaner
{
    private static readonly Regex WindowsAppsPrefixPattern = new(
        @"^(?<root>.+?\\WindowsApps)\\(?<prefix>[^_\\]+)_(?<rest>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SquirrelRootPattern = new(
        @"^(?<parent>.+)\\app-[^\\]+\\(?<rel>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex NumericVersionSubdirPattern = new(
        @"^(?<parent>.+)\\(?<ver>\d+(?:\.\d+){1,3})\\(?<rel>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly IProcessRuntime _runtime;
    private readonly ProcessTracker _tracker;
    private readonly IReadOnlyCollection<string>? _extraProtectedExecutables;
    private readonly string _userLocalAppData;
    private readonly string _userProfile;

    public ProcessCleaner(
        IProcessRuntime runtime,
        ProcessTracker tracker,
        IReadOnlyCollection<string>? extraProtectedExecutables = null,
        string? userLocalAppData = null,
        string? userProfile = null)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        _extraProtectedExecutables = extraProtectedExecutables;
        _userLocalAppData = NormalizeDirPrefix(userLocalAppData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
        _userProfile = NormalizeDirPrefix(userProfile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
    }

    public KillPreview PreviewKillForApp(AppEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var list = _runtime.ListProcesses();
        if (list.Status != ProcessQueryStatus.Complete)
        {
            return new KillPreview(
                entry.Id,
                entry.Name,
                list.Status,
                list.Error ?? "进程枚举未完整成功，已安全阻止清理。",
                Array.Empty<KillTarget>(),
                Array.Empty<KillSkipped>());
        }

        return PreviewKillForApp(entry, list.Processes);
    }

    public IReadOnlyDictionary<string, KillPreview> PreviewKillByApp(IEnumerable<AppEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var list = _runtime.ListProcesses();
        var result = new Dictionary<string, KillPreview>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries)
        {
            result[entry.Id] = list.Status != ProcessQueryStatus.Complete
                ? new KillPreview(
                    entry.Id,
                    entry.Name,
                    list.Status,
                    list.Error ?? "进程枚举失败。",
                    Array.Empty<KillTarget>(),
                    Array.Empty<KillSkipped>())
                : PreviewKillForApp(entry, list.Processes);
        }
        return result;
    }

    public KillPreview PreviewKillAll(IEnumerable<AppEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var list = _runtime.ListProcesses();
        if (list.Status != ProcessQueryStatus.Complete)
        {
            return new KillPreview(
                "all",
                "全部托管应用",
                list.Status,
                list.Error ?? "进程枚举未完整成功，已安全阻止 All Kills。",
                Array.Empty<KillTarget>(),
                Array.Empty<KillSkipped>());
        }

        var targetsByPid = new Dictionary<int, KillTarget>();
        var skipped = new List<KillSkipped>();

        foreach (var entry in entries)
        {
            var sub = PreviewKillForApp(entry, list.Processes);
            foreach (var target in sub.Targets)
            {
                if (!targetsByPid.TryGetValue(target.Pid, out var existing) || target.TreeDepth > existing.TreeDepth)
                    targetsByPid[target.Pid] = target;
            }
            skipped.AddRange(sub.Skipped);
        }

        return new KillPreview(
            "all",
            "全部托管应用",
            ProcessQueryStatus.Complete,
            null,
            targetsByPid.Values.OrderByDescending(t => t.TreeDepth).ThenByDescending(t => t.Pid).ToList(),
            skipped.DistinctBy(s => (s.Pid, s.Name, s.Reason)).ToList());
    }

    public async Task<KillReport> ExecuteKillAsync(
        KillPreview preview,
        int gracefulWaitMs = 800,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        var messages = new List<string>();

        if (preview.QueryStatus != ProcessQueryStatus.Complete)
        {
            return new KillReport(
                0,
                0,
                0,
                0,
                Math.Max(1, preview.Targets.Count),
                new[] { preview.QueryError ?? "预览状态非完整，已拒绝执行清理。" });
        }

        if (preview.Targets.Count == 0)
        {
            _tracker.PruneDead(_runtime);
            return new KillReport(0, 0, 0, 0, 0, messages);
        }

        var initialFresh = _runtime.ListProcesses();
        if (initialFresh.Status != ProcessQueryStatus.Complete)
        {
            return new KillReport(
                preview.Targets.Count,
                0,
                0,
                0,
                preview.Targets.Count,
                new[] { initialFresh.Error ?? "执行前重新枚举进程失败，已安全中止清理。" });
        }

        var (verifiedTargets, skippedCount) = FilterVerifiedTargets(preview.Targets, initialFresh.Processes, messages);

        if (verifiedTargets.Count == 0)
        {
            _tracker.PruneDead(_runtime);
            return new KillReport(preview.Targets.Count, 0, 0, skippedCount, 0, messages);
        }

        foreach (var target in verifiedTargets)
        {
            _runtime.TryGracefulClose(target.Pid, target.StartTimeUtc);
        }

        var remaining = verifiedTargets.Where(t => _runtime.IsAlive(t.Pid, t.StartTimeUtc)).ToList();
        if (remaining.Count > 0 && gracefulWaitMs > 0)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(gracefulWaitMs);
            while (DateTime.UtcNow < deadline && remaining.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(150, ct).ConfigureAwait(false);
                remaining = remaining.Where(t => _runtime.IsAlive(t.Pid, t.StartTimeUtc)).ToList();
            }
        }

        var gracefulClosedCount = verifiedTargets.Count - remaining.Count;
        var forceKilledCount = 0;
        var failedCount = 0;

        if (remaining.Count > 0)
        {
            var postGracefulList = _runtime.ListProcesses();
            if (postGracefulList.Status != ProcessQueryStatus.Complete)
            {
                failedCount = remaining.Count;
                messages.Add(postGracefulList.Error ?? "等待优雅关闭后重新枚举进程失败，已安全中止强杀。");
            }
            else
            {
                var (reverifiedSurvivors, postSkipped) = FilterVerifiedTargets(remaining, postGracefulList.Processes, messages);
                skippedCount += postSkipped;

                // Terminate strictly leaf-to-root (already sorted descending by TreeDepth), single process only.
                foreach (var target in reverifiedSurvivors.OrderByDescending(t => t.TreeDepth).ThenByDescending(t => t.Pid))
                {
                    if (!_runtime.IsAlive(target.Pid, target.StartTimeUtc))
                    {
                        gracefulClosedCount++;
                        continue;
                    }

                    if (_runtime.TryKillSingle(target.Pid, target.StartTimeUtc, target.ExecutablePath) &&
                        !_runtime.IsAlive(target.Pid, target.StartTimeUtc))
                    {
                        forceKilledCount++;
                        messages.Add($"已结束进程：{target.Name} (PID {target.Pid})");
                    }
                    else
                    {
                        failedCount++;
                        messages.Add($"结束进程失败：{target.Name} (PID {target.Pid})");
                    }
                }
            }
        }

        _tracker.PruneDead(_runtime);
        return new KillReport(
            preview.Targets.Count,
            gracefulClosedCount,
            forceKilledCount,
            skippedCount,
            failedCount,
            messages);
    }

    internal static bool MatchesAppExecutable(string? entryResolvedPath, string? candidateExePath)
    {
        if (string.IsNullOrWhiteSpace(entryResolvedPath) || string.IsNullOrWhiteSpace(candidateExePath))
            return false;

        var left = entryResolvedPath.Trim().Replace('/', '\\');
        var right = candidateExePath.Trim().Replace('/', '\\');

        if (left.Equals(right, StringComparison.OrdinalIgnoreCase))
            return true;

        var leftFile = Path.GetFileName(left);
        var rightFile = Path.GetFileName(right);
        if (!leftFile.Equals(rightFile, StringComparison.OrdinalIgnoreCase))
            return false;

        var leftMsix = WindowsAppsPrefixPattern.Match(left);
        var rightMsix = WindowsAppsPrefixPattern.Match(right);
        if (leftMsix.Success && rightMsix.Success &&
            leftMsix.Groups["root"].Value.Equals(rightMsix.Groups["root"].Value, StringComparison.OrdinalIgnoreCase) &&
            leftMsix.Groups["prefix"].Value.Equals(rightMsix.Groups["prefix"].Value, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var leftSq = SquirrelRootPattern.Match(left);
        var rightSq = SquirrelRootPattern.Match(right);
        if (leftSq.Success && rightSq.Success &&
            leftSq.Groups["parent"].Value.Equals(rightSq.Groups["parent"].Value, StringComparison.OrdinalIgnoreCase) &&
            leftSq.Groups["rel"].Value.Equals(rightSq.Groups["rel"].Value, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Squirrel stub launcher (e.g. ...\Google\Gemini\Gemini.exe) ↔ versioned child (...\app-1.x.y\Gemini.exe)
        if (rightSq.Success &&
            left.Equals($@"{rightSq.Groups["parent"].Value}\{rightSq.Groups["rel"].Value}", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (leftSq.Success &&
            right.Equals($@"{leftSq.Groups["parent"].Value}\{leftSq.Groups["rel"].Value}", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Numeric versioned subdirectory (e.g. ...\App\App.exe ↔ ...\App\11.195.4346.0\App.exe)
        var leftNum = NumericVersionSubdirPattern.Match(left);
        var rightNum = NumericVersionSubdirPattern.Match(right);
        if (leftNum.Success && rightNum.Success &&
            leftNum.Groups["parent"].Value.Equals(rightNum.Groups["parent"].Value, StringComparison.OrdinalIgnoreCase) &&
            leftNum.Groups["rel"].Value.Equals(rightNum.Groups["rel"].Value, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (rightNum.Success &&
            left.Equals($@"{rightNum.Groups["parent"].Value}\{rightNum.Groups["rel"].Value}", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (leftNum.Success &&
            right.Equals($@"{leftNum.Groups["parent"].Value}\{leftNum.Groups["rel"].Value}", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    internal static bool CommandLineContainsDir(string? commandLine, string normalizedDir)
    {
        if (string.IsNullOrWhiteSpace(commandLine) || string.IsNullOrWhiteSpace(normalizedDir))
            return false;

        var cmdDir = ArgumentCleaner.TryExtractUserDataDir(commandLine);
        return !string.IsNullOrEmpty(cmdDir) && cmdDir.Equals(normalizedDir, StringComparison.OrdinalIgnoreCase);
    }

    private KillPreview PreviewKillForApp(AppEntry entry, IReadOnlyList<ProcessSnapshot> snapshots)
    {
        var guard = ProtectedTargetGuard.ValidateAppPath(entry.ResolvedPath, _extraProtectedExecutables);
        if (!guard.Allowed)
        {
            return new KillPreview(
                entry.Id,
                entry.Name,
                ProcessQueryStatus.Complete,
                null,
                Array.Empty<KillTarget>(),
                new[] { new KillSkipped(0, entry.Name, guard.Reason) });
        }

        var byPid = snapshots.ToDictionary(s => s.Pid);
        var alivePids = byPid.Keys.ToHashSet();
        var childrenMap = BuildChildrenMap(snapshots);

        var trackedPids = _tracker.GetAliveForApp(entry.Id, _runtime).Select(t => t.Pid).ToHashSet();
        var trackedTree = CollectTreeWithDepth(trackedPids, childrenMap).Keys.ToHashSet();

        var rootMatches = new HashSet<int>(trackedPids);
        var reasonsByPid = new Dictionary<int, string>();
        foreach (var pid in trackedTree)
        {
            reasonsByPid[pid] = "本启动器拉起的受控进程树";
        }

        var matchExePath = entry.Kind == AppEntryKind.Script
            ? entry.TargetExecutablePath
            : entry.ResolvedPath;

        if (!string.IsNullOrWhiteSpace(matchExePath) &&
            !ProtectedTargetGuard.IsSharedShellOrRuntime(matchExePath) &&
            ProtectedTargetGuard.ValidateAppPath(matchExePath, _extraProtectedExecutables).Allowed)
        {
            var userDataDir = ArgumentCleaner.TryExtractUserDataDir(
                ArgumentCleaner.CombineArguments(entry.BaseArguments, entry.ExtraArguments));

            foreach (var snap in snapshots)
            {
                if (MatchesAppExecutable(matchExePath, snap.ExecutablePath))
                {
                    if (!string.IsNullOrEmpty(userDataDir))
                    {
                        if (!CommandLineContainsDir(snap.CommandLine, userDataDir))
                            continue;

                        rootMatches.Add(snap.Pid);
                        reasonsByPid.TryAdd(snap.Pid, $"匹配隔离配置目录 ({userDataDir})");
                    }
                    else
                    {
                        rootMatches.Add(snap.Pid);
                        reasonsByPid.TryAdd(snap.Pid, entry.Kind == AppEntryKind.Script
                            ? "匹配脚本关联真实主程序"
                            : "匹配应用可执行文件路径");
                    }
                    continue;
                }

                if (IsCodexDesktopEntry(matchExePath) &&
                    IsOrphanedCodexBackend(snap, alivePids, _userLocalAppData, _userProfile))
                {
                    rootMatches.Add(snap.Pid);
                    reasonsByPid.TryAdd(snap.Pid, "Codex 桌面端无主残留后端 (app-server/exec-server)");
                }
            }
        }

        var depthMap = CollectTreeWithDepth(rootMatches, childrenMap);
        var unsafeReasons = new Dictionary<int, string>();

        foreach (var (pid, depth) in depthMap)
        {
            if (!byPid.TryGetValue(pid, out var snap))
                continue;

            var isTracked = trackedTree.Contains(pid);
            var isOwnedDescendant = isTracked || depth > 0;
            if (snap.StartTimeUtc is null)
            {
                unsafeReasons[pid] = "进程启动时间不可读，无法防范 PID 复用";
                continue;
            }

            if (!ProtectedTargetGuard.IsProcessAllowedToKill(
                    snap.Pid,
                    snap.Name,
                    snap.ExecutablePath,
                    _runtime.CurrentProcessId,
                    isOwnedDescendant,
                    _extraProtectedExecutables))
            {
                unsafeReasons[pid] = "命中安全保护名单，拒绝终止";
            }
        }

        // Propagate unsafe status upward: if a descendant is protected/unverifiable, skip its ancestors too.
        var initialUnsafePids = unsafeReasons.Keys.ToList();
        foreach (var unsafePid in initialUnsafePids)
        {
            if (!byPid.TryGetValue(unsafePid, out var cur))
                continue;

            var guardLoop = new HashSet<int> { unsafePid };
            var parentPid = cur.ParentPid;
            while (depthMap.ContainsKey(parentPid) && guardLoop.Add(parentPid))
            {
                unsafeReasons.TryAdd(parentPid, $"子进程分支包含受保护或不可核验进程 (PID {unsafePid})，已跳过父进程");
                if (!byPid.TryGetValue(parentPid, out var parentSnap))
                    break;
                parentPid = parentSnap.ParentPid;
            }
        }

        var targets = new List<KillTarget>();
        var skipped = new List<KillSkipped>();

        foreach (var (pid, depth) in depthMap)
        {
            if (!byPid.TryGetValue(pid, out var snap))
                continue;

            if (unsafeReasons.TryGetValue(pid, out var skipReason))
            {
                skipped.Add(new KillSkipped(snap.Pid, snap.Name, skipReason));
                continue;
            }

            var isTracked = trackedTree.Contains(pid);
            var reason = reasonsByPid.TryGetValue(pid, out var r) ? r : "匹配应用的关联子进程";
            targets.Add(new KillTarget(
                snap.Pid,
                snap.ParentPid,
                snap.Name,
                snap.ExecutablePath,
                snap.StartTimeUtc,
                reason,
                isTracked,
                depth));
        }

        return new KillPreview(
            entry.Id,
            entry.Name,
            ProcessQueryStatus.Complete,
            null,
            targets.OrderByDescending(t => t.TreeDepth).ThenByDescending(t => t.Pid).ToList(),
            skipped);
    }

    private (List<KillTarget> Verified, int SkippedCount) FilterVerifiedTargets(
        IReadOnlyList<KillTarget> candidates,
        IReadOnlyList<ProcessSnapshot> freshSnapshots,
        List<string> messages)
    {
        var freshByPid = freshSnapshots.ToDictionary(s => s.Pid);
        var freshChildren = BuildChildrenMap(freshSnapshots);
        var verified = new List<KillTarget>();
        var skippedCount = 0;

        foreach (var target in candidates)
        {
            if (!freshByPid.TryGetValue(target.Pid, out var snap))
                continue;

            if (target.StartTimeUtc is null || snap.StartTimeUtc is null ||
                Math.Abs((snap.StartTimeUtc.Value - target.StartTimeUtc.Value).TotalSeconds) > 2 ||
                !snap.Name.Equals(target.Name, StringComparison.OrdinalIgnoreCase) ||
                !NormalizeExecutablePath(snap.ExecutablePath).Equals(NormalizeExecutablePath(target.ExecutablePath), StringComparison.OrdinalIgnoreCase))
            {
                skippedCount++;
                messages.Add($"已安全跳过（PID 复用或映像已变化）：{target.Name} (PID {target.Pid})");
                continue;
            }

            var isOwnedDescendant = target.IsTrackedChild || target.TreeDepth > 0;
            if (!ProtectedTargetGuard.IsProcessAllowedToKill(
                    snap.Pid,
                    snap.Name,
                    snap.ExecutablePath,
                    _runtime.CurrentProcessId,
                    isOwnedDescendant,
                    _extraProtectedExecutables))
            {
                skippedCount++;
                messages.Add($"已安全跳过受保护进程：{snap.Name} (PID {snap.Pid})");
                continue;
            }

            if (HasUnsafeDescendant(snap.Pid, freshChildren, out var unsafeDescPid))
            {
                skippedCount++;
                messages.Add($"已安全跳过 {snap.Name} (PID {snap.Pid})：检测到受保护或不可核验子进程 (PID {unsafeDescPid})");
                continue;
            }

            verified.Add(target);
        }

        return (verified, skippedCount);
    }

    private bool HasUnsafeDescendant(
        int rootPid,
        Dictionary<int, List<ProcessSnapshot>> childrenMap,
        out int unsafePid)
    {
        unsafePid = 0;
        var visited = new HashSet<int> { rootPid };
        var queue = new Queue<int>();
        queue.Enqueue(rootPid);

        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            if (!childrenMap.TryGetValue(cur, out var children))
                continue;

            foreach (var child in children)
            {
                if (!visited.Add(child.Pid))
                    continue;

                if (child.StartTimeUtc is null ||
                    !ProtectedTargetGuard.IsProcessAllowedToKill(
                        child.Pid,
                        child.Name,
                        child.ExecutablePath,
                        _runtime.CurrentProcessId,
                        isTrackedChild: true,
                        _extraProtectedExecutables))
                {
                    unsafePid = child.Pid;
                    return true;
                }

                queue.Enqueue(child.Pid);
            }
        }

        return false;
    }

    private static Dictionary<int, List<ProcessSnapshot>> BuildChildrenMap(IReadOnlyList<ProcessSnapshot> snapshots)
    {
        var map = new Dictionary<int, List<ProcessSnapshot>>();
        foreach (var snap in snapshots)
        {
            if (!map.TryGetValue(snap.ParentPid, out var list))
            {
                list = new List<ProcessSnapshot>();
                map[snap.ParentPid] = list;
            }
            list.Add(snap);
        }
        return map;
    }

    private static Dictionary<int, int> CollectTreeWithDepth(
        HashSet<int> seeds,
        Dictionary<int, List<ProcessSnapshot>> childrenMap)
    {
        var depths = new Dictionary<int, int>();
        var queue = new Queue<int>();

        foreach (var seed in seeds)
        {
            if (depths.TryAdd(seed, 0))
                queue.Enqueue(seed);
        }

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var nextDepth = depths[current] + 1;
            if (!childrenMap.TryGetValue(current, out var children))
                continue;

            foreach (var child in children)
            {
                if (depths.TryAdd(child.Pid, nextDepth))
                    queue.Enqueue(child.Pid);
            }
        }

        return depths;
    }

    private static bool IsCodexDesktopEntry(string? resolvedPath)
    {
        if (string.IsNullOrWhiteSpace(resolvedPath))
            return false;

        var normalized = resolvedPath.Trim().Replace('/', '\\');
        return normalized.Contains(@"\WindowsApps\OpenAI.Codex_", StringComparison.OrdinalIgnoreCase) &&
               Path.GetFileName(normalized).Equals("ChatGPT.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsOrphanedCodexBackend(
        ProcessSnapshot snap,
        HashSet<int> alivePids,
        string userLocalAppData,
        string userProfile)
    {
        // Must have strong orphan evidence: parent process is already gone.
        if (snap.ParentPid > 0 && alivePids.Contains(snap.ParentPid))
            return false;

        if (string.IsNullOrWhiteSpace(snap.ExecutablePath) || string.IsNullOrWhiteSpace(snap.CommandLine))
            return false;

        var exeName = Path.GetFileName(snap.ExecutablePath);
        if (!exeName.Equals("codex.exe", StringComparison.OrdinalIgnoreCase) &&
            !exeName.Equals("codex-exec-server.exe", StringComparison.OrdinalIgnoreCase))
            return false;

        var normalizedPath = snap.ExecutablePath.Trim().Replace('/', '\\');
        var codexBinRoot = Path.Combine(userLocalAppData, @"OpenAI\Codex\bin") + "\\";
        var codexDaemonRoot = Path.Combine(userProfile, @".codex\packages\app-server-daemon") + "\\";

        var belongsToUserCodex =
            (!string.IsNullOrEmpty(userLocalAppData) && normalizedPath.StartsWith(codexBinRoot, StringComparison.OrdinalIgnoreCase)) ||
            (!string.IsNullOrEmpty(userProfile) && normalizedPath.StartsWith(codexDaemonRoot, StringComparison.OrdinalIgnoreCase));

        if (!belongsToUserCodex)
            return false;

        var tokens = ArgumentCleaner.Tokenize(snap.CommandLine);
        return tokens.Any(t =>
            t.Equals("app-server", StringComparison.OrdinalIgnoreCase) ||
            t.Equals("exec-server", StringComparison.OrdinalIgnoreCase));
    }

    private static string NormalizeDirPrefix(string path)
        => string.IsNullOrWhiteSpace(path) ? string.Empty : Path.TrimEndingDirectorySeparator(path.Trim().Replace('/', '\\'));

    private static string NormalizeExecutablePath(string? path)
        => string.IsNullOrWhiteSpace(path) ? string.Empty : path.Trim().Replace('/', '\\');
}
