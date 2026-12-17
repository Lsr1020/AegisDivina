using System.Text.RegularExpressions;
using AegisDivina.Core.Security;

namespace AegisDivina.Core.Paths;

/// <summary>
/// Scans .bat / .cmd wrapper scripts to discover the primary .exe target they launch,
/// excluding shared runtimes/shells and system utilities.
/// </summary>
public static class ScriptTargetDetector
{
    private const int MaxScriptBytes = 65536;

    private static readonly Regex QuotedExePattern = new(
        "\"([^\"\\r\\n]+\\.exe)\"",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex UnquotedExePattern = new(
        @"(?<![A-Za-z0-9_])((?:[A-Za-z]:\\|%[A-Za-z0-9_~()]+%\\?)[^\s""'<>|\r\n]+\.exe)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> IgnoredHelperExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "where.exe",
        "taskkill.exe",
        "tasklist.exe",
        "cscript.exe",
        "wscript.exe",
        "forfiles.exe",
        "findstr.exe",
        "reg.exe",
        "sc.exe",
        "net.exe",
        "timeout.exe",
        "choice.exe"
    };

    public static string? TryDetectRealExecutable(
        string? scriptPath,
        Func<string, bool>? fileExists = null,
        IReadOnlyCollection<string>? extraProtectedExecutables = null,
        Func<string, string>? fileReader = null)
    {
        if (string.IsNullOrWhiteSpace(scriptPath))
            return null;

        var exists = fileExists ?? File.Exists;
        if (!exists(scriptPath))
            return null;

        var ext = Path.GetExtension(scriptPath);
        if (!ext.Equals(".bat", StringComparison.OrdinalIgnoreCase) &&
            !ext.Equals(".cmd", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string content;
        try
        {
            if (fileReader is not null)
            {
                content = fileReader(scriptPath);
            }
            else
            {
                var info = new FileInfo(scriptPath);
                if (info.Length > MaxScriptBytes)
                {
                    using var sr = new StreamReader(scriptPath);
                    var buf = new char[MaxScriptBytes];
                    var read = sr.Read(buf, 0, buf.Length);
                    content = new string(buf, 0, read);
                }
                else
                {
                    content = File.ReadAllText(scriptPath);
                }
            }
        }
        catch
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(content))
            return null;

        var scriptDir = Path.GetDirectoryName(scriptPath) ?? string.Empty;
        var candidates = new List<string>();

        CollectMatches(QuotedExePattern.Matches(content), scriptDir, candidates);
        CollectMatches(UnquotedExePattern.Matches(content), scriptDir, candidates);

        foreach (var candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (candidate.Contains('%') || candidate.IndexOfAny(new[] { '*', '?' }) >= 0)
                continue;

            var fileName = Path.GetFileName(candidate);
            if (string.IsNullOrEmpty(fileName) || IgnoredHelperExes.Contains(fileName))
                continue;

            if (ProtectedTargetGuard.IsSharedShellOrRuntime(candidate) ||
                ProtectedTargetGuard.IsCriticalSystemProcess(fileName))
                continue;

            if (!ProtectedTargetGuard.ValidateAppPath(candidate, extraProtectedExecutables).Allowed)
                continue;

            if (exists(candidate))
                return candidate;
        }

        return null;
    }

    private static void CollectMatches(MatchCollection matches, string scriptDir, List<string> candidates)
    {
        foreach (Match match in matches)
        {
            if (!match.Success || match.Groups.Count < 2)
                continue;

            var raw = match.Groups[1].Value.Trim();
            if (string.IsNullOrEmpty(raw))
                continue;

            // Strip batch `set "VAR=path\to\app.exe"` assignment prefix when present.
            var eqIdx = raw.IndexOf('=');
            if (eqIdx > 0 && !raw[..eqIdx].Any(c => c is '\\' or '/' or ':' || char.IsWhiteSpace(c)))
            {
                raw = raw[(eqIdx + 1)..].Trim().Trim('"');
                if (string.IsNullOrEmpty(raw))
                    continue;
            }

            var expanded = ExpandBatchTokens(raw, scriptDir);
            if (!string.IsNullOrEmpty(expanded))
                candidates.Add(expanded);
        }
    }

    private static string ExpandBatchTokens(string raw, string scriptDir)
    {
        var value = raw.Replace('/', '\\');
        if (!string.IsNullOrEmpty(scriptDir))
        {
            var dirWithSlash = scriptDir.EndsWith('\\') ? scriptDir : scriptDir + "\\";
            value = value.Replace("%~dp0\\", dirWithSlash, StringComparison.OrdinalIgnoreCase);
            value = value.Replace("%~dp0", dirWithSlash, StringComparison.OrdinalIgnoreCase);
        }

        value = Environment.ExpandEnvironmentVariables(value);
        try
        {
            if (Path.IsPathFullyQualified(value))
                return Path.GetFullPath(value);
        }
        catch
        {
            // Ignore malformed path fragments inside scripts.
        }
        return value;
    }
}
