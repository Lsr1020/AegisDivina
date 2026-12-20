using System.Diagnostics;
using System.Text.RegularExpressions;
using AegisDivina.Core.Models;
using AegisDivina.Core.Security;

namespace AegisDivina.Core.Paths;

public sealed record PathResolutionResult(
    bool Found,
    string ResolvedPath,
    bool WasUpgraded,
    string Strategy,
    string Note,
    bool RequiresConfirmation = false,
    string? SuggestedPath = null,
    string? UpdatedBaseArguments = null,
    string? UpdatedWorkingDirectory = null,
    AppEntryKind? UpdatedKind = null,
    bool? UpdatedIsChromiumLike = null,
    string? UpdatedTargetExecutablePath = null);

public sealed record AppImportResult(bool Success, AppEntry? Entry, string ErrorMessage);

/// <summary>
/// Imports dropped apps (.exe, .lnk, .bat, .cmd) and self-heals stale paths across shortcut reparsing,
/// publisher-verified MSIX WindowsApps updates, and Squirrel app-x.y.z releases without silently committing
/// ambiguous filename fallbacks.
/// </summary>
public sealed class AppPathResolver
{
    private static readonly Regex WindowsAppsPattern = new(
        @"^(?<root>.+?\\WindowsApps)\\(?<prefix>[^_\\]+)_(?<ver>\d+(?:\.\d+)+)_(?<arch>[^_\\]+)__(?<pub>[^\\]+)\\(?<rel>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SquirrelPattern = new(
        @"^(?<parent>.+)\\app-(?<ver>\d+(?:\.\d+)*(?:[^\\]*))\\(?<rel>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex SafePackagePrefix = new(
        @"^[A-Za-z0-9.\-]+$",
        RegexOptions.CultureInvariant);

