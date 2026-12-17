namespace AegisDivina.Core.Models;

/// <summary>
/// Persisted configuration root for routes, protection lists, theme preference, and managed application entries.
/// </summary>
public sealed class DivinaConfig
{
    public int Version { get; set; } = 1;
    public string DefaultRouteId { get; set; } = RouteNode.DefaultProxyRouteId;
    public string Theme { get; set; } = "dark";
    public List<int> ExtraProtectedPorts { get; set; } = new();
    public List<string> ExtraProtectedExecutables { get; set; } = new();
    public List<RouteNode> Routes { get; set; } = new();
    public List<AppEntry> Apps { get; set; } = new();

    public RouteNode? FindRoute(string? routeId)
    {
        if (string.IsNullOrWhiteSpace(routeId))
            return null;

        return Routes.FirstOrDefault(r => r.Id.Equals(routeId, StringComparison.OrdinalIgnoreCase));
    }

    public static DivinaConfig CreateDefault() => new()
    {
        Version = 1,
        DefaultRouteId = RouteNode.DefaultProxyRouteId,
        Theme = "dark",
        ExtraProtectedPorts = new List<int>(),
        ExtraProtectedExecutables = new List<string>(),
        Routes = new List<RouteNode>
        {
            RouteNode.CreateDirect(),
            RouteNode.CreateDefaultProxy()
        },
        Apps = new List<AppEntry>()
    };
}
