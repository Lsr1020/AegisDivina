using System.Diagnostics;
using System.Net.Sockets;
using AegisDivina.Core.Models;
using AegisDivina.Core.Network;
using AegisDivina.Core.Paths;
using AegisDivina.Core.Security;

namespace AegisDivina.Core.Process;

public enum LaunchStatus
{
    Started,
    PartiallyStarted,
    PortUnreachable,
    BlockedByGuard,
    PathNotFound,
    PathNeedsConfirmation,
    InvalidArguments,
    RouteInvalid,
    RouteChangedMidFlight,
    ProcessQueryFailed,
    AlreadyRunningWarning,
    Failed
}

public sealed record StartedProcessInfo(int Pid, DateTime StartTimeUtc);

public sealed record RunningInstanceCheckResult(
    ProcessQueryStatus Status,
    IReadOnlyList<int> Pids,
    string? Error = null);

public sealed record LaunchResult(
    LaunchStatus Status,
    string Message,
    int? PrimaryPid = null,
    int? CompanionPid = null,
    bool PrimaryProcessCreated = false,
    bool CompanionStarted = false,
    bool? DebugPortReady = null,
    bool PathWasUpgraded = false,
    string? UpgradedPath = null,
    PathResolutionResult? Resolution = null,
    IReadOnlyList<int>? ExistingPids = null,
    string? Warning = null);

public interface IProcessStarter
{
    StartedProcessInfo StartExecutable(
        string fileName,
        IReadOnlyList<string> argumentList,
        string workingDirectory,
        IDictionary<string, string> environment);

    StartedProcessInfo StartBatchScript(
        string scriptPath,
        IReadOnlyList<string> validatedArgs,
        string workingDirectory,
        IDictionary<string, string> environment);
}

public sealed class WindowsProcessStarter : IProcessStarter
{
    public StartedProcessInfo StartExecutable(
        string fileName,
        IReadOnlyList<string> argumentList,
        string workingDirectory,
        IDictionary<string, string> environment)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            WorkingDirectory = ResolveWorkDir(fileName, workingDirectory),
            UseShellExecute = false,
            CreateNoWindow = false
        };

        foreach (var arg in argumentList)
        {
            psi.ArgumentList.Add(arg);
        }

        ApplyEnvironment(psi, environment);
        return StartAndCapture(psi);
    }

    public StartedProcessInfo StartBatchScript(
        string scriptPath,
        IReadOnlyList<string> validatedArgs,
        string workingDirectory,
        IDictionary<string, string> environment)
    {
        if (!AppLaunchService.IsCmdSafePath(scriptPath))
            throw new InvalidOperationException("脚本路径包含 cmd.exe 不安全字符（\"、% 或换行符）。");

        var (valid, reason) = ArgumentCleaner.ValidateScriptArguments(validatedArgs);
        if (!valid)
            throw new InvalidOperationException(reason);

        var cmdExe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var argsText = string.Join(' ', validatedArgs);
        var psi = new ProcessStartInfo
        {
            FileName = cmdExe,
            Arguments = AppLaunchService.BuildCmdCallArguments(scriptPath, argsText),
            WorkingDirectory = ResolveWorkDir(scriptPath, workingDirectory),
            UseShellExecute = false,
            CreateNoWindow = false
        };

        ApplyEnvironment(psi, environment);
        return StartAndCapture(psi);
    }

    private static string ResolveWorkDir(string fileName, string workingDirectory)
        => string.IsNullOrWhiteSpace(workingDirectory)
            ? (Path.GetDirectoryName(fileName) ?? Environment.CurrentDirectory)
            : workingDirectory;

    private static void ApplyEnvironment(ProcessStartInfo psi, IDictionary<string, string> environment)
    {
        psi.Environment.Clear();
        foreach (var pair in environment)
        {
            psi.Environment[pair.Key] = pair.Value;
        }
    }

    private static StartedProcessInfo StartAndCapture(ProcessStartInfo psi)
    {
        using var proc = System.Diagnostics.Process.Start(psi)
            ?? throw new InvalidOperationException("系统未返回新进程实例。");

        DateTime startUtc;
        try { startUtc = proc.StartTime.ToUniversalTime(); }
        catch { startUtc = DateTime.UtcNow; }

        return new StartedProcessInfo(proc.Id, startUtc);
    }
}

