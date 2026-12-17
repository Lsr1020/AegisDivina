namespace AegisDivina.Core.Security;

public sealed record GuardDecision(bool Allowed, string Reason);

/// <summary>
/// Enforces unconditional coexistence guardrails protecting dedicated targets, reserved local ports,
/// local VPN cores, shared runtimes/shells, self, and critical Windows processes.
/// </summary>
public static class ProtectedTargetGuard
{
    private static readonly HashSet<string> BlockedExecutableNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "claude.exe",
        "mihomo.exe",
        "verge-mihomo.exe",
        "clash-verge.exe",
        "clash-meta.exe",
        "clash.exe",
        "sing-box.exe",
        "xray.exe",
        "v2ray.exe",
        "v2rayn.exe",
        "flclash.exe",
        "aegisdivina.exe"
    };

    private static readonly string[] BlockedPathFragments =
    {
        @"\WindowsApps\Claude_",
        @"\AnthropicClaude\",
        @"\Claude-Data\"
    };

    private static readonly HashSet<string> SharedRuntimes = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd", "cmd.exe",
        "powershell", "powershell.exe",
        "pwsh", "pwsh.exe",
        "node", "node.exe",
        "python", "python.exe",
        "pythonw", "pythonw.exe",
        "wt", "wt.exe",
        "conhost", "conhost.exe"
    };

    private static readonly HashSet<string> CriticalSystemProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "system", "idle", "registry", "memory compression",
        "smss", "csrss", "wininit", "services", "lsass", "lsaiso",
        "winlogon", "dwm", "explorer", "svchost", "taskmgr",
        "fontdrvhost", "sihost", "ctfmon",
        "codex-windows-sandbox-service"
    };

    public static GuardDecision ValidateRoutePort(
        int port,
        IReadOnlyCollection<int>? extraProtectedPorts = null)
    {
        if (port is < 1 or > 65535)
            return new GuardDecision(false, "端口范围无效（必须为 1–65535）。");

        if (extraProtectedPorts is not null && extraProtectedPorts.Contains(port))
            return new GuardDecision(false, $"端口 {port} 为受保护保留端口，禁止添加、探测或用于代理。");

        return new GuardDecision(true, string.Empty);
    }

    public static GuardDecision ValidateAppPath(
        string? path,
        IReadOnlyCollection<string>? extraProtectedExecutables = null)
    {
        if (string.IsNullOrWhiteSpace(path))
            return new GuardDecision(false, "目标路径不能为空。");

        var normalized = path.Trim().Replace('/', '\\');
        var fileName = Path.GetFileName(normalized);

        if (!string.IsNullOrEmpty(fileName) && BlockedExecutableNames.Contains(fileName))
            return new GuardDecision(false, $"受保护目标禁止纳管或代理：{fileName}（请保留给专用或系统原生代理核心）。");

        if (extraProtectedExecutables is not null)
        {
            foreach (var extra in extraProtectedExecutables)
            {
                if (string.IsNullOrWhiteSpace(extra)) continue;
                var normExtra = extra.Trim().Replace('/', '\\');
                if (normExtra.Contains('\\'))
                {
                    if (normalized.Equals(normExtra, StringComparison.OrdinalIgnoreCase))
                        return new GuardDecision(false, $"受本地保护配置限制，禁止纳管：{fileName}");
                }
                else if (!string.IsNullOrEmpty(fileName) &&
                         fileName.Equals(normExtra, StringComparison.OrdinalIgnoreCase))
                {
                    return new GuardDecision(false, $"受本地保护配置限制，禁止纳管：{fileName}");
                }
            }
        }

        foreach (var fragment in BlockedPathFragments)
        {
            if (normalized.Contains(fragment, StringComparison.OrdinalIgnoreCase))
                return new GuardDecision(false, $"受保护目录禁止纳管或代理：{fragment}");
        }

        return new GuardDecision(true, string.Empty);
    }

    public static bool IsSharedShellOrRuntime(string? pathOrName)
    {
        if (string.IsNullOrWhiteSpace(pathOrName))
            return false;

        var fileName = Path.GetFileName(pathOrName.Trim().Replace('/', '\\'));
        return !string.IsNullOrEmpty(fileName) && SharedRuntimes.Contains(fileName);
    }

    public static bool IsCriticalSystemProcess(string? processNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(processNameOrPath))
            return false;

        var baseName = NormalizeProcessBaseName(processNameOrPath);
        return CriticalSystemProcesses.Contains(baseName);
    }

    public static bool IsProcessAllowedToKill(
        int pid,
        string processName,
        string? executablePath,
        int selfPid,
        bool isTrackedChild,
        IReadOnlyCollection<string>? extraProtectedExecutables = null)
    {
        if (pid <= 4 || pid == selfPid)
            return false;

        if (IsCriticalSystemProcess(processName))
            return false;

        var normalizedExeName = NormalizeProcessBaseName(processName) + ".exe";
        if (BlockedExecutableNames.Contains(normalizedExeName))
            return false;

        if (extraProtectedExecutables is not null)
        {
            foreach (var extra in extraProtectedExecutables)
            {
                if (string.IsNullOrWhiteSpace(extra)) continue;
                var normExtra = extra.Trim().Replace('/', '\\');
                if (!normExtra.Contains('\\') &&
                    normalizedExeName.Equals(normExtra.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? normExtra : normExtra + ".exe",
                        StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(executablePath) &&
            !ValidateAppPath(executablePath, extraProtectedExecutables).Allowed)
            return false;

        if (IsSharedShellOrRuntime(processName) ||
            (!string.IsNullOrWhiteSpace(executablePath) && IsSharedShellOrRuntime(executablePath)))
        {
            return isTrackedChild;
        }

        return true;
    }

    private static string NormalizeProcessBaseName(string value)
    {
        var fileName = Path.GetFileName(value.Trim().Replace('/', '\\'));
        return fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? fileName[..^4]
            : fileName;
    }
}
