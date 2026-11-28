using System.Windows.Media;
using Ciranda.Core.Settings;
using Microsoft.Win32;

namespace Ciranda.App.Wheel;

/// <summary>Every colour the wheel uses, for one style × theme × accent.</summary>
public sealed record WheelPalette
{
    public required WheelStyle Style { get; init; }

    public required bool Dark { get; init; }

    public required Color Accent { get; init; }

    // Disk
    public required Color Disk { get; init; }

    public required Color DiskRim { get; init; }

    public required double ShadowOpacity { get; init; }

    public required double ShadowBlur { get; init; }

    public required double ShadowOffsetY { get; init; }

    // Slices at rest
    public required Color SliceCenter { get; init; }

    public required Color SliceEdge { get; init; }

    public required Color SliceStroke { get; init; }

    /// <summary>Top-left inner light of the "pillow" relief.</summary>
    public required Color InnerLight { get; init; }

    /// <summary>Bottom-right inner shade of the relief.</summary>
    public required Color InnerShade { get; init; }

    public required Color Label { get; init; }

    public Color SelectedLabel { get; init; } = Colors.White;

    // Centre
    public required Color CenterFill { get; init; }

    public required Color PillFill { get; init; }

    public required Color PillText { get; init; }

    public required Color Caption { get; init; }

    // Glass only
    public Color GlassTint { get; init; }

    public Color Specular { get; init; }

    public static WheelPalette For(WheelStyle style, bool dark, Color accent) => (style, dark) switch
    {
        (WheelStyle.Neumorphic, false) => new WheelPalette
        {
            Style = style, Dark = false, Accent = accent,
            Disk = Rgb(0xE9, 0xEA, 0xEB), DiskRim = Argb(0x99, 0xFF, 0xFF, 0xFF),
            ShadowOpacity = 0.18, ShadowBlur = 24, ShadowOffsetY = 6,
            SliceCenter = Rgb(0xFA, 0xFA, 0xFA), SliceEdge = Rgb(0xE6, 0xE8, 0xEA), SliceStroke = Argb(0xB3, 0xFF, 0xFF, 0xFF),
            InnerLight = Argb(0xE6, 0xFF, 0xFF, 0xFF), InnerShade = Argb(0x2A, 0x6A, 0x72, 0x7E),
            Label = Rgb(0x11, 0x11, 0x11),
            CenterFill = Colors.White, PillFill = Colors.White, PillText = Rgb(0x11, 0x11, 0x11), Caption = Rgb(0x6B, 0x6B, 0x6B),
        },
        (WheelStyle.Neumorphic, true) => new WheelPalette
        {
            Style = style, Dark = true, Accent = accent,
            Disk = Rgb(0x1F, 0x20, 0x23), DiskRim = Argb(0x1A, 0xFF, 0xFF, 0xFF),
            ShadowOpacity = 0.45, ShadowBlur = 24, ShadowOffsetY = 6,
            SliceCenter = Rgb(0x2C, 0x2E, 0x33), SliceEdge = Rgb(0x23, 0x24, 0x28), SliceStroke = Argb(0x14, 0xFF, 0xFF, 0xFF),
            InnerLight = Argb(0x1E, 0xFF, 0xFF, 0xFF), InnerShade = Argb(0x66, 0x00, 0x00, 0x00),
            Label = Rgb(0xF2, 0xF2, 0xF2),
            CenterFill = Rgb(0x2A, 0x2C, 0x31), PillFill = Rgb(0x36, 0x38, 0x3E), PillText = Rgb(0xF2, 0xF2, 0xF2), Caption = Rgb(0xA6, 0xA6, 0xA8),
        },
        (WheelStyle.Glass, false) => new WheelPalette
        {
            Style = style, Dark = false, Accent = accent,
            Disk = Argb(0x66, 0xFF, 0xFF, 0xFF), DiskRim = Argb(0xCC, 0xFF, 0xFF, 0xFF),
            ShadowOpacity = 0.22, ShadowBlur = 30, ShadowOffsetY = 10,
            SliceCenter = Argb(0x80, 0xFF, 0xFF, 0xFF), SliceEdge = Argb(0x33, 0xFF, 0xFF, 0xFF), SliceStroke = Argb(0xB3, 0xFF, 0xFF, 0xFF),
            InnerLight = Argb(0xCC, 0xFF, 0xFF, 0xFF), InnerShade = Argb(0x1A, 0x10, 0x20, 0x40),
            Label = Rgb(0x0B, 0x0B, 0x10),
            CenterFill = Argb(0xA6, 0xFF, 0xFF, 0xFF), PillFill = Argb(0xE6, 0xFF, 0xFF, 0xFF), PillText = Rgb(0x0B, 0x0B, 0x10), Caption = Rgb(0x3A, 0x3A, 0x44),
            GlassTint = Argb(0x59, 0xF4, 0xF7, 0xFC), Specular = Argb(0xD9, 0xFF, 0xFF, 0xFF),
        },
        _ => new WheelPalette
        {
            Style = style, Dark = true, Accent = accent,
            Disk = Argb(0x59, 0x14, 0x16, 0x1C), DiskRim = Argb(0x4D, 0xFF, 0xFF, 0xFF),
            ShadowOpacity = 0.5, ShadowBlur = 30, ShadowOffsetY = 10,
            SliceCenter = Argb(0x2E, 0xFF, 0xFF, 0xFF), SliceEdge = Argb(0x0D, 0xFF, 0xFF, 0xFF), SliceStroke = Argb(0x40, 0xFF, 0xFF, 0xFF),
            InnerLight = Argb(0x40, 0xFF, 0xFF, 0xFF), InnerShade = Argb(0x4D, 0x00, 0x00, 0x00),
            Label = Rgb(0xF5, 0xF5, 0xF7),
            CenterFill = Argb(0x33, 0xFF, 0xFF, 0xFF), PillFill = Argb(0x47, 0xFF, 0xFF, 0xFF), PillText = Rgb(0xF5, 0xF5, 0xF7), Caption = Rgb(0xD0, 0xD0, 0xD6),
            GlassTint = Argb(0x80, 0x12, 0x14, 0x1A), Specular = Argb(0x8C, 0xFF, 0xFF, 0xFF),
        },
    };

    /// <summary>Windows "apps use dark theme" (AppsUseLightTheme = 0), overridden by the user's setting.</summary>
    public static bool IsDark(ThemePreference preference)
    {
        if (preference != ThemePreference.System)
        {
            return preference == ThemePreference.Dark;
        }

        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
    }

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

    private static Color Argb(byte a, byte r, byte g, byte b) => Color.FromArgb(a, r, g, b);
}