/// <summary>
/// Orchestrates immutable route snapshotting, path/argument validation, proxy port probing,
/// duplicate instance verification, isolated launching, and honest companion attachment status.
/// </summary>
public sealed class AppLaunchService
{
    private readonly AppPathResolver _pathResolver;
    private readonly IProcessRuntime _runtime;
    private readonly ProcessTracker _tracker;
    private readonly IProcessStarter _starter;

    public AppLaunchService(
        AppPathResolver pathResolver,
        IProcessRuntime runtime,
        ProcessTracker tracker,
        IProcessStarter? starter = null)
    {
        _pathResolver = pathResolver ?? throw new ArgumentNullException(nameof(pathResolver));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        _starter = starter ?? new WindowsProcessStarter();
    }

    public RunningInstanceCheckResult CheckRunningInstances(
        AppEntry entry,
        string? resolvedPathOverride = null,
        string? baseArgsOverride = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var resolvedPath = resolvedPathOverride ?? entry.ResolvedPath;

        if (entry.Kind == AppEntryKind.Script ||
            string.IsNullOrWhiteSpace(resolvedPath) ||
            ProtectedTargetGuard.IsSharedShellOrRuntime(resolvedPath))
        {
            return new RunningInstanceCheckResult(ProcessQueryStatus.Complete, Array.Empty<int>());
        }

        var exeName = Path.GetFileName(resolvedPath);
        var list = _runtime.ListProcesses(new[] { exeName });
        if (list.Status != ProcessQueryStatus.Complete)
        {
            return new RunningInstanceCheckResult(
                list.Status,
                Array.Empty<int>(),
                list.Error ?? "无法枚举运行中进程，已禁止跳过重复实例检查。");
        }

        var effectiveBase = baseArgsOverride ?? entry.BaseArguments;
        var userDataDir = ArgumentCleaner.TryExtractUserDataDir(
            ArgumentCleaner.CombineArguments(effectiveBase, entry.ExtraArguments));

        var matches = new List<int>();
        foreach (var snap in list.Processes)
        {
            if (!ProcessCleaner.MatchesAppExecutable(resolvedPath, snap.ExecutablePath))
                continue;

            if (!string.IsNullOrEmpty(userDataDir) &&
                !ProcessCleaner.CommandLineContainsDir(snap.CommandLine, userDataDir))
                continue;

            matches.Add(snap.Pid);
        }

        return new RunningInstanceCheckResult(ProcessQueryStatus.Complete, matches);
    }

