namespace AegisDivina.Core.Models;

public enum AppEntryKind
{
    Executable,
    Shortcut,
    Script
}

/// <summary>
/// Represents a managed application, shortcut, or script entry in the launcher.
/// </summary>
public sealed class AppEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public AppEntryKind Kind { get; set; } = AppEntryKind.Executable;
    public string OriginalPath { get; set; } = string.Empty;
    public string? ShortcutPath { get; set; }
    public string ResolvedPath { get; set; } = string.Empty;
    public string? TargetExecutablePath { get; set; }
    public string BaseArguments { get; set; } = string.Empty;
    public string ExtraArguments { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public string DefaultRouteId { get; set; } = RouteNode.DefaultProxyRouteId;
    public string? CompanionScriptPath { get; set; }
    public int CompanionDelayMs { get; set; } = 1200;
    public bool IsChromiumLike { get; set; }
}
