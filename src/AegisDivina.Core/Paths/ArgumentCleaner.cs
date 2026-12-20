using System.Text;
using System.Text.RegularExpressions;
using AegisDivina.Core.Models;

namespace AegisDivina.Core.Paths;

public sealed record ArgStripResult(
    bool Success,
    IReadOnlyList<string> Tokens,
    string JoinedArgs,
    string? Error = null);

/// <summary>
/// Parses Windows command-line arguments, strips conflicting proxy flags safely without swallowing
/// subsequent switches, validates batch script argument safety, and builds Chromium proxy switches.
/// </summary>
public static class ArgumentCleaner
{
    private static readonly string[] ValueProxySwitches =
    {
        "proxy-server",
        "proxy-pac-url",
        "proxy-bypass-list"
    };

    private static readonly string[] FlagProxySwitches =
    {
        "no-proxy-server",
        "proxy-auto-detect"
    };

    private static readonly Regex SafeScriptTokenPattern = new(
        @"^[A-Za-z0-9._:=\\/+\-]+$",
        RegexOptions.CultureInvariant);

    public static IReadOnlyList<string> Tokenize(string? commandLine)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine))
            return result;

        var current = new StringBuilder();
        var inToken = false;
        var inQuotes = false;
        var i = 0;

        while (i < commandLine.Length)
        {
            var c = commandLine[i];
            if (!inToken && char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            inToken = true;

            if (c == '\\')
            {
                var slashCount = 0;
                while (i < commandLine.Length && commandLine[i] == '\\')
                {
                    slashCount++;
                    i++;
                }

                if (i < commandLine.Length && commandLine[i] == '"')
                {
                    current.Append('\\', slashCount / 2);
                    if (slashCount % 2 == 0)
                    {
                        inQuotes = !inQuotes;
                    }
                    else
                    {
                        current.Append('"');
                    }
                    i++;
                }
                else
                {
                    current.Append('\\', slashCount);
                }
                continue;
            }

            if (c == '"')
            {
                if (inQuotes && i + 1 < commandLine.Length && commandLine[i + 1] == '"')
                {
                    current.Append('"');
                    i += 2;
                }
                else
                {
                    inQuotes = !inQuotes;
                    i++;
                }
                continue;
            }

            if (!inQuotes && char.IsWhiteSpace(c))
            {
                result.Add(current.ToString());
                current.Clear();
                inToken = false;
                i++;
                continue;
            }

            current.Append(c);
            i++;
        }

        if (inToken)
            result.Add(current.ToString());

        return result;
    }

    public static string QuoteToken(string token)
    {
        if (token.Length == 0)
            return "\"\"";

        if (!token.Any(c => char.IsWhiteSpace(c) || c == '"'))
            return token;

        var eqIdx = token.IndexOf('=');
        if (eqIdx > 0 && !token[..eqIdx].Any(c => char.IsWhiteSpace(c) || c == '"'))
        {
            var key = token[..eqIdx];
            var val = token[(eqIdx + 1)..];
            return $"{key}={QuoteRaw(val)}";
        }

        return QuoteRaw(token);
    }

    public static ArgStripResult TryStripProxyArgs(string? rawArgs)
    {
        var tokens = Tokenize(rawArgs);
        if (tokens.Count == 0)
            return new ArgStripResult(true, Array.Empty<string>(), string.Empty);

        var keptTokens = new List<string>(tokens.Count);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (IsSwitchMatch(token, ValueProxySwitches, out var hasInlineValue))
            {
                if (!hasInlineValue)
                {
                    if (i + 1 >= tokens.Count)
                    {
                        return new ArgStripResult(
                            false,
                            Array.Empty<string>(),
                            string.Empty,
                            $"代理参数 {token} 缺少取值，请检查参数配置。");
                    }

                    var next = tokens[i + 1];
                    if (next.StartsWith('-') || next.StartsWith('/'))
                    {
                        return new ArgStripResult(
                            false,
                            Array.Empty<string>(),
                            string.Empty,
                            $"代理参数 {token} 缺少取值（其后紧跟独立开关 {next}），已中止以防止误删参数。");
                    }

                    i++;
                }
                continue;
            }

            if (IsSwitchMatch(token, FlagProxySwitches, out _))
                continue;

            keptTokens.Add(token);
        }

        var joined = string.Join(' ', keptTokens.Select(QuoteToken));
        return new ArgStripResult(true, keptTokens, joined);
    }

    public static string StripProxyArgs(string? rawArgs)
    {
        var result = TryStripProxyArgs(rawArgs);
        if (!result.Success)
            throw new FormatException(result.Error ?? "参数格式无效。");
        return result.JoinedArgs;
    }

    public static (bool Valid, string Reason) ValidateScriptArguments(IReadOnlyList<string> tokens)
    {
        foreach (var token in tokens)
        {
            if (string.IsNullOrWhiteSpace(token) || !SafeScriptTokenPattern.IsMatch(token))
            {
                return (false, $"批处理脚本参数包含不受支持或潜在 cmd.exe 元字符：{token}");
            }
        }
        return (true, string.Empty);
    }

    public static string? TryExtractUserDataDir(string? rawArgs)
    {
        var tokens = Tokenize(rawArgs);
        string? lastMatch = null;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var stripped = StripSwitchPrefix(token);
            if (stripped is null) continue;

            if (stripped.StartsWith("user-data-dir=", StringComparison.OrdinalIgnoreCase))
            {
                lastMatch = NormalizeDir(stripped["user-data-dir=".Length..]);
                continue;
            }

            if (stripped.Equals("user-data-dir", StringComparison.OrdinalIgnoreCase) && i + 1 < tokens.Count)
            {
                lastMatch = NormalizeDir(tokens[i + 1]);
                i++;
            }
        }

        return lastMatch;
    }

    public static IReadOnlyList<string> RemoveUserDataDirTokens(IReadOnlyList<string> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var result = new List<string>(tokens.Count);
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            var stripped = StripSwitchPrefix(token);
            if (stripped is not null)
            {
                if (stripped.StartsWith("user-data-dir=", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (stripped.Equals("user-data-dir", StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 < tokens.Count && !tokens[i + 1].StartsWith('-') && !tokens[i + 1].StartsWith('/'))
                        i++;
                    continue;
                }
            }

            result.Add(token);
        }

        return result;
    }

    public static string ReplaceOrAppendUserDataDir(
        string? rawArgs,
        string profileDir,
        bool includeBrowserHygieneFlags = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileDir);

        var strip = TryStripProxyArgs(rawArgs);
        var baseTokens = strip.Success ? strip.Tokens : Tokenize(rawArgs);
        var cleaned = RemoveUserDataDirTokens(baseTokens);

        var normalizedProfile = NormalizeDir(profileDir) ?? profileDir.Trim().Trim('"');
        var result = new List<string>(cleaned.Count + 4)
        {
            $"--user-data-dir={normalizedProfile}"
        };
        result.AddRange(cleaned);

        if (includeBrowserHygieneFlags)
        {
            var hygieneFlags = new[]
            {
                "--no-first-run",
                "--no-default-browser-check",
                "--disable-background-mode"
            };
            foreach (var flag in hygieneFlags)
            {
                if (!result.Any(t => t.Equals(flag, StringComparison.OrdinalIgnoreCase)))
                    result.Add(flag);
            }
        }

        return string.Join(' ', result.Select(QuoteToken));
    }

    public static string BuildIsolatedProfilePath(
        string? appName,
        string? resolvedPath,
        RouteNode? route,
        IEnumerable<string>? existingProfileDirs = null,
        string? profilesRoot = null)
    {
        var root = string.IsNullOrWhiteSpace(profilesRoot)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AegisDivina", "Profiles")
            : Path.GetFullPath(profilesRoot);

        var stem = ResolveProfileStem(appName, resolvedPath);
        var suffix = route is null
            ? "Isolated"
            : (route.IsBuiltInDirect ? "Direct" : (route.Port > 0 ? route.Port.ToString() : "Proxy"));

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (existingProfileDirs is not null)
        {
            foreach (var dir in existingProfileDirs)
            {
                var norm = NormalizeDir(dir);
                if (!string.IsNullOrEmpty(norm))
                    existing.Add(norm);
            }
        }

        var baseCandidate = Path.Combine(root, $"{stem}-{suffix}");
        var candidateNorm = NormalizeDir(baseCandidate) ?? baseCandidate;
        if (!existing.Contains(candidateNorm))
            return baseCandidate;

        for (var idx = 2; idx < 1000; idx++)
        {
            var next = Path.Combine(root, $"{stem}-{suffix}-{idx}");
            var nextNorm = NormalizeDir(next) ?? next;
            if (!existing.Contains(nextNorm))
                return next;
        }

        return Path.Combine(root, $"{stem}-{suffix}-{Guid.NewGuid():N}");
    }

    private static string ResolveProfileStem(string? appName, string? resolvedPath)
    {
        var exeStem = string.IsNullOrWhiteSpace(resolvedPath)
            ? string.Empty
            : Path.GetFileNameWithoutExtension(resolvedPath.Trim().Trim('"'));

        var known = exeStem.ToLowerInvariant() switch
        {
            "msedge" => "Edge",
            "chrome" => "Chrome",
            "brave" => "Brave",
            "vivaldi" => "Vivaldi",
            "opera" => "Opera",
            "arc" => "Arc",
            _ => string.Empty
        };
        if (!string.IsNullOrEmpty(known))
            return known;

        static string Sanitize(string value)
        {
            var sb = new StringBuilder(value.Length);
            foreach (var c in value)
            {
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c is '_' or '-')
                    sb.Append(c);
            }
            return sb.ToString().Trim('-', '_');
        }

        var cleanExe = Sanitize(exeStem);
        if (!string.IsNullOrEmpty(cleanExe))
            return cleanExe;

        var cleanName = Sanitize(appName ?? string.Empty);
        return string.IsNullOrEmpty(cleanName) ? "App" : cleanName;
    }

    public static string BuildChromiumProxyArgs(RouteNode route)
    {
        ArgumentNullException.ThrowIfNull(route);
        return route.IsBuiltInDirect
            ? "--no-proxy-server"
            : $"--proxy-server={route.ToChromiumProxyUri()}";
    }

    public static string CombineArguments(params string?[] parts)
        => string.Join(' ', parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));

    private static string QuoteRaw(string value)
    {
        var sb = new StringBuilder(value.Length + 4);
        sb.Append('"');
        var slashCount = 0;
        foreach (var c in value)
        {
            if (c == '\\')
            {
                slashCount++;
            }
            else if (c == '"')
            {
                sb.Append('\\', slashCount * 2 + 1);
                sb.Append('"');
                slashCount = 0;
            }
            else
            {
                sb.Append('\\', slashCount);
                sb.Append(c);
                slashCount = 0;
            }
        }
        sb.Append('\\', slashCount * 2);
        sb.Append('"');
        return sb.ToString();
    }

    private static bool IsSwitchMatch(string token, string[] names, out bool hasInlineValue)
    {
        hasInlineValue = false;
        var stripped = StripSwitchPrefix(token);
        if (stripped is null) return false;

        var eqIdx = stripped.IndexOf('=');
        var switchName = eqIdx >= 0 ? stripped[..eqIdx] : stripped;
        hasInlineValue = eqIdx >= 0;

        return names.Any(n => switchName.Equals(n, StringComparison.OrdinalIgnoreCase));
    }

    private static string? StripSwitchPrefix(string token)
    {
        if (token.StartsWith("--", StringComparison.Ordinal))
            return token[2..];
        if (token.StartsWith('-') || token.StartsWith('/'))
            return token[1..];
        return null;
    }

    private static string? NormalizeDir(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return null;

        var cleaned = path.Trim().Trim('"').Replace('/', '\\');
        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(cleaned));
        }
        catch
        {
            return cleaned.TrimEnd('\\');
        }
    }
}