    public async Task<LaunchResult> LaunchAsync(
        AppEntry entry,
        RouteNode? route,
        bool allowIfAlreadyRunning = false,
        int probeTimeoutMs = 800,
        IReadOnlyCollection<int>? extraProtectedPorts = null,
        IReadOnlyCollection<string>? extraProtectedExecutables = null,
        Func<bool>? isRouteStillCurrent = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (route is null)
            return new LaunchResult(LaunchStatus.RouteInvalid, "所选出口线路不存在或已失效，已禁止启动（不会自动切为直连），请先重新选择有效线路。");

        var frozenRoute = route.Clone();
        var routeValidation = frozenRoute.Validate(extraProtectedPorts);
        if (!routeValidation.Valid)
            return new LaunchResult(LaunchStatus.RouteInvalid, routeValidation.Reason);

        var origGuard = ProtectedTargetGuard.ValidateAppPath(
            string.IsNullOrWhiteSpace(entry.OriginalPath) ? entry.ResolvedPath : entry.OriginalPath,
            extraProtectedExecutables);
        if (!origGuard.Allowed)
            return new LaunchResult(LaunchStatus.BlockedByGuard, origGuard.Reason);

        if (!string.IsNullOrWhiteSpace(entry.CompanionScriptPath))
        {
            var compGuard = ProtectedTargetGuard.ValidateAppPath(entry.CompanionScriptPath, extraProtectedExecutables);
            if (!compGuard.Allowed)
                return new LaunchResult(LaunchStatus.BlockedByGuard, $"伴随脚本受保护：{compGuard.Reason}");
        }

        var pathResult = _pathResolver.Resolve(entry, extraProtectedExecutables);
        if (pathResult.RequiresConfirmation)
        {
            return new LaunchResult(
                LaunchStatus.PathNeedsConfirmation,
                pathResult.Note,
                Resolution: pathResult);
        }

        if (!pathResult.Found)
        {
            var status = pathResult.Strategy == "blocked"
                ? LaunchStatus.BlockedByGuard
                : (pathResult.Strategy is "invalid-args" or "unsafe-script-args" ? LaunchStatus.InvalidArguments : LaunchStatus.PathNotFound);
            return new LaunchResult(status, pathResult.Note, Resolution: pathResult);
        }

        var resolvedGuard = ProtectedTargetGuard.ValidateAppPath(pathResult.ResolvedPath, extraProtectedExecutables);
        if (!resolvedGuard.Allowed)
            return new LaunchResult(LaunchStatus.BlockedByGuard, resolvedGuard.Reason, Resolution: pathResult);

        var effectiveKind = pathResult.UpdatedKind ?? entry.Kind;
        var effectiveIsChromium = pathResult.UpdatedIsChromiumLike ?? entry.IsChromiumLike;
        var effectiveBaseArgs = pathResult.UpdatedBaseArguments ?? entry.BaseArguments;
        var effectiveWorkDir = pathResult.UpdatedWorkingDirectory ?? entry.WorkingDirectory;

        var baseStrip = ArgumentCleaner.TryStripProxyArgs(effectiveBaseArgs);
        if (!baseStrip.Success)
            return new LaunchResult(LaunchStatus.InvalidArguments, $"继承参数解析失败：{baseStrip.Error}", Resolution: pathResult);

        var extraStrip = ArgumentCleaner.TryStripProxyArgs(entry.ExtraArguments);
        if (!extraStrip.Success)
            return new LaunchResult(LaunchStatus.InvalidArguments, $"附加参数解析失败：{extraStrip.Error}", Resolution: pathResult);

        var isScriptTarget = effectiveKind == AppEntryKind.Script || IsBatchScript(pathResult.ResolvedPath);
        var scriptArgs = baseStrip.Tokens.Concat(extraStrip.Tokens).ToList();
        if (isScriptTarget)
        {
            var scriptValidation = ArgumentCleaner.ValidateScriptArguments(scriptArgs);
            if (!scriptValidation.Valid)
                return new LaunchResult(LaunchStatus.InvalidArguments, scriptValidation.Reason, Resolution: pathResult);

            if (!IsCmdSafePath(pathResult.ResolvedPath))
                return new LaunchResult(LaunchStatus.InvalidArguments, "脚本路径包含 cmd.exe 不安全字符（\"、% 或换行符）。", Resolution: pathResult);
        }

        if (!frozenRoute.IsBuiltInDirect)
        {
            var probe = await ProxyPortProber.ProbeAsync(frozenRoute, probeTimeoutMs, extraProtectedPorts, ct).ConfigureAwait(false);
            if (!probe.Reachable)
            {
                return new LaunchResult(
                    LaunchStatus.PortUnreachable,
                    probe.Message,
                    PathWasUpgraded: pathResult.WasUpgraded,
                    UpgradedPath: pathResult.WasUpgraded ? pathResult.ResolvedPath : null,
                    Resolution: pathResult);
            }
        }

        if (isRouteStillCurrent is not null && !isRouteStillCurrent())
        {
            return new LaunchResult(
                LaunchStatus.RouteChangedMidFlight,
                "代理线路在探测后已被修改或删除，已安全中止本次启动，请重新确认后启动。",
                PathWasUpgraded: pathResult.WasUpgraded,
                UpgradedPath: pathResult.WasUpgraded ? pathResult.ResolvedPath : null,
                Resolution: pathResult);
        }

        if (!allowIfAlreadyRunning && effectiveIsChromium && !isScriptTarget)
        {
            var check = CheckRunningInstances(entry, pathResult.ResolvedPath, effectiveBaseArgs);
            if (check.Status != ProcessQueryStatus.Complete)
            {
                return new LaunchResult(
                    LaunchStatus.ProcessQueryFailed,
                    check.Error ?? "无法确认是否存在运行中实例，已中止启动。",
                    PathWasUpgraded: pathResult.WasUpgraded,
                    UpgradedPath: pathResult.WasUpgraded ? pathResult.ResolvedPath : null,
                    Resolution: pathResult);
            }

            if (check.Pids.Count > 0)
            {
                return new LaunchResult(
                    LaunchStatus.AlreadyRunningWarning,
                    $"检测到 {entry.Name} 已有 {check.Pids.Count} 个运行中实例（PID: {string.Join(", ", check.Pids)}）。继续启动可能被旧实例接管并忽略新代理参数；建议先清理残留后重试。",
                    PathWasUpgraded: pathResult.WasUpgraded,
                    UpgradedPath: pathResult.WasUpgraded ? pathResult.ResolvedPath : null,
                    Resolution: pathResult,
                    ExistingPids: check.Pids);
            }
        }

        var env = LaunchEnvironmentBuilder.BuildFromCurrentProcess(frozenRoute);

        StartedProcessInfo primaryProc;
        try
        {
            if (isScriptTarget)
            {
                var scriptWorkDir = Path.GetDirectoryName(pathResult.ResolvedPath) ?? effectiveWorkDir;
                primaryProc = _starter.StartBatchScript(pathResult.ResolvedPath, scriptArgs, scriptWorkDir, env);
            }
            else
            {
                var exeArgs = new List<string>();
                if (effectiveIsChromium)
                    exeArgs.Add(ArgumentCleaner.BuildChromiumProxyArgs(frozenRoute));

                var baseTokens = ArgumentCleaner.TryExtractUserDataDir(extraStrip.JoinedArgs) is not null
                    ? ArgumentCleaner.RemoveUserDataDirTokens(baseStrip.Tokens)
                    : baseStrip.Tokens;

                exeArgs.AddRange(baseTokens);
                exeArgs.AddRange(extraStrip.Tokens);

                var workDir = !pathResult.WasUpgraded &&
                              !string.IsNullOrWhiteSpace(effectiveWorkDir) &&
                              Directory.Exists(effectiveWorkDir)
                    ? effectiveWorkDir
                    : (Path.GetDirectoryName(pathResult.ResolvedPath) ?? string.Empty);

                primaryProc = _starter.StartExecutable(pathResult.ResolvedPath, exeArgs, workDir, env);
            }
        }
        catch (Exception ex)
        {
            return new LaunchResult(
                LaunchStatus.Failed,
                $"启动失败：{ex.Message}",
                PathWasUpgraded: pathResult.WasUpgraded,
                UpgradedPath: pathResult.WasUpgraded ? pathResult.ResolvedPath : null,
                Resolution: pathResult);
        }

        _tracker.Record(entry.Id, primaryProc.Pid, primaryProc.StartTimeUtc, "primary");

        var routeLabel = frozenRoute.IsBuiltInDirect
            ? "直连启动参数（注：无法覆盖外部强制分流工具规则）"
            : $"{frozenRoute.Name} [{frozenRoute.ToEnvProxyUri()}]";

        if (string.IsNullOrWhiteSpace(entry.CompanionScriptPath))
        {
            var summary = $"已通过 {routeLabel} 创建主进程 {entry.Name} (PID {primaryProc.Pid})" +
                          (pathResult.WasUpgraded ? $"；路径已自愈更新为 {pathResult.ResolvedPath}" : string.Empty);

            return new LaunchResult(
                LaunchStatus.Started,
                summary,
                PrimaryPid: primaryProc.Pid,
                PrimaryProcessCreated: true,
                PathWasUpgraded: pathResult.WasUpgraded,
                UpgradedPath: pathResult.WasUpgraded ? pathResult.ResolvedPath : null,
                Resolution: pathResult);
        }

        // Companion script handling: strictly separate primary creation, companion launch, and unverified plugin mount.
        int? companionPid = null;
        var companionStarted = false;
        var warnings = new List<string>();

        if (!File.Exists(entry.CompanionScriptPath))
        {
            warnings.Add($"伴随脚本不存在，已跳过：{entry.CompanionScriptPath}");
        }
        else if (!IsCmdSafePath(entry.CompanionScriptPath))
        {
            warnings.Add("伴随脚本路径包含 cmd.exe 不安全字符，已跳过。");
        }
        else
        {
            var compDir = Path.GetDirectoryName(entry.CompanionScriptPath) ?? string.Empty;
            if (File.Exists(Path.Combine(compDir, "local-env.bat")))
            {
                warnings.Add("检测到伴随脚本目录存在 local-env.bat，可能覆盖启动器注入的代理环境变量。");
            }

            var delay = Math.Clamp(entry.CompanionDelayMs, 0, 10000);
            if (delay > 0)
                await Task.Delay(delay, ct).ConfigureAwait(false);

            try
            {
                var compProc = _starter.StartBatchScript(entry.CompanionScriptPath, Array.Empty<string>(), compDir, env);
                companionPid = compProc.Pid;
                companionStarted = true;
                _tracker.Record(entry.Id, compProc.Pid, compProc.StartTimeUtc, "companion");
            }
            catch (Exception ex)
            {
                warnings.Add($"伴随脚本启动失败：{ex.Message}");
            }
        }

        bool? debugPortReady = null;
        var cdpPort = TryExtractRemoteDebuggingPort(extraStrip.Tokens.Concat(baseStrip.Tokens));
        if (cdpPort is { } port)
        {
            debugPortReady = await ProbeLoopbackPortAsync(port, 500, ct).ConfigureAwait(false);
        }

        var partialSummary = companionStarted
            ? $"主程序已创建 (PID {primaryProc.Pid})，伴随脚本已拉起 (PID {companionPid})，调试端口状态：{(debugPortReady == true ? "就绪" : debugPortReady == false ? "暂未就绪" : "未配置")}；最终实例线路与插件界面挂载需在前台核验。"
            : $"主程序已创建 (PID {primaryProc.Pid})，但伴随脚本未成功启动（仅部分成功）。";

        return new LaunchResult(
            LaunchStatus.PartiallyStarted,
            partialSummary,
            PrimaryPid: primaryProc.Pid,
            CompanionPid: companionPid,
            PrimaryProcessCreated: true,
            CompanionStarted: companionStarted,
            DebugPortReady: debugPortReady,
            PathWasUpgraded: pathResult.WasUpgraded,
            UpgradedPath: pathResult.WasUpgraded ? pathResult.ResolvedPath : null,
            Resolution: pathResult,
            Warning: warnings.Count > 0 ? string.Join(" ", warnings) : null);
    }