    private static readonly HashSet<string> KnownChromiumExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "msedge.exe", "chrome.exe", "chromium.exe", "brave.exe", "vivaldi.exe", "opera.exe",
        "antigravity.exe", "chatgpt.exe", "code.exe", "cursor.exe", "electron.exe"
    };

    private static readonly string[] ChromiumMarkerFiles =
    {
        "resources.pak",
        "icudtl.dat",
        "LICENSE.electron.txt",
        "chrome_100_percent.pak"
    };

    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, IEnumerable<string>> _enumerateDirectories;
    private readonly Func<string, IReadOnlyList<string>> _appxInstallLocator;
    private readonly Func<string, ShortcutInfo?> _shortcutLoader;

    public AppPathResolver(
        Func<string, bool>? fileExists = null,
        Func<string, IEnumerable<string>>? enumerateDirectories = null,
        Func<string, IReadOnlyList<string>>? appxInstallLocator = null,
        Func<string, ShortcutInfo?>? shortcutLoader = null)
    {
        _fileExists = fileExists ?? File.Exists;
        _enumerateDirectories = enumerateDirectories ?? SafeEnumerateDirectories;
        _appxInstallLocator = appxInstallLocator ?? DefaultAppxInstallLocator;
        _shortcutLoader = shortcutLoader ?? ShortcutResolver.TryRead;
    }

    public PathResolutionResult Resolve(
        AppEntry entry,
        IReadOnlyCollection<string>? extraProtectedExecutables = null)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // 1. Inspect .lnk FIRST even if old ResolvedPath still exists, so updated shortcuts sync cleanly.
        if (!string.IsNullOrWhiteSpace(entry.ShortcutPath) && _fileExists(entry.ShortcutPath))
        {
            var info = _shortcutLoader(entry.ShortcutPath);
            if (info is not null && !string.IsNullOrWhiteSpace(info.TargetPath))
            {
                var targetGuard = ProtectedTargetGuard.ValidateAppPath(info.TargetPath, extraProtectedExecutables);
                if (!targetGuard.Allowed)
                    return new PathResolutionResult(false, entry.ResolvedPath, false, "blocked", targetGuard.Reason);

                string? effectivePath = null;
                var strategy = "shortcut-reparse";

                if (_fileExists(info.TargetPath))
                {
                    effectivePath = info.TargetPath;
                }
                else
                {
                    var healedFromShortcut = TryResolveVersionedPath(info.TargetPath);
                    if (healedFromShortcut is not null)
                    {
                        if (healedFromShortcut.RequiresConfirmation)
                            return healedFromShortcut;
                        if (healedFromShortcut.Found)
                        {
                            effectivePath = healedFromShortcut.ResolvedPath;
                            strategy = "shortcut-" + healedFromShortcut.Strategy;
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(effectivePath))
                {
                    var resolvedGuard = ProtectedTargetGuard.ValidateAppPath(effectivePath, extraProtectedExecutables);
                    if (!resolvedGuard.Allowed)
                        return new PathResolutionResult(false, entry.ResolvedPath, false, "blocked", resolvedGuard.Reason);

                    var strip = ArgumentCleaner.TryStripProxyArgs(info.Arguments);
                    if (!strip.Success)
                        return new PathResolutionResult(false, entry.ResolvedPath, false, "invalid-args", strip.Error!);

                    var newKind = Path.GetExtension(effectivePath).ToLowerInvariant() is ".bat" or ".cmd"
                        ? AppEntryKind.Script
                        : AppEntryKind.Shortcut;

                    if (newKind == AppEntryKind.Script && strip.Tokens.Count > 0)
                    {
                        var scriptCheck = ArgumentCleaner.ValidateScriptArguments(strip.Tokens);
                        if (!scriptCheck.Valid)
                            return new PathResolutionResult(false, entry.ResolvedPath, false, "unsafe-script-args", scriptCheck.Reason);
                    }

                    var targetChanged = !string.Equals(effectivePath, entry.ResolvedPath, StringComparison.OrdinalIgnoreCase);
                    var argsChanged = !string.Equals(strip.JoinedArgs, entry.BaseArguments, StringComparison.Ordinal);
                    var shortcutPointedElsewhere = !string.Equals(effectivePath, info.TargetPath, StringComparison.OrdinalIgnoreCase);

                    var newWorkDir = shortcutPointedElsewhere || string.IsNullOrWhiteSpace(info.WorkingDirectory)
                        ? (Path.GetDirectoryName(effectivePath) ?? entry.WorkingDirectory)
                        : info.WorkingDirectory;

                    var workDirChanged = !string.Equals(newWorkDir, entry.WorkingDirectory, StringComparison.OrdinalIgnoreCase);
                    var newChromium = newKind != AppEntryKind.Script && DetectChromiumLike(effectivePath);
                    var newTargetExe = newKind == AppEntryKind.Script
                        ? (ScriptTargetDetector.TryDetectRealExecutable(effectivePath, _fileExists, extraProtectedExecutables) ?? entry.TargetExecutablePath)
                        : null;
                    var targetExeChanged = !string.Equals(newTargetExe ?? string.Empty, entry.TargetExecutablePath ?? string.Empty, StringComparison.OrdinalIgnoreCase);

                    if (targetChanged || argsChanged || workDirChanged || newKind != entry.Kind || targetExeChanged)
                    {
                        return new PathResolutionResult(
                            true,
                            effectivePath,
                            true,
                            strategy,
                            targetChanged
                                ? $"已从快捷方式同步新路径与配置：{effectivePath}"
                                : "已同步快捷方式更新的参数或工作目录。",
                            UpdatedBaseArguments: strip.JoinedArgs,
                            UpdatedWorkingDirectory: newWorkDir,
                            UpdatedKind: newKind,
                            UpdatedIsChromiumLike: newChromium,
                            UpdatedTargetExecutablePath: newTargetExe);
                    }

                    return new PathResolutionResult(true, effectivePath, false, "existing", "当前路径与快捷方式一致。");
                }
            }
        }

        // 2. Existing non-shortcut or fallback path check
        if (!string.IsNullOrWhiteSpace(entry.ResolvedPath) && _fileExists(entry.ResolvedPath))
        {
            var guard = ProtectedTargetGuard.ValidateAppPath(entry.ResolvedPath, extraProtectedExecutables);
            if (!guard.Allowed)
                return new PathResolutionResult(false, entry.ResolvedPath, false, "blocked", guard.Reason);

            if (entry.Kind == AppEntryKind.Script)
            {
                if (!string.IsNullOrWhiteSpace(entry.TargetExecutablePath) && !_fileExists(entry.TargetExecutablePath))
                {
                    var healedTarget = TryResolveVersionedPath(entry.TargetExecutablePath, AppEntryKind.Executable, false);
                    if (healedTarget is not null && healedTarget.Found &&
                        ProtectedTargetGuard.ValidateAppPath(healedTarget.ResolvedPath, extraProtectedExecutables).Allowed)
                    {
                        return new PathResolutionResult(
                            true,
                            entry.ResolvedPath,
                            true,
                            "script-target-healed",
                            $"已自愈更新脚本关联主程序：{healedTarget.ResolvedPath}",
                            UpdatedTargetExecutablePath: healedTarget.ResolvedPath);
                    }
                }
                else if (string.IsNullOrWhiteSpace(entry.TargetExecutablePath))
                {
                    var detected = ScriptTargetDetector.TryDetectRealExecutable(entry.ResolvedPath, _fileExists, extraProtectedExecutables);
                    if (!string.IsNullOrWhiteSpace(detected))
                    {
                        return new PathResolutionResult(
                            true,
                            entry.ResolvedPath,
                            true,
                            "script-target-detected",
                            $"已自动识别脚本关联主程序：{detected}",
                            UpdatedTargetExecutablePath: detected);
                    }
                }
            }

            return new PathResolutionResult(true, entry.ResolvedPath, false, "existing", "当前路径有效。");
        }

        // 3. Versioned path self-healing (MSIX WindowsApps / Squirrel / non-deterministic suggestion)
        if (!string.IsNullOrWhiteSpace(entry.ResolvedPath))
        {
            var upgraded = TryResolveVersionedPath(entry.ResolvedPath, entry.Kind, entry.IsChromiumLike);
            if (upgraded is not null)
            {
                if (upgraded.Found)
                {
                    var guard = ProtectedTargetGuard.ValidateAppPath(upgraded.ResolvedPath, extraProtectedExecutables);
                    if (!guard.Allowed)
                        return new PathResolutionResult(false, entry.ResolvedPath, false, "blocked", guard.Reason);
                }
                return upgraded;
            }
        }

        return new PathResolutionResult(false, entry.ResolvedPath, false, "missing", $"找不到目标文件：{entry.ResolvedPath}");
    }

    public AppImportResult ImportDroppedFile(
        string rawPath,
        string? defaultRouteId = null,
        IReadOnlyCollection<string>? extraProtectedExecutables = null)
    {
        if (string.IsNullOrWhiteSpace(rawPath))
            return new AppImportResult(false, null, "拖入路径为空。");

        var fullPath = Path.GetFullPath(rawPath.Trim().Trim('"'));
        if (!_fileExists(fullPath))
            return new AppImportResult(false, null, $"文件不存在：{fullPath}");

        var initialGuard = ProtectedTargetGuard.ValidateAppPath(fullPath, extraProtectedExecutables);
        if (!initialGuard.Allowed)
            return new AppImportResult(false, null, initialGuard.Reason);

        var ext = Path.GetExtension(fullPath).ToLowerInvariant();
        if (ext is not (".exe" or ".lnk" or ".bat" or ".cmd"))
            return new AppImportResult(false, null, $"暂不支持 {ext} 文件，仅支持拖入 .exe、.lnk、.bat、.cmd。");

        string resolvedPath;
        string? shortcutPath = null;
        var baseArgs = string.Empty;
        var workDir = Path.GetDirectoryName(fullPath) ?? string.Empty;
        AppEntryKind kind;

        if (ext == ".lnk")
        {
            shortcutPath = fullPath;
            var info = _shortcutLoader(fullPath);
            if (info is null || string.IsNullOrWhiteSpace(info.TargetPath))
                return new AppImportResult(false, null, $"无法解析快捷方式目标：{fullPath}");

            var targetGuard = ProtectedTargetGuard.ValidateAppPath(info.TargetPath, extraProtectedExecutables);
            if (!targetGuard.Allowed)
                return new AppImportResult(false, null, targetGuard.Reason);

            resolvedPath = info.TargetPath;
            var healed = false;
            if (!_fileExists(resolvedPath))
            {
                var resolution = TryResolveVersionedPath(resolvedPath);
                if (resolution is not null && resolution.Found)
                {
                    resolvedPath = resolution.ResolvedPath;
                    healed = true;
                }
                else if (resolution is not null && resolution.RequiresConfirmation)
                {
                    return new AppImportResult(false, null, resolution.Note);
                }
            }

            var resolvedGuard = ProtectedTargetGuard.ValidateAppPath(resolvedPath, extraProtectedExecutables);
            if (!resolvedGuard.Allowed)
                return new AppImportResult(false, null, resolvedGuard.Reason);

            var strip = ArgumentCleaner.TryStripProxyArgs(info.Arguments);
            if (!strip.Success)
                return new AppImportResult(false, null, strip.Error!);

            baseArgs = strip.JoinedArgs;

            var targetExt = Path.GetExtension(resolvedPath).ToLowerInvariant();
            kind = targetExt is ".bat" or ".cmd" ? AppEntryKind.Script : AppEntryKind.Shortcut;

            if (kind == AppEntryKind.Script && strip.Tokens.Count > 0)
            {
                var scriptCheck = ArgumentCleaner.ValidateScriptArguments(strip.Tokens);
                if (!scriptCheck.Valid)
                    return new AppImportResult(false, null, $"快捷方式指向脚本且包含不安全继承参数：{scriptCheck.Reason}");
            }

            // Preserve shortcut WorkingDirectory unless target was relocated to a different versioned path or empty.
            workDir = !healed && !string.IsNullOrWhiteSpace(info.WorkingDirectory)
                ? info.WorkingDirectory
                : (Path.GetDirectoryName(resolvedPath) ?? workDir);
        }
        else
        {
            resolvedPath = fullPath;
            kind = ext is ".bat" or ".cmd" ? AppEntryKind.Script : AppEntryKind.Executable;
        }

        var detectedTargetExe = kind == AppEntryKind.Script
            ? ScriptTargetDetector.TryDetectRealExecutable(resolvedPath, _fileExists, extraProtectedExecutables)
            : null;

        var entry = new AppEntry
        {
            Name = Path.GetFileNameWithoutExtension(fullPath),
            Kind = kind,
            OriginalPath = fullPath,
            ShortcutPath = shortcutPath,
            ResolvedPath = resolvedPath,
            TargetExecutablePath = detectedTargetExe,
            BaseArguments = baseArgs,
            ExtraArguments = string.Empty,
            WorkingDirectory = workDir,
            DefaultRouteId = string.IsNullOrWhiteSpace(defaultRouteId) ? RouteNode.DefaultProxyRouteId : defaultRouteId,
            IsChromiumLike = kind != AppEntryKind.Script && DetectChromiumLike(resolvedPath)
        };

        return new AppImportResult(true, entry, string.Empty);
    }

    // Apps whose own startup security check explicitly refuses --proxy-server on the command line.
    private static readonly HashSet<string> DisallowChromiumProxySwitchExeNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Gemini.exe"
    };

    private static readonly Regex NumericVersionFolderPattern = new(
        @"^\d+(?:\.\d+){1,3}$",
        RegexOptions.CultureInvariant);

    public bool DetectChromiumLike(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath))
            return false;

        var fileName = Path.GetFileName(exePath);
        if (DisallowChromiumProxySwitchExeNames.Contains(fileName))
            return false;

        if (KnownChromiumExeNames.Contains(fileName))
            return true;

        var dir = Path.GetDirectoryName(exePath);
        if (string.IsNullOrEmpty(dir))
            return false;

        foreach (var marker in ChromiumMarkerFiles)
        {
            if (_fileExists(Path.Combine(dir, marker)))
                return true;
        }

        // Check Squirrel / versioned stub subdirectories (e.g. ...\Gemini\Gemini.exe -> ...\Gemini\app-1.29.2\Gemini.exe)
        var versionedCandidates = new List<(string Dir, string Ver)>();
        foreach (var subDir in _enumerateDirectories(dir))
        {
            var folder = Path.GetFileName(subDir.TrimEnd('\\'));
            if (folder.StartsWith("app-", StringComparison.OrdinalIgnoreCase))
            {
                versionedCandidates.Add((subDir, folder[4..]));
            }
            else if (folder.Equals("current", StringComparison.OrdinalIgnoreCase))
            {
                versionedCandidates.Add((subDir, "999999"));
            }
            else if (NumericVersionFolderPattern.IsMatch(folder))
            {
                versionedCandidates.Add((subDir, folder));
            }
        }

        foreach (var (subDir, _) in versionedCandidates.OrderByDescending(v => v.Ver, Comparer<string>.Create(CompareVersionStrings)))
        {
            if (!_fileExists(Path.Combine(subDir, fileName)))
                continue;

            foreach (var marker in ChromiumMarkerFiles)
            {
                if (_fileExists(Path.Combine(subDir, marker)))
                    return true;
            }
        }

        return false;
    }

    internal static int CompareVersionStrings(string? left, string? right)
    {
        var a = ParseVersionSegments(left);
        var b = ParseVersionSegments(right);
        var max = Math.Max(a.Length, b.Length);
        for (var i = 0; i < max; i++)
        {
            var va = i < a.Length ? a[i] : 0;
            var vb = i < b.Length ? b[i] : 0;
            var cmp = va.CompareTo(vb);
            if (cmp != 0) return cmp;
        }
        return string.Compare(left, right, StringComparison.OrdinalIgnoreCase);
    }

    private PathResolutionResult? TryResolveVersionedPath(
        string stalePath,
        AppEntryKind currentKind = AppEntryKind.Executable,
        bool currentIsChromiumLike = false)
    {
        var normalized = stalePath.Replace('/', '\\');

        var msixMatch = WindowsAppsPattern.Match(normalized);
        if (msixMatch.Success)
        {
            var root = msixMatch.Groups["root"].Value;
            var prefix = msixMatch.Groups["prefix"].Value;
            var pub = msixMatch.Groups["pub"].Value;
            var rel = msixMatch.Groups["rel"].Value;

            var pkgPrefix = $"{prefix}_";
            var pkgSuffix = $"__{pub}";

            var candidateDirs = new List<(string Dir, string Ver)>();
            foreach (var dir in _appxInstallLocator(prefix))
            {
                if (string.IsNullOrWhiteSpace(dir)) continue;
                var dirName = Path.GetFileName(dir.TrimEnd('\\'));
                // Enforce both package prefix AND publisher identity on Appx results as well.
                if (!dirName.StartsWith(pkgPrefix, StringComparison.OrdinalIgnoreCase) ||
                    !dirName.EndsWith(pkgSuffix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var ver = ExtractWindowsAppsVersion(dir);
                if (ver is not null)
                    candidateDirs.Add((dir, ver));
            }

            foreach (var dir in _enumerateDirectories(root))
            {
                var name = Path.GetFileName(dir.TrimEnd('\\'));
                if (!name.StartsWith(pkgPrefix, StringComparison.OrdinalIgnoreCase) ||
                    !name.EndsWith(pkgSuffix, StringComparison.OrdinalIgnoreCase))
                    continue;

                var ver = ExtractWindowsAppsVersion(dir);
                if (ver is not null)
                    candidateDirs.Add((dir, ver));
            }

            foreach (var (dir, _) in candidateDirs
                         .DistinctBy(c => c.Dir, StringComparer.OrdinalIgnoreCase)
                         .OrderByDescending(c => c.Ver, Comparer<string>.Create(CompareVersionStrings)))
            {
                var candidate = Path.Combine(dir, rel);
                if (_fileExists(candidate))
                {
                    return new PathResolutionResult(
                        true,
                        candidate,
                        true,
                        "msix-windowsapps",
                        $"已自愈定位新版 MSIX 路径：{candidate}",
                        UpdatedWorkingDirectory: Path.GetDirectoryName(candidate),
                        UpdatedKind: currentKind,
                        UpdatedIsChromiumLike: currentKind != AppEntryKind.Script && (currentIsChromiumLike || DetectChromiumLike(candidate)));
                }
            }
        }

        var squirrelMatch = SquirrelPattern.Match(normalized);
        if (squirrelMatch.Success)
        {
            var parent = squirrelMatch.Groups["parent"].Value;
            var rel = squirrelMatch.Groups["rel"].Value;

            var versionDirs = new List<(string Dir, string Ver)>();
            foreach (var dir in _enumerateDirectories(parent))
            {
                var folder = Path.GetFileName(dir);
                if (!folder.StartsWith("app-", StringComparison.OrdinalIgnoreCase))
                    continue;
                versionDirs.Add((dir, folder[4..]));
            }

            foreach (var (dir, _) in versionDirs.OrderByDescending(v => v.Ver, Comparer<string>.Create(CompareVersionStrings)))
            {
                var candidate = Path.Combine(dir, rel);
                if (_fileExists(candidate))
                {
                    return new PathResolutionResult(
                        true,
                        candidate,
                        true,
                        "squirrel-versioned",
                        $"已自愈定位新版 app-* 目录：{candidate}",
                        UpdatedWorkingDirectory: Path.GetDirectoryName(candidate),
                        UpdatedKind: currentKind,
                        UpdatedIsChromiumLike: currentKind != AppEntryKind.Script && (currentIsChromiumLike || DetectChromiumLike(candidate)));
                }
            }

            var currentCandidate = Path.Combine(parent, "current", rel);
            if (_fileExists(currentCandidate))
            {
                return new PathResolutionResult(
                    true,
                    currentCandidate,
                    true,
                    "squirrel-current",
                    $"已定位 current 目录：{currentCandidate}",
                    UpdatedWorkingDirectory: Path.GetDirectoryName(currentCandidate),
                    UpdatedKind: currentKind,
                    UpdatedIsChromiumLike: currentKind != AppEntryKind.Script && (currentIsChromiumLike || DetectChromiumLike(currentCandidate)));
            }

            var parentCandidate = Path.Combine(parent, rel);
            if (_fileExists(parentCandidate))
            {
                return new PathResolutionResult(
                    false,
                    stalePath,
                    false,
                    "squirrel-parent-confirm",
                    $"原版本目录已失效，在应用根目录发现同名候选：{parentCandidate}，请人工确认后更新。",
                    RequiresConfirmation: true,
                    SuggestedPath: parentCandidate);
            }
        }

        // Non-deterministic parent-directory same-filename fallback NEVER auto-commits.
        var exeName = Path.GetFileName(normalized);
        var currentDir = Path.GetDirectoryName(normalized);
        var grandParentDir = currentDir is not null ? Path.GetDirectoryName(currentDir) : null;
        if (!string.IsNullOrEmpty(exeName) && !string.IsNullOrEmpty(grandParentDir))
        {
            var fallback = Path.Combine(grandParentDir, exeName);
            if (_fileExists(fallback))
            {
                return new PathResolutionResult(
                    false,
                    stalePath,
                    false,
                    "parent-fallback-confirm",
                    $"原路径已失效，在父目录发现同名候选：{fallback}。为防误指其他版本/程序，请人工确认后更新。",
                    RequiresConfirmation: true,
                    SuggestedPath: fallback);
            }
        }

        return null;
    }

    private static string? ExtractWindowsAppsVersion(string dir)
    {
        var name = Path.GetFileName(dir.TrimEnd('\\'));
        var firstUnderscore = name.IndexOf('_');
        if (firstUnderscore < 0) return null;
        var secondUnderscore = name.IndexOf('_', firstUnderscore + 1);
        if (secondUnderscore <= firstUnderscore + 1) return null;
        return name[(firstUnderscore + 1)..secondUnderscore];
    }

    private static int[] ParseVersionSegments(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return Array.Empty<int>();

        var segments = new List<int>();
        foreach (var part in text.Split('.', '-', '_'))
        {
            var digits = new string(part.TakeWhile(char.IsDigit).ToArray());
            if (int.TryParse(digits, out var num))
                segments.Add(num);
            else
                break;
        }
        return segments.ToArray();
    }

    private static IEnumerable<string> SafeEnumerateDirectories(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
            return Array.Empty<string>();

        try
        {
            return Directory.EnumerateDirectories(path).ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static IReadOnlyList<string> DefaultAppxInstallLocator(string prefix)
    {
        if (string.IsNullOrWhiteSpace(prefix) || !SafePackagePrefix.IsMatch(prefix))
            return Array.Empty<string>();

        try
        {
            var psExe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            if (!File.Exists(psExe)) psExe = "powershell.exe";

            var psi = new ProcessStartInfo
            {
                FileName = psExe,
                Arguments = $"-NoProfile -NonInteractive -Command \"Get-AppxPackage -Name '{prefix}' -ErrorAction SilentlyContinue | Sort-Object Version -Descending | Select-Object -ExpandProperty InstallLocation\"",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };

            using var proc = System.Diagnostics.Process.Start(psi);
            if (proc is null) return Array.Empty<string>();

            var stdout = proc.StandardOutput.ReadToEnd();
            proc.WaitForExit(3000);
            return stdout.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0)
                .ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}
