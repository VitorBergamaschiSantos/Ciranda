namespace Ciranda.Core.Wheel;

/// <summary>Angle maths shared by the wheel renderer and hit-testing. Angles are radians in screen coordinates (y down).</summary>
public static class WheelMath
{
    /// <summary>Angle of the centre of slice <paramref name="index"/>: slice 0 is centred at the top (−90°), then clockwise.</summary>
    public static double CenterAngle(int index, int count) => -Math.PI / 2 + index * (2 * Math.PI / count);

    /// <summary>Slice in the direction of <paramref name="angle"/>, or −1 when there are no slices.</summary>
    public static int IndexAtAngle(double angle, int count)
    {
        if (count <= 0)
        {
            return -1;
        }

        double step = 2 * Math.PI / count;
        // Shift so slice 0 spans [-step/2, step/2) around the top.
        double a = (angle + Math.PI / 2 + step / 2) % (2 * Math.PI);
        if (a < 0)
        {
            a += 2 * Math.PI;
        }

        return Math.Min(count - 1, (int)(a / step));
    }

    /// <summary>Selection for a point relative to the wheel centre: by angle, −1 inside the dead zone.</summary>
    public static int IndexAt(double dx, double dy, int count, double deadZoneRadius)
    {
        if (count <= 0 || (dx * dx) + (dy * dy) < deadZoneRadius * deadZoneRadius)
        {
            return -1;
        }

        return IndexAtAngle(Math.Atan2(dy, dx), count);
    }
}
