using System.Net;
using System.Net.Sockets;
using AegisDivina.Core.Security;

namespace AegisDivina.Core.Models;

/// <summary>
/// Represents a selectable egress route: either the built-in Direct mode or a local/custom VPN proxy port.
/// </summary>
public sealed class RouteNode
{
    public const string DirectRouteId = "direct";
    public const string DefaultProxyRouteId = "clash-verge-7897";

    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Scheme { get; set; } = "http";
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 7897;
    public bool IsBuiltInDirect { get; set; }

    public static RouteNode CreateDirect() => new()
    {
        Id = DirectRouteId,
        Name = "直连 (Direct)",
        Scheme = "direct",
        Host = string.Empty,
        Port = 0,
        IsBuiltInDirect = true
    };

    public static RouteNode CreateDefaultProxy() => new()
    {
        Id = DefaultProxyRouteId,
        Name = "Clash Verge (127.0.0.1:7897)",
        Scheme = "http",
        Host = "127.0.0.1",
        Port = 7897,
        IsBuiltInDirect = false
    };

    public RouteNode Clone() => new()
    {
        Id = Id,
        Name = Name,
        Scheme = Scheme,
        Host = Host,
        Port = Port,
        IsBuiltInDirect = IsBuiltInDirect
    };

    public string? ToProxyUri() => ToEnvProxyUri();

    public string? ToEnvProxyUri()
    {
        if (IsBuiltInDirect)
            return null;

        var scheme = string.IsNullOrWhiteSpace(Scheme) ? "http" : Scheme.Trim().ToLowerInvariant();
        var host = FormatHost(Host);
        return $"{scheme}://{host}:{Port}";
    }

    public string? ToChromiumProxyUri()
    {
        if (IsBuiltInDirect)
            return null;

        var scheme = string.IsNullOrWhiteSpace(Scheme) ? "http" : Scheme.Trim().ToLowerInvariant();
        if (scheme == "socks5h")
            scheme = "socks5";

        var host = FormatHost(Host);
        return $"{scheme}://{host}:{Port}";
    }

    public (bool Valid, string Reason) Validate(IReadOnlyCollection<int>? extraProtectedPorts = null)
    {
        if (IsBuiltInDirect)
        {
            return string.Equals(Id, DirectRouteId, StringComparison.OrdinalIgnoreCase)
                ? (true, string.Empty)
                : (false, "仅允许内置直连路由使用 IsBuiltInDirect 标志。");
        }

        if (string.IsNullOrWhiteSpace(Id))
            return (false, "路由 Id 不能为空。");
        if (string.IsNullOrWhiteSpace(Name))
            return (false, "路由名称不能为空。");

        var scheme = Scheme.Trim().ToLowerInvariant();
        if (scheme is not ("http" or "socks5h" or "socks5"))
            return (false, "代理协议仅支持 http、socks5h 或 socks5。");

        var host = Host.Trim();
        if (string.IsNullOrEmpty(host))
            return (false, "代理主机地址不能为空。");
        if (host.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '/' or '?' or '#' or '@'))
            return (false, "代理主机地址包含非法字符。");

        if (Port is < 1 or > 65535)
            return (false, "代理端口必须在 1 到 65535 之间。");

        var guard = ProtectedTargetGuard.ValidateRoutePort(Port, extraProtectedPorts);
        if (!guard.Allowed)
            return (false, guard.Reason);

        return (true, string.Empty);
    }

    private static string FormatHost(string rawHost)
    {
        var host = rawHost.Trim();
        if (IPAddress.TryParse(host, out var ip) && ip.AddressFamily == AddressFamily.InterNetworkV6 && !host.StartsWith('['))
            host = $"[{host}]";
        return host;
    }
}
