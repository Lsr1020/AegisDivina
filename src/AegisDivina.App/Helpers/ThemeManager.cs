using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace AegisDivina.App.Helpers;

/// <summary>
/// Dynamically switches Application resources between dark (暗夜系), light (明亮系), and soft (护眼系) themes.
/// </summary>
internal static class ThemeManager
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeLegacy = 19;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public const string DarkTheme = "dark";
    public const string LightTheme = "light";
    public const string SoftTheme = "soft";

    public static string CurrentTheme { get; private set; } = DarkTheme;

    private static readonly IReadOnlyDictionary<string, string> DarkPalette = new Dictionary<string, string>
    {
        ["BgWindowBrush"] = "#0E1117",
        ["BgSurfaceBrush"] = "#161B26",
        ["BgCardBrush"] = "#1B2230",
        ["BgInputBrush"] = "#10151E",
        ["BgIconWellBrush"] = "#111622",
        ["BgDropZoneBrush"] = "#121A28",
        ["BgDropZoneHoverBrush"] = "#16243D",
        ["BorderDropZoneBrush"] = "#334155",
        ["BgNoticeBrush"] = "#141C2B",
        ["BorderNoticeBrush"] = "#25344E",
        ["TextNoticeBrush"] = "#93C5FD",
        ["BgWarnBannerBrush"] = "#2A2011",
        ["BorderWarnBannerBrush"] = "#92400E",
        ["TextWarnBannerBrush"] = "#FCD34D",
        ["BorderSubtleBrush"] = "#273043",
        ["TextPrimaryBrush"] = "#E6EDF3",
        ["TextMutedBrush"] = "#8B949E",
        ["GhostBgBrush"] = "#1E2534",
        ["GhostFgBrush"] = "#E6EDF3",
        ["DirectBgBrush"] = "#0E3B2E",
        ["DirectBorderBrush"] = "#10B981",
        ["DirectFgBrush"] = "#6EE7B7",
        ["DangerOutlineBgBrush"] = "#32181E",
        ["DangerOutlineBorderBrush"] = "#7F1D1D",
        ["DangerOutlineFgBrush"] = "#FCA5A5",
        ["ComboHoverBgBrush"] = "#2A3650",
        ["ComboSelectedBgBrush"] = "#1E3A5F",
        ["BadgeNeutralBgBrush"] = "#1F2937",
        ["BadgeNeutralFgBrush"] = "#CBD5E1",
        ["BadgeBlueBgBrush"] = "#172554",
        ["BadgeBlueFgBrush"] = "#93C5FD",
        ["BadgePurpleBgBrush"] = "#2E1065",
        ["BadgePurpleFgBrush"] = "#DDD6FE",
        ["BadgeGreenBgBrush"] = "#133A2C",
        ["BadgeGreenBorderBrush"] = "#10B981",
        ["BadgeGreenFgBrush"] = "#6EE7B7",
        ["BadgeIdleBgBrush"] = "#1E293B",
        ["BadgeIdleBorderBrush"] = "#334155",
        ["BadgeIdleFgBrush"] = "#94A3B8",
        ["AccentBlueBrush"] = "#3B82F6",
        ["AccentEmeraldBrush"] = "#10B981",
        ["AccentCrimsonBrush"] = "#EF4444",
        ["AccentAmberBrush"] = "#F59E0B",
        ["PrimaryBtnBgBrush"] = "#3B82F6",
        ["PrimaryBtnBorderBrush"] = "#3B82F6",
        ["PrimaryBtnFgBrush"] = "#FFFFFF",
        ["DangerBtnBgBrush"] = "#EF4444",
        ["DangerBtnBorderBrush"] = "#EF4444",
        ["DangerBtnFgBrush"] = "#FFFFFF"
    };

    private static readonly IReadOnlyDictionary<string, string> LightPalette = new Dictionary<string, string>
    {
        ["BgWindowBrush"] = "#F3F5F9",
        ["BgSurfaceBrush"] = "#FFFFFF",
        ["BgCardBrush"] = "#F8FAFC",
        ["BgInputBrush"] = "#FFFFFF",
        ["BgIconWellBrush"] = "#EDF2F7",
        ["BgDropZoneBrush"] = "#EFF6FF",
        ["BgDropZoneHoverBrush"] = "#DBEAFE",
        ["BorderDropZoneBrush"] = "#93C5FD",
        ["BgNoticeBrush"] = "#EFF6FF",
        ["BorderNoticeBrush"] = "#BFDBFE",
        ["TextNoticeBrush"] = "#1D4ED8",
        ["BgWarnBannerBrush"] = "#FFFBEB",
        ["BorderWarnBannerBrush"] = "#F59E0B",
        ["TextWarnBannerBrush"] = "#92400E",
        ["BorderSubtleBrush"] = "#CBD5E1",
        ["TextPrimaryBrush"] = "#0F172A",
        ["TextMutedBrush"] = "#475569",
        ["GhostBgBrush"] = "#E2E8F0",
        ["GhostFgBrush"] = "#1E293B",
        ["DirectBgBrush"] = "#ECFDF5",
        ["DirectBorderBrush"] = "#10B981",
        ["DirectFgBrush"] = "#047857",
        ["DangerOutlineBgBrush"] = "#FEF2F2",
        ["DangerOutlineBorderBrush"] = "#FCA5A5",
        ["DangerOutlineFgBrush"] = "#B91C1C",
        ["ComboHoverBgBrush"] = "#E2E8F0",
        ["ComboSelectedBgBrush"] = "#DBEAFE",
        ["BadgeNeutralBgBrush"] = "#E2E8F0",
        ["BadgeNeutralFgBrush"] = "#334155",
        ["BadgeBlueBgBrush"] = "#DBEAFE",
        ["BadgeBlueFgBrush"] = "#1D4ED8",
        ["BadgePurpleBgBrush"] = "#EDE9FE",
        ["BadgePurpleFgBrush"] = "#6D28D9",
        ["BadgeGreenBgBrush"] = "#DCFCE7",
        ["BadgeGreenBorderBrush"] = "#16A34A",
        ["BadgeGreenFgBrush"] = "#15803D",
        ["BadgeIdleBgBrush"] = "#F1F5F9",
        ["BadgeIdleBorderBrush"] = "#CBD5E1",
        ["BadgeIdleFgBrush"] = "#475569",
        ["AccentBlueBrush"] = "#60A5FA",
        ["AccentEmeraldBrush"] = "#059669",
        ["AccentCrimsonBrush"] = "#DC2626",
        ["AccentAmberBrush"] = "#D97706",
        ["PrimaryBtnBgBrush"] = "#D6E7FD",
        ["PrimaryBtnBorderBrush"] = "#7CB0F5",
        ["PrimaryBtnFgBrush"] = "#1E40AF",
        ["DangerBtnBgBrush"] = "#D94848",
        ["DangerBtnBorderBrush"] = "#C83C3C",
        ["DangerBtnFgBrush"] = "#FFFFFF"
    };

    private static readonly IReadOnlyDictionary<string, string> SoftPalette = new Dictionary<string, string>
    {
        ["BgWindowBrush"] = "#E7EFE9",
        ["BgSurfaceBrush"] = "#F3F8F4",
        ["BgCardBrush"] = "#FAFDFB",
        ["BgInputBrush"] = "#FFFFFF",
        ["BgIconWellBrush"] = "#E9F2EC",
        ["BgDropZoneBrush"] = "#E3EFE7",
        ["BgDropZoneHoverBrush"] = "#D2E6DA",
        ["BorderDropZoneBrush"] = "#95B9A3",
        ["BgNoticeBrush"] = "#E1EEE6",
        ["BorderNoticeBrush"] = "#B3D0BE",
        ["TextNoticeBrush"] = "#1B5E42",
        ["BgWarnBannerBrush"] = "#FDF6E3",
        ["BorderWarnBannerBrush"] = "#D97706",
        ["TextWarnBannerBrush"] = "#92400E",
        ["BorderSubtleBrush"] = "#C3D4C8",
        ["TextPrimaryBrush"] = "#1D2C23",
        ["TextMutedBrush"] = "#4C6455",
        ["GhostBgBrush"] = "#DCE8E0",
        ["GhostFgBrush"] = "#1D2C23",
        ["DirectBgBrush"] = "#DDF2E7",
        ["DirectBorderBrush"] = "#059669",
        ["DirectFgBrush"] = "#065F46",
        ["DangerOutlineBgBrush"] = "#FCEFEF",
        ["DangerOutlineBorderBrush"] = "#E5A5A5",
        ["DangerOutlineFgBrush"] = "#B91C1C",
        ["ComboHoverBgBrush"] = "#DCE8E0",
        ["ComboSelectedBgBrush"] = "#CBE2D3",
        ["BadgeNeutralBgBrush"] = "#DCE8E0",
        ["BadgeNeutralFgBrush"] = "#2E4738",
        ["BadgeBlueBgBrush"] = "#DCEAEF",
        ["BadgeBlueFgBrush"] = "#235268",
        ["BadgePurpleBgBrush"] = "#ECE6F6",
        ["BadgePurpleFgBrush"] = "#5B21B6",
        ["BadgeGreenBgBrush"] = "#D7EFE0",
        ["BadgeGreenBorderBrush"] = "#15803D",
        ["BadgeGreenFgBrush"] = "#14532D",
        ["BadgeIdleBgBrush"] = "#E3EDE6",
        ["BadgeIdleBorderBrush"] = "#B8CBBF",
        ["BadgeIdleFgBrush"] = "#475E50",
        ["AccentBlueBrush"] = "#5E93A6",
        ["AccentEmeraldBrush"] = "#059669",
        ["AccentCrimsonBrush"] = "#DC2626",
        ["AccentAmberBrush"] = "#D97706",
        ["PrimaryBtnBgBrush"] = "#D4E7EC",
        ["PrimaryBtnBorderBrush"] = "#7FAAB8",
        ["PrimaryBtnFgBrush"] = "#1D4B5E",
        ["DangerBtnBgBrush"] = "#C85050",
        ["DangerBtnBorderBrush"] = "#B54343",
        ["DangerBtnFgBrush"] = "#FFFFFF"
    };

    public static string NormalizeTheme(string? themeName)
    {
        return themeName?.Trim().ToLowerInvariant() switch
        {
            LightTheme => LightTheme,
            SoftTheme => SoftTheme,
            _ => DarkTheme
        };
    }

    public static string Apply(string? themeName)
    {
        var normalized = NormalizeTheme(themeName);
        var palette = normalized switch
        {
            LightTheme => LightPalette,
            SoftTheme => SoftPalette,
            _ => DarkPalette
        };

        var resources = Application.Current?.Resources;
        if (resources is null)
            return normalized;

        foreach (var (key, hex) in palette)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            resources[key] = brush;
        }

        CurrentTheme = normalized;

        if (Application.Current is not null)
        {
            foreach (var window in Application.Current.Windows.OfType<Window>())
            {
                ApplyWindowTitleBar(window, normalized);
            }
        }

        return normalized;
    }

    public static void ApplyWindowTitleBar(Window window, string? themeName = null)
    {
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
                return;

            var useDark = NormalizeTheme(themeName ?? CurrentTheme) == DarkTheme ? 1 : 0;
            var hr = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref useDark, sizeof(int));
            if (hr != 0)
            {
                _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeLegacy, ref useDark, sizeof(int));
            }
        }
        catch
        {
            // Older Windows builds or off-screen smoke checks may not support immersive dark mode.
        }
    }
}
