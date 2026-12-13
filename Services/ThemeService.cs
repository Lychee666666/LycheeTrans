using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using SnapTrans.Models;

namespace SnapTrans.Services;

public record ThemePreset(
    string Id,
    string Name,
    string Subtitle,
    bool IsLight,
    string PreviewBg,
    string PreviewCard,
    string PreviewAccent,
    Dictionary<string, string> Colors
);

public static class ThemeService
{
    public static readonly IReadOnlyList<ThemePreset> Presets = new List<ThemePreset>
    {
        new ThemePreset(
            Id: "dark",
            Name: "曜石深空",
            Subtitle: "经典苹果暗夜，专注护眼",
            IsLight: false,
            PreviewBg: "#141418",
            PreviewCard: "#202028",
            PreviewAccent: "#0A84FF",
            Colors: new Dictionary<string, string>
            {
                ["BgDeep"] = "#141418",
                ["BgSidebar"] = "#1A1A20",
                ["BgCard"] = "#202028",
                ["BgCardHover"] = "#272731",
                ["BgInput"] = "#16161C",
                ["BgSurface"] = "#16171F",
                ["BgCanvas"] = "#101118",
                ["BgToolbar"] = "#1B1C24",
                ["BgTabBar"] = "#15161D",
                ["BgSecondaryBtn"] = "#14FFFFFF",
                ["BgSecondaryBtnHover"] = "#22FFFFFF",
                ["BgNavHover"] = "#12FFFFFF",
                ["BgNavSelected"] = "#240A84FF",
                ["BgPill"] = "#14FFFFFF",
                ["BgPopup"] = "#24242E",
                ["BgTrack"] = "#32323D",
                ["BgSplitter"] = "#32FFFFFF",
                ["BgScrollThumb"] = "#3AFFFFFF",
                ["BorderSubtle"] = "#1AFFFFFF",
                ["BorderStrong"] = "#2CFFFFFF",
                ["BorderAccent"] = "#0A84FF",
                ["AccentBlue"] = "#0A84FF",
                ["AccentBlueHover"] = "#3399FF",
                ["AccentCyan"] = "#64D2FF",
                ["AccentLychee"] = "#FF5E7E",
                ["TextTitle"] = "#64D2FF",
                ["TextPrimary"] = "#F5F5F7",
                ["TextSecondary"] = "#A1A1AA",
                ["TextMuted"] = "#71717A",
                ["TextLink"] = "#7DD3FC"
            }
        ),
        new ThemePreset(
            Id: "light",
            Name: "知云清爽白",
            Subtitle: "纯净极简亮色，阅读论文首选",
            IsLight: true,
            PreviewBg: "#F4F6F9",
            PreviewCard: "#FFFFFF",
            PreviewAccent: "#1677FF",
            Colors: new Dictionary<string, string>
            {
                ["BgDeep"] = "#F4F6F9",
                ["BgSidebar"] = "#FFFFFF",
                ["BgCard"] = "#FFFFFF",
                ["BgCardHover"] = "#F1F5F9",
                ["BgInput"] = "#F8FAFC",
                ["BgSurface"] = "#FFFFFF",
                ["BgCanvas"] = "#EBEEF3",
                ["BgToolbar"] = "#FFFFFF",
                ["BgTabBar"] = "#EEF1F6",
                ["BgSecondaryBtn"] = "#F1F5F9",
                ["BgSecondaryBtnHover"] = "#E2E8F0",
                ["BgNavHover"] = "#F1F5F9",
                ["BgNavSelected"] = "#E6F4FF",
                ["BgPill"] = "#F1F5F9",
                ["BgPopup"] = "#FFFFFF",
                ["BgTrack"] = "#CBD5E1",
                ["BgSplitter"] = "#CBD5E1",
                ["BgScrollThumb"] = "#94A3B8",
                ["BorderSubtle"] = "#E2E8F0",
                ["BorderStrong"] = "#CBD5E1",
                ["BorderAccent"] = "#1677FF",
                ["AccentBlue"] = "#1677FF",
                ["AccentBlueHover"] = "#4096FF",
                ["AccentCyan"] = "#0284C7",
                ["AccentLychee"] = "#F43F5E",
                ["TextTitle"] = "#0F172A",
                ["TextPrimary"] = "#1E293B",
                ["TextSecondary"] = "#475569",
                ["TextMuted"] = "#64748B",
                ["TextLink"] = "#1677FF"
            }
        ),
        new ThemePreset(
            Id: "eyecare",
            Name: "护眼豆沙绿",
            Subtitle: "低蓝光柔和绿意，久读不累眼",
            IsLight: true,
            PreviewBg: "#EBF3EC",
            PreviewCard: "#F7FBF7",
            PreviewAccent: "#10B981",
            Colors: new Dictionary<string, string>
            {
                ["BgDeep"] = "#EBF3EC",
                ["BgSidebar"] = "#F4F9F4",
                ["BgCard"] = "#F9FCF9",
                ["BgCardHover"] = "#E3F0E5",
                ["BgInput"] = "#F2F8F3",
                ["BgSurface"] = "#F9FCF9",
                ["BgCanvas"] = "#DFECE1",
                ["BgToolbar"] = "#F5FAF6",
                ["BgTabBar"] = "#E4EFE5",
                ["BgSecondaryBtn"] = "#E3EFE5",
                ["BgSecondaryBtnHover"] = "#D2E6D6",
                ["BgNavHover"] = "#E3F0E5",
                ["BgNavSelected"] = "#D1FAE5",
                ["BgPill"] = "#E4F1E6",
                ["BgPopup"] = "#F9FCF9",
                ["BgTrack"] = "#B7D3BE",
                ["BgSplitter"] = "#B7D3BE",
                ["BgScrollThumb"] = "#84B090",
                ["BorderSubtle"] = "#CFE2D3",
                ["BorderStrong"] = "#B5D1BC",
                ["BorderAccent"] = "#059669",
                ["AccentBlue"] = "#059669",
                ["AccentBlueHover"] = "#10B981",
                ["AccentCyan"] = "#047857",
                ["AccentLychee"] = "#E11D48",
                ["TextTitle"] = "#065F46",
                ["TextPrimary"] = "#1C2E24",
                ["TextSecondary"] = "#425B4C",
                ["TextMuted"] = "#5E7969",
                ["TextLink"] = "#059669"
            }
        ),
        new ThemePreset(
            Id: "warmpaper",
            Name: "暖纸羊皮卷",
            Subtitle: "Kindle 暖白纸感，沉浸学术精读",
            IsLight: true,
            PreviewBg: "#F5F0E6",
            PreviewCard: "#FFFDF8",
            PreviewAccent: "#D97706",
            Colors: new Dictionary<string, string>
            {
                ["BgDeep"] = "#F5F0E6",
                ["BgSidebar"] = "#FBF8F1",
                ["BgCard"] = "#FFFDF8",
                ["BgCardHover"] = "#F0E8D8",
                ["BgInput"] = "#FAF6ED",
                ["BgSurface"] = "#FFFDF8",
                ["BgCanvas"] = "#EBE3D4",
                ["BgToolbar"] = "#FCF9F2",
                ["BgTabBar"] = "#EDE5D7",
                ["BgSecondaryBtn"] = "#EFE7D9",
                ["BgSecondaryBtnHover"] = "#E4D8C5",
                ["BgNavHover"] = "#EFE7D8",
                ["BgNavSelected"] = "#FEF3C7",
                ["BgPill"] = "#EFE8DB",
                ["BgPopup"] = "#FFFDF8",
                ["BgTrack"] = "#D6C8B0",
                ["BgSplitter"] = "#D6C8B0",
                ["BgScrollThumb"] = "#B09E82",
                ["BorderSubtle"] = "#E5DAC7",
                ["BorderStrong"] = "#D5C5AC",
                ["BorderAccent"] = "#D97706",
                ["AccentBlue"] = "#C26D0A",
                ["AccentBlueHover"] = "#D97706",
                ["AccentCyan"] = "#B45309",
                ["AccentLychee"] = "#E11D48",
                ["TextTitle"] = "#92400E",
                ["TextPrimary"] = "#2C241B",
                ["TextSecondary"] = "#5C4E3E",
                ["TextMuted"] = "#7C6D5B",
                ["TextLink"] = "#B45309"
            }
        ),
        new ThemePreset(
            Id: "ocean",
            Name: "午夜极光蓝",
            Subtitle: "深邃海蓝玻璃质感，科技氛围",
            IsLight: false,
            PreviewBg: "#0C1426",
            PreviewCard: "#132038",
            PreviewAccent: "#38BDF8",
            Colors: new Dictionary<string, string>
            {
                ["BgDeep"] = "#0C1426",
                ["BgSidebar"] = "#0F1A30",
                ["BgCard"] = "#132038",
                ["BgCardHover"] = "#1B2C4A",
                ["BgInput"] = "#0E182B",
                ["BgSurface"] = "#111D33",
                ["BgCanvas"] = "#080E1C",
                ["BgToolbar"] = "#122038",
                ["BgTabBar"] = "#0D172B",
                ["BgSecondaryBtn"] = "#1A38BDF8",
                ["BgSecondaryBtnHover"] = "#2E38BDF8",
                ["BgNavHover"] = "#1838BDF8",
                ["BgNavSelected"] = "#2C38BDF8",
                ["BgPill"] = "#1838BDF8",
                ["BgPopup"] = "#162642",
                ["BgTrack"] = "#25385A",
                ["BgSplitter"] = "#3838BDF8",
                ["BgScrollThumb"] = "#4C38BDF8",
                ["BorderSubtle"] = "#2238BDF8",
                ["BorderStrong"] = "#4038BDF8",
                ["BorderAccent"] = "#38BDF8",
                ["AccentBlue"] = "#0EA5E9",
                ["AccentBlueHover"] = "#38BDF8",
                ["AccentCyan"] = "#7DD3FC",
                ["AccentLychee"] = "#F472B6",
                ["TextTitle"] = "#38BDF8",
                ["TextPrimary"] = "#F0F9FF",
                ["TextSecondary"] = "#94A3B8",
                ["TextMuted"] = "#64748B",
                ["TextLink"] = "#38BDF8"
            }
        ),
        new ThemePreset(
            Id: "sakura",
            Name: "樱花粉黛",
            Subtitle: "轻盈温柔浅粉，清新高颜值",
            IsLight: true,
            PreviewBg: "#FDF5F7",
            PreviewCard: "#FFFFFF",
            PreviewAccent: "#EC4899",
            Colors: new Dictionary<string, string>
            {
                ["BgDeep"] = "#FDF5F7",
                ["BgSidebar"] = "#FFF9FB",
                ["BgCard"] = "#FFFFFF",
                ["BgCardHover"] = "#FCE7F0",
                ["BgInput"] = "#FFF6F9",
                ["BgSurface"] = "#FFFFFF",
                ["BgCanvas"] = "#F6E8EE",
                ["BgToolbar"] = "#FFFFFF",
                ["BgTabBar"] = "#FAEBF1",
                ["BgSecondaryBtn"] = "#FCEBF2",
                ["BgSecondaryBtnHover"] = "#F9D8E6",
                ["BgNavHover"] = "#FCEBF2",
                ["BgNavSelected"] = "#FCE7F3",
                ["BgPill"] = "#FCEBF2",
                ["BgPopup"] = "#FFFFFF",
                ["BgTrack"] = "#F0C4D7",
                ["BgSplitter"] = "#F0C4D7",
                ["BgScrollThumb"] = "#E29BBC",
                ["BorderSubtle"] = "#F5D7E3",
                ["BorderStrong"] = "#ECBDD0",
                ["BorderAccent"] = "#EC4899",
                ["AccentBlue"] = "#EC4899",
                ["AccentBlueHover"] = "#F472B6",
                ["AccentCyan"] = "#DB2777",
                ["AccentLychee"] = "#F43F5E",
                ["TextTitle"] = "#BE185D",
                ["TextPrimary"] = "#331C26",
                ["TextSecondary"] = "#6B4555",
                ["TextMuted"] = "#8F6A7A",
                ["TextLink"] = "#DB2777"
            }
        )
    };