    internal static bool IsBatchScript(string path)
    {
        var ext = Path.GetExtension(path);
        return ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) ||
               ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsCmdSafePath(string path)
        => Path.IsPathFullyQualified(path) && path.IndexOfAny(new[] { '"', '%', '\r', '\n' }) < 0;

    internal static string BuildCmdCallArguments(string scriptPath, string scriptArgs)
    {
        var inner = string.IsNullOrWhiteSpace(scriptArgs)
            ? $"\"{scriptPath}\""
            : $"\"{scriptPath}\" {scriptArgs.Trim()}";
        return $"/c \"{inner}\"";
    }

    private static int? TryExtractRemoteDebuggingPort(IEnumerable<string> tokens)
    {
        var list = tokens.ToList();
        for (var i = 0; i < list.Count; i++)
        {
            var t = list[i];
            if (t.StartsWith("--remote-debugging-port=", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(t["--remote-debugging-port=".Length..], out var port) &&
                port is >= 1 and <= 65535)
            {
                return port;
            }
            if (t.Equals("--remote-debugging-port", StringComparison.OrdinalIgnoreCase) &&
                i + 1 < list.Count &&
                int.TryParse(list[i + 1], out var nextPort) &&
                nextPort is >= 1 and <= 65535)
            {
                return nextPort;
            }
        }
        return null;
    }

    private static async Task<bool> ProbeLoopbackPortAsync(int port, int timeoutMs, CancellationToken ct)
    {
        using var client = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeoutMs);
        try
        {
            await client.ConnectAsync("127.0.0.1", port, cts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
