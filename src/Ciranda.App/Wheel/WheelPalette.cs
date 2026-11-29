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

    /// <summary>Capsule behind the caption, so it stays readable over any background.</summary>
    public required Color CaptionBack { get; init; }

    // Glass only
    public Color GlassTint { get; init; }

    public Color Specular { get; init; }

    /// <summary>Liquid glass: the slices are a little more tinted than the plate, so their labels read over busy screens.</summary>
    public Color SliceTint { get; init; }

    /// <summary>Convert wheel: slices use <see cref="Wheel.FormatColors"/> instead of the accent.</summary>
    public bool FormatColors { get; init; } = true;

    /// <summary>The colour a slice lights up in: its format's colour on the Convert wheel, otherwise the accent.</summary>
    public Color SliceColor(Core.Wheel.WheelSlice slice) =>
        FormatColors && slice.Kind == Core.Catalog.SliceKind.Format && Wheel.FormatColors.For(slice.Id) is { } color ? color : Accent;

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
            CenterFill = Colors.White, PillFill = Colors.White, PillText = Rgb(0x11, 0x11, 0x11), Caption = Rgb(0x55, 0x55, 0x58),
            CaptionBack = Argb(0xE6, 0xF2, 0xF3, 0xF4),
        },
        (WheelStyle.Neumorphic, true) => new WheelPalette
        {
            Style = style, Dark = true, Accent = accent,
            Disk = Rgb(0x1F, 0x20, 0x23), DiskRim = Argb(0x1A, 0xFF, 0xFF, 0xFF),
            ShadowOpacity = 0.45, ShadowBlur = 24, ShadowOffsetY = 6,
            SliceCenter = Rgb(0x2C, 0x2E, 0x33), SliceEdge = Rgb(0x23, 0x24, 0x28), SliceStroke = Argb(0x14, 0xFF, 0xFF, 0xFF),
            InnerLight = Argb(0x1E, 0xFF, 0xFF, 0xFF), InnerShade = Argb(0x66, 0x00, 0x00, 0x00),
            Label = Rgb(0xF2, 0xF2, 0xF2),
            CenterFill = Rgb(0x2A, 0x2C, 0x31), PillFill = Rgb(0x36, 0x38, 0x3E), PillText = Rgb(0xF2, 0xF2, 0xF2), Caption = Rgb(0xC8, 0xC8, 0xCC),
            CaptionBack = Argb(0xE6, 0x1F, 0x20, 0x23),
        },
        (WheelStyle.Glass, false) => new WheelPalette
        {
            Style = style, Dark = false, Accent = accent,
            Disk = Argb(0x66, 0xFF, 0xFF, 0xFF), DiskRim = Argb(0xCC, 0xFF, 0xFF, 0xFF),
            ShadowOpacity = 0.22, ShadowBlur = 30, ShadowOffsetY = 10,
            SliceCenter = Argb(0x80, 0xFF, 0xFF, 0xFF), SliceEdge = Argb(0x33, 0xFF, 0xFF, 0xFF), SliceStroke = Argb(0xB3, 0xFF, 0xFF, 0xFF),
            InnerLight = Argb(0xCC, 0xFF, 0xFF, 0xFF), InnerShade = Argb(0x1A, 0x10, 0x20, 0x40),
            Label = Rgb(0x0B, 0x0B, 0x10),
            CenterFill = Argb(0xA6, 0xFF, 0xFF, 0xFF), PillFill = Argb(0xE6, 0xFF, 0xFF, 0xFF), PillText = Rgb(0x0B, 0x0B, 0x10), Caption = Rgb(0x2A, 0x2A, 0x33),
            CaptionBack = Argb(0xC8, 0xF4, 0xF7, 0xFC),
            GlassTint = Argb(0x59, 0xF4, 0xF7, 0xFC), Specular = Argb(0xD9, 0xFF, 0xFF, 0xFF),
        },
        (WheelStyle.Liquid, false) => new WheelPalette
        {
            Style = style, Dark = false, Accent = accent,
            Disk = Colors.Transparent, DiskRim = Argb(0xE6, 0xFF, 0xFF, 0xFF),
            ShadowOpacity = 0.16, ShadowBlur = 26, ShadowOffsetY = 8,
            SliceCenter = Colors.Transparent, SliceEdge = Colors.Transparent, SliceStroke = Argb(0x99, 0xFF, 0xFF, 0xFF),
            InnerLight = Colors.Transparent, InnerShade = Colors.Transparent,
            Label = Rgb(0x0B, 0x0B, 0x10),
            CenterFill = Colors.Transparent, PillFill = Argb(0xC8, 0xFF, 0xFF, 0xFF), PillText = Rgb(0x0B, 0x0B, 0x10), Caption = Rgb(0x16, 0x16, 0x1C),
            CaptionBack = Argb(0xB8, 0xFF, 0xFF, 0xFF),
            GlassTint = Argb(0x1C, 0xFF, 0xFF, 0xFF), SliceTint = Argb(0x38, 0xFF, 0xFF, 0xFF), Specular = Colors.White,
        },
        (WheelStyle.Liquid, true) => new WheelPalette
        {
            Style = style, Dark = true, Accent = accent,
            Disk = Colors.Transparent, DiskRim = Argb(0x80, 0xFF, 0xFF, 0xFF),
            ShadowOpacity = 0.32, ShadowBlur = 26, ShadowOffsetY = 8,
            SliceCenter = Colors.Transparent, SliceEdge = Colors.Transparent, SliceStroke = Argb(0x59, 0xFF, 0xFF, 0xFF),
            InnerLight = Colors.Transparent, InnerShade = Colors.Transparent,
            Label = Rgb(0xF5, 0xF5, 0xF7),
            CenterFill = Colors.Transparent, PillFill = Argb(0x99, 0x12, 0x12, 0x16), PillText = Rgb(0xF5, 0xF5, 0xF7), Caption = Rgb(0xEE, 0xEE, 0xF2),
            CaptionBack = Argb(0x99, 0x12, 0x12, 0x16),
            GlassTint = Argb(0x26, 0x00, 0x00, 0x00), SliceTint = Argb(0x40, 0x00, 0x00, 0x00), Specular = Colors.White,
        },
        _ => new WheelPalette
        {
            Style = style, Dark = true, Accent = accent,
            Disk = Argb(0x59, 0x14, 0x16, 0x1C), DiskRim = Argb(0x4D, 0xFF, 0xFF, 0xFF),
            ShadowOpacity = 0.5, ShadowBlur = 30, ShadowOffsetY = 10,
            SliceCenter = Argb(0x2E, 0xFF, 0xFF, 0xFF), SliceEdge = Argb(0x0D, 0xFF, 0xFF, 0xFF), SliceStroke = Argb(0x40, 0xFF, 0xFF, 0xFF),
            InnerLight = Argb(0x40, 0xFF, 0xFF, 0xFF), InnerShade = Argb(0x4D, 0x00, 0x00, 0x00),
            Label = Rgb(0xF5, 0xF5, 0xF7),
            CenterFill = Argb(0x33, 0xFF, 0xFF, 0xFF), PillFill = Argb(0x47, 0xFF, 0xFF, 0xFF), PillText = Rgb(0xF5, 0xF5, 0xF7), Caption = Rgb(0xE4, 0xE4, 0xEA),
            CaptionBack = Argb(0xA6, 0x14, 0x16, 0x1C),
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
