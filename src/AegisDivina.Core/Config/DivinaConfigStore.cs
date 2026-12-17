using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AegisDivina.Core.Models;

namespace AegisDivina.Core.Config;

/// <summary>
/// Atomically loads and saves <see cref="DivinaConfig"/> as UTF-8 (no BOM) JSON without silently falling back broken routes to Direct.
/// </summary>
public sealed class DivinaConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public string FilePath { get; }

    public DivinaConfigStore(string? filePath = null)
    {
        FilePath = string.IsNullOrWhiteSpace(filePath)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AegisDivina", "config.json")
            : Path.GetFullPath(filePath);
    }

    public DivinaConfig Load()
    {
        if (!File.Exists(FilePath))
            return DivinaConfig.CreateDefault();

        var json = File.ReadAllText(FilePath, Utf8NoBom);
        if (string.IsNullOrWhiteSpace(json))
            return DivinaConfig.CreateDefault();

        var parsed = JsonSerializer.Deserialize<DivinaConfig>(json, JsonOptions);
        return Normalize(parsed);
    }

    public void Save(DivinaConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        var normalized = Normalize(config);

        var dir = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tempPath = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(normalized, JsonOptions) + "\n";
        File.WriteAllText(tempPath, json, Utf8NoBom);
        File.Move(tempPath, FilePath, overwrite: true);
    }

    private static DivinaConfig Normalize(DivinaConfig? config)
    {
        if (config is null)
            return DivinaConfig.CreateDefault();

        var extraPorts = (config.ExtraProtectedPorts ?? new List<int>())
            .Where(p => p is >= 1 and <= 65535)
            .Distinct()
            .ToList();

        var extraExes = (config.ExtraProtectedExecutables ?? new List<string>())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Select(s => s.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var normalizedRoutes = new List<RouteNode> { RouteNode.CreateDirect() };
        var seenRouteIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { RouteNode.DirectRouteId };

        if (config.Routes.Count == 0)
        {
            normalizedRoutes.Add(RouteNode.CreateDefaultProxy());
            seenRouteIds.Add(RouteNode.DefaultProxyRouteId);
        }
        else
        {
            foreach (var route in config.Routes)
            {
                if (route is null || route.IsBuiltInDirect ||
                    string.Equals(route.Id, RouteNode.DirectRouteId, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (string.IsNullOrWhiteSpace(route.Id))
                    route.Id = Guid.NewGuid().ToString("N");

                if (!route.Validate(extraPorts).Valid)
                    continue;

                if (seenRouteIds.Add(route.Id))
                    normalizedRoutes.Add(route);
            }
        }

        // Preserve config.DefaultRouteId if valid; otherwise pick first valid proxy route (never silently force Direct).
        var defaultRouteId = seenRouteIds.Contains(config.DefaultRouteId)
            ? config.DefaultRouteId
            : (normalizedRoutes.FirstOrDefault(r => !r.IsBuiltInDirect)?.Id ?? string.Empty);

        var normalizedApps = new List<AppEntry>();
        var seenAppIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in config.Apps)
        {
            if (app is null) continue;
            if (string.IsNullOrWhiteSpace(app.Id))
                app.Id = Guid.NewGuid().ToString("N");
            if (!seenAppIds.Add(app.Id))
                continue;

            // Intentionally DO NOT rewrite app.DefaultRouteId when its referenced route is missing or invalid;
            // the UI marks it as unresolved and refuses launch until the user picks a valid route.
            if (app.CompanionDelayMs < 0)
                app.CompanionDelayMs = 0;

            normalizedApps.Add(app);
        }

        return new DivinaConfig
        {
            Version = config.Version <= 0 ? 1 : config.Version,
            DefaultRouteId = defaultRouteId,
            Theme = string.IsNullOrWhiteSpace(config.Theme) ? "dark" : config.Theme.Trim().ToLowerInvariant(),
            ExtraProtectedPorts = extraPorts,
            ExtraProtectedExecutables = extraExes,
            Routes = normalizedRoutes,
            Apps = normalizedApps
        };
    }
}
