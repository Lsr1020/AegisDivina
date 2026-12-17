using System.Diagnostics;
using System.Net.Sockets;
using AegisDivina.Core.Models;
using AegisDivina.Core.Security;

namespace AegisDivina.Core.Network;

public sealed record PortProbeResult(bool Reachable, long ElapsedMs, string Message);

/// <summary>
/// Performs short-timeout read-only TCP probes on proxy ports before launching applications.
/// Refuses reserved ports unconditionally without opening any socket.
/// </summary>
public static class ProxyPortProber
{
    public static async Task<PortProbeResult> ProbeAsync(
        RouteNode route,
        int timeoutMs = 800,
        IReadOnlyCollection<int>? extraProtectedPorts = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(route);

        if (route.IsBuiltInDirect)
            return new PortProbeResult(true, 0, "直连模式无需探测代理端口。");

        var guard = ProtectedTargetGuard.ValidateRoutePort(route.Port, extraProtectedPorts);
        if (!guard.Allowed)
            return new PortProbeResult(false, 0, guard.Reason);

        var sw = Stopwatch.StartNew();
        using var client = new TcpClient();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(Math.Clamp(timeoutMs, 150, 10000));

        try
        {
            await client.ConnectAsync(route.Host.Trim(), route.Port, cts.Token).ConfigureAwait(false);
            sw.Stop();
            return new PortProbeResult(true, sw.ElapsedMilliseconds, $"端口 {route.Host}:{route.Port} 已连通（{sw.ElapsedMilliseconds} ms）。");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            sw.Stop();
            return new PortProbeResult(false, sw.ElapsedMilliseconds, $"代理端口 {route.Host}:{route.Port} 连接超时（>{timeoutMs} ms），已中止启动且未回退直连。");
        }
        catch (SocketException ex)
        {
            sw.Stop();
            return new PortProbeResult(false, sw.ElapsedMilliseconds, $"代理端口 {route.Host}:{route.Port} 未监听或不可达（{ex.SocketErrorCode}），请先开启对应代理节点。已中止启动且未回退直连。");
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new PortProbeResult(false, sw.ElapsedMilliseconds, $"探测代理端口 {route.Host}:{route.Port} 失败：{ex.Message}");
        }
    }
}
