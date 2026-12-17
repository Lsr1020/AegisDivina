using AegisDivina.Core.Models;

namespace AegisDivina.Core.Process;

/// <summary>
/// Builds an isolated per-child environment dictionary without mutating the launcher's own process environment.
/// </summary>
public static class LaunchEnvironmentBuilder
{
    private static readonly string[] ProxyEnvKeys =
    {
        "HTTP_PROXY",
        "HTTPS_PROXY",
        "ALL_PROXY",
        "NO_PROXY"
    };

    public static IDictionary<string, string> Build(
        IDictionary<string, string> baseEnvironment,
        RouteNode route)
    {
        ArgumentNullException.ThrowIfNull(baseEnvironment);
        ArgumentNullException.ThrowIfNull(route);

        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in baseEnvironment)
        {
            env[pair.Key] = pair.Value;
        }

        foreach (var key in ProxyEnvKeys)
        {
            env.Remove(key);
        }

        if (!route.IsBuiltInDirect)
        {
            var uri = route.ToEnvProxyUri()
                ?? throw new InvalidOperationException("代理路由缺少有效的代理地址。");
            env["HTTP_PROXY"] = uri;
            env["HTTPS_PROXY"] = uri;
            env["ALL_PROXY"] = uri;
            env["NO_PROXY"] = BuildNoProxyValue();
        }

        return env;
    }

    private static string BuildNoProxyValue()
    {
        var baseList = "localhost,127.0.0.1,::1,*.local";
        var machine = Environment.MachineName?.Trim();
        if (!string.IsNullOrEmpty(machine) &&
            !machine.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == ','))
        {
            return $"{baseList},{machine}";
        }
        return baseList;
    }

    public static IDictionary<string, string> BuildFromCurrentProcess(RouteNode route)
    {
        var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            if (entry.Key is string key && entry.Value is string val)
                current[key] = val;
        }
        return Build(current, route);
    }
}