    public static ThemePreset Current { get; private set; } = Presets[0];
    public static bool EffectiveIsLight { get; private set; }

    public static void ApplyTheme(AppSettings settings) =>
        ApplyTheme(settings.ThemeId, settings.CustomAccentColor, settings.CustomTitleColor, settings.CustomTextColor, settings.CustomBgColor);

    public static void ApplyTheme(
        string? themeId,
        string? customAccent = null,
        string? customTitle = null,
        string? customText = null,
        string? customBg = null)
    {
        var preset = Presets[0];
        if (!string.IsNullOrWhiteSpace(themeId))
        {
            foreach (var p in Presets)
            {
                if (string.Equals(p.Id, themeId, StringComparison.OrdinalIgnoreCase))
                {
                    preset = p;
                    break;
                }
            }
        }
        Current = preset;
        EffectiveIsLight = preset.IsLight;

        var res = System.Windows.Application.Current?.Resources;
        if (res == null) return;

        // 1. Apply base preset palette
        foreach (var kv in preset.Colors)
        {
            if (TryParseColor(kv.Value, out var c))
                SetBrush(res, kv.Key, c);
        }

        var currentBg = TryParseColor(preset.Colors["BgDeep"], out var bgC) ? bgC : System.Windows.Media.Color.FromRgb(20, 20, 24);

        // 2. Optional Custom Background Base (auto-derives full coherent light/dark surface ladder!)
        if (TryParseColor(customBg, out var userBg))
        {
            currentBg = userBg;
            bool isLight = (0.299 * userBg.R + 0.587 * userBg.G + 0.114 * userBg.B) > 145;
            EffectiveIsLight = isLight;
            var white = System.Windows.Media.Color.FromRgb(255, 255, 255);
            var black = System.Windows.Media.Color.FromRgb(15, 23, 42);

            SetBrush(res, "BgDeep", userBg);
            SetBrush(res, "BgSidebar", isLight ? Blend(userBg, white, 0.55) : Blend(userBg, white, 0.04));
            SetBrush(res, "BgCard", isLight ? Blend(userBg, white, 0.72) : Blend(userBg, white, 0.08));
            SetBrush(res, "BgCardHover", isLight ? Blend(userBg, black, 0.05) : Blend(userBg, white, 0.13));
            SetBrush(res, "BgInput", isLight ? Blend(userBg, white, 0.45) : Blend(userBg, black, 0.18));
            SetBrush(res, "BgSurface", isLight ? Blend(userBg, white, 0.75) : Blend(userBg, white, 0.05));
            SetBrush(res, "BgCanvas", isLight ? Blend(userBg, black, 0.06) : Blend(userBg, black, 0.25));
            SetBrush(res, "BgToolbar", isLight ? Blend(userBg, white, 0.65) : Blend(userBg, white, 0.06));
            SetBrush(res, "BgTabBar", isLight ? Blend(userBg, black, 0.04) : Blend(userBg, black, 0.12));
            SetBrush(res, "BgPopup", isLight ? Blend(userBg, white, 0.85) : Blend(userBg, white, 0.10));
            SetBrush(res, "BgSecondaryBtn", isLight ? Blend(userBg, black, 0.06) : System.Windows.Media.Color.FromArgb(24, 255, 255, 255));
            SetBrush(res, "BgSecondaryBtnHover", isLight ? Blend(userBg, black, 0.12) : System.Windows.Media.Color.FromArgb(40, 255, 255, 255));
            SetBrush(res, "BgNavHover", isLight ? Blend(userBg, black, 0.05) : System.Windows.Media.Color.FromArgb(20, 255, 255, 255));
            SetBrush(res, "BgPill", isLight ? Blend(userBg, black, 0.05) : System.Windows.Media.Color.FromArgb(22, 255, 255, 255));
            SetBrush(res, "BgTrack", isLight ? Blend(userBg, black, 0.18) : Blend(userBg, white, 0.18));
            SetBrush(res, "BgSplitter", isLight ? Blend(userBg, black, 0.22) : System.Windows.Media.Color.FromArgb(55, 255, 255, 255));
            SetBrush(res, "BgScrollThumb", isLight ? Blend(userBg, black, 0.30) : System.Windows.Media.Color.FromArgb(65, 255, 255, 255));
            SetBrush(res, "BorderSubtle", isLight ? Blend(userBg, black, 0.12) : System.Windows.Media.Color.FromArgb(30, 255, 255, 255));
            SetBrush(res, "BorderStrong", isLight ? Blend(userBg, black, 0.22) : System.Windows.Media.Color.FromArgb(50, 255, 255, 255));

            // Ensure legible default text if user hasn't set custom text color
            if (!TryParseColor(customText, out _))
            {
                SetBrush(res, "TextPrimary", isLight ? System.Windows.Media.Color.FromRgb(28, 36, 48) : System.Windows.Media.Color.FromRgb(245, 245, 247));
                SetBrush(res, "TextSecondary", isLight ? System.Windows.Media.Color.FromRgb(71, 85, 105) : System.Windows.Media.Color.FromRgb(161, 161, 170));
                SetBrush(res, "TextMuted", isLight ? System.Windows.Media.Color.FromRgb(100, 116, 139) : System.Windows.Media.Color.FromRgb(113, 113, 122));
            }
            if (!TryParseColor(customTitle, out _))
            {
                SetBrush(res, "TextTitle", isLight ? System.Windows.Media.Color.FromRgb(15, 23, 42) : System.Windows.Media.Color.FromRgb(100, 210, 255));
            }
        }

        // 3. Optional Custom Primary Theme Accent Color (buttons, active nav, borders, links)
        if (TryParseColor(customAccent, out var userAccent))
        {
            SetBrush(res, "AccentBlue", userAccent);
            SetBrush(res, "AccentBlueHover", Blend(userAccent, System.Windows.Media.Color.FromRgb(255, 255, 255), 0.18));
            SetBrush(res, "BorderAccent", userAccent);
            SetBrush(res, "AccentCyan", userAccent);
            SetBrush(res, "TextLink", userAccent);
            SetBrush(res, "BgNavSelected", System.Windows.Media.Color.FromArgb(EffectiveIsLight ? (byte)32 : (byte)42, userAccent.R, userAccent.G, userAccent.B));
        }

        // 4. Optional Custom Title Color (all page headings, section headers, DataGrid headers)
        if (TryParseColor(customTitle, out var userTitle))
        {
            SetBrush(res, "TextTitle", userTitle);
        }

        // 5. Optional Custom Body Font Color (all body text, inputs, lists, translations)
        if (TryParseColor(customText, out var userText))
        {
            SetBrush(res, "TextPrimary", userText);
            SetBrush(res, "TextSecondary", Blend(userText, currentBg, 0.28));
            SetBrush(res, "TextMuted", Blend(userText, currentBg, 0.45));
        }
    }

    public static bool TryParseColor(string? hex, out System.Windows.Media.Color color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(hex)) return false;
        try
        {
            var s = hex.Trim();
            if (!s.StartsWith('#')) s = "#" + s;
            var obj = System.Windows.Media.ColorConverter.ConvertFromString(s);
            if (obj is System.Windows.Media.Color c)
            {
                color = c;
                return true;
            }
        }
        catch { }
        return false;
    }

    public static string ToHex(System.Windows.Media.Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    public static System.Windows.Media.Color GetResourceColor(string key, System.Windows.Media.Color fallback)
    {
        if (System.Windows.Application.Current?.TryFindResource(key) is SolidColorBrush b)
            return b.Color;
        return fallback;
    }

    private static void SetBrush(ResourceDictionary res, string key, System.Windows.Media.Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        res[key] = b;
    }

    private static System.Windows.Media.Color Blend(System.Windows.Media.Color a, System.Windows.Media.Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return System.Windows.Media.Color.FromRgb(
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }
}
