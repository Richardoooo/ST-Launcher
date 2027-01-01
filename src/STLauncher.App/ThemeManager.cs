using System.Windows;
using System.Windows.Media;
using Color = System.Windows.Media.Color;

namespace STLauncher.App;

public static class ThemeManager
{
    public const string ThemeSlate = "slate";       // A: 浅色工业纸灰 (30% 隐性终末地)
    public const string ThemeGraphite = "graphite"; // C: 暗色碳钢高对比 (30% 隐性终末地)

    public static string CurrentTheme { get; private set; } = ThemeGraphite;

    public static void Apply(string themeId)
    {
        CurrentTheme = string.Equals(themeId, ThemeSlate, StringComparison.OrdinalIgnoreCase)
            ? ThemeSlate
            : ThemeGraphite;

        var res = System.Windows.Application.Current.Resources;
        if (CurrentTheme == ThemeSlate)
        {
            SetBrush(res, "BgRootBrush", "#F4F5F3");
            SetBrush(res, "BgTitleBrush", "#ECEDEA");
            SetBrush(res, "BgSidebarBrush", "#E8EAE7");
            SetBrush(res, "BgPanelBrush", "#F4F5F3");
            SetBrush(res, "BgCardBrush", "#ECEEEB");
            SetBrush(res, "BgHoverBrush", "#DFE2DD");
            SetBrush(res, "BgInputBrush", "#FFFFFF");
            SetBrush(res, "BgPopupBrush", "#FFFFFF");

            SetBrush(res, "BorderBrushSubtle", "#C6CBC6");
            SetBrush(res, "BorderBrushStrong", "#141619");

            SetBrush(res, "TextPrimaryBrush", "#101215");
            SetBrush(res, "TextSubBrush", "#3A3F47");
            SetBrush(res, "TextMutedBrush", "#5F6670");

            SetBrush(res, "AccentBrush", "#BAC600");
            SetBrush(res, "AccentBrightBrush", "#D6E400");
            SetBrush(res, "AccentSoftBrush", "#28D6E400");
            SetBrush(res, "CtaBgBrush", "#141619");
            SetBrush(res, "CtaFgBrush", "#F4F5F3");
            SetBrush(res, "StatusOnBrush", "#15803D");
            SetBrush(res, "StatusOffBrush", "#90969E");
            SetBrush(res, "DangerBrush", "#C8283C");
            SetBrush(res, "DangerSoftBrush", "#1FC8283C");
            SetBrush(res, "WarnBrush", "#B45309");
            SetBrush(res, "WarnSoftBrush", "#22B45309");

            SetBrush(res, "ToggleOnTrackBrush", "#141619");
            SetBrush(res, "ToggleOnThumbBrush", "#D8E600");
            SetBrush(res, "ToggleOffTrackBrush", "#D8DBD6");
            SetBrush(res, "ToggleOffThumbBrush", "#6B7078");

            SetBrush(res, "GridDotBrush", "#1A141619");
            SetBrush(res, "ScrollThumbBrush", "#B7BCB6");
            SetBrush(res, "IndexChipBgBrush", "#DDE0DB");
            SetBrush(res, "TermBgBrush", "#0D1014");
            SetBrush(res, "TermBorderBrush", "#262B34");
        }
        else
        {
            // C: Graphite Signal（加强文字对比度，清晰锋利不发灰）
            SetBrush(res, "BgRootBrush", "#0D0F12");
            SetBrush(res, "BgTitleBrush", "#0A0C0F");
            SetBrush(res, "BgSidebarBrush", "#0A0C0F");
            SetBrush(res, "BgPanelBrush", "#111419");
            SetBrush(res, "BgCardBrush", "#151920");
            SetBrush(res, "BgHoverBrush", "#1D232D");
            SetBrush(res, "BgInputBrush", "#0B0D11");
            SetBrush(res, "BgPopupBrush", "#161B22");

            SetBrush(res, "BorderBrushSubtle", "#282E38");
            SetBrush(res, "BorderBrushStrong", "#465062");

            // 高对比清晰字体层级
            SetBrush(res, "TextPrimaryBrush", "#F6F7F9");
            SetBrush(res, "TextSubBrush", "#C2CAD6");
            SetBrush(res, "TextMutedBrush", "#8994A6");

            SetBrush(res, "AccentBrush", "#D2E01D");
            SetBrush(res, "AccentBrightBrush", "#E1F033");
            SetBrush(res, "AccentSoftBrush", "#22D8E628");
            SetBrush(res, "CtaBgBrush", "#F6F7F9");
            SetBrush(res, "CtaFgBrush", "#0A0C0F");
            SetBrush(res, "StatusOnBrush", "#D8E628");
            SetBrush(res, "StatusOffBrush", "#5B6474");
            SetBrush(res, "DangerBrush", "#FB7185");
            SetBrush(res, "DangerSoftBrush", "#26FB7185");
            SetBrush(res, "WarnBrush", "#FBBF24");
            SetBrush(res, "WarnSoftBrush", "#26FBBF24");

            SetBrush(res, "ToggleOnTrackBrush", "#D8E628");
            SetBrush(res, "ToggleOnThumbBrush", "#0A0C0F");
            SetBrush(res, "ToggleOffTrackBrush", "#181C24");
            SetBrush(res, "ToggleOffThumbBrush", "#788294");

            SetBrush(res, "GridDotBrush", "#18F6F7F9");
            SetBrush(res, "ScrollThumbBrush", "#333B49");
            SetBrush(res, "IndexChipBgBrush", "#1D232D");
            SetBrush(res, "TermBgBrush", "#090B0E");
            SetBrush(res, "TermBorderBrush", "#282E38");
        }
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        var color = (Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        res[key] = brush;
    }

    public static void ApplySmallWindowCorners(Window window)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var hwnd = new System.Windows.Interop.WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            const int dwmwaWindowCornerPreference = 33;
            int pref = 3; // DWMWCP_ROUNDSMALL (4px 锐利微角)
            _ = DwmSetWindowAttribute(hwnd, dwmwaWindowCornerPreference, ref pref, sizeof(int));
        }
        catch { }
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
