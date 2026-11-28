using System.Windows;
using Ciranda.Core.Settings;

namespace Ciranda.App.Wheel;

/// <summary>
/// Wheel geometry in DIPs at 100 % scaling (spec: disk Ø250, hole Ø92, gap 5, corner radius 14, pop-out ~6),
/// multiplied by the S/M/L size factor. The window leaves room for the drop shadow, the pop-out and the caption.
/// </summary>
public sealed record WheelMetrics(double Scale)
{
    public static WheelMetrics For(WheelSize size) => new(size switch
    {
        WheelSize.Small => 0.84,
        WheelSize.Large => 1.2,
        _ => 1.0,
    });

    public double DiskRadius => 125 * Scale;

    public double HoleRadius => 46 * Scale;

    /// <summary>Slices sit on the disk with a small inset.</summary>
    public double SliceOuterRadius => 119 * Scale;

    public double SliceInnerRadius => 51 * Scale;

    public double Gap => 5 * Scale;

    public double CornerRadius => 14 * Scale;

    public double PopOut => 6 * Scale;

    /// <summary>Radius of the white centre button.</summary>
    public double CenterRadius => 41 * Scale;

    public double Margin => 40 * Scale;

    public double CaptionHeight => 30 * Scale;

    public double WindowWidth => 2 * (DiskRadius + Margin);

    public double WindowHeight => WindowWidth + CaptionHeight;

    /// <summary>Wheel centre inside the window (DIPs).</summary>
    public Point Center => new(WindowWidth / 2, DiskRadius + Margin);

    /// <summary>Drops closer to the centre than this cancel (the dead zone).</summary>
    public double DeadZoneRadius => SliceInnerRadius;
}
