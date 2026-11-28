using System.Windows;
using System.Windows.Media;

namespace Ciranda.App.Wheel;

/// <summary>
/// Builds annular-sector slice geometry with real rounded corners (line/arc fillets), a constant linear
/// gap between neighbours, and the first slice centred at the top (−90°) going clockwise.
/// </summary>
public static class SliceGeometry
{
    /// <summary>Angle (radians) of the centre of slice <paramref name="index"/> out of <paramref name="count"/>.</summary>
    public static double CenterAngle(int index, int count) => -Math.PI / 2 + index * (2 * Math.PI / count);

    /// <summary>Index of the slice in the direction of <paramref name="angle"/> (radians, screen coordinates).</summary>
    public static int IndexAtAngle(double angle, int count)
    {
        if (count <= 0)
        {
            return -1;
        }

        double step = 2 * Math.PI / count;
        // Shift so that slice 0 spans [-step/2, step/2) around the top.
        double a = angle + Math.PI / 2 + step / 2;
        a %= 2 * Math.PI;
        if (a < 0)
        {
            a += 2 * Math.PI;
        }

        return Math.Min(count - 1, (int)(a / step));
    }

    /// <summary>Creates the geometry of one slice centred on <paramref name="center"/>.</summary>
    /// <param name="gap">Linear gap between neighbouring slices (each edge is offset by gap/2).</param>
    /// <param name="cornerRadius">Fillet radius; reduced automatically where the slice is too narrow.</param>
    public static Geometry Create(Point center, double innerRadius, double outerRadius, int index, int count, double gap, double cornerRadius)
    {
        if (count <= 1)
        {
            return Ring(center, innerRadius, outerRadius);
        }

        double step = 2 * Math.PI / count;
        double a0 = CenterAngle(index, count) - step / 2;
        double a1 = a0 + step;
        double h = gap / 2;

        // Shrink the fillet until the inner and outer tangent points stay ordered (narrow slices at N=10).
        double rc = Math.Min(cornerRadius, (outerRadius - innerRadius) / 2 - 0.5);
        while (rc > 0.5 && !Fits(innerRadius, outerRadius, step, h, rc))
        {
            rc *= 0.92;
        }

        var outerStart = OuterCorner(center, outerRadius, a0, h, rc, +1);
        var outerEnd = OuterCorner(center, outerRadius, a1, h, rc, -1);
        var innerEnd = InnerCorner(center, innerRadius, a1, h, rc, -1);
        var innerStart = InnerCorner(center, innerRadius, a0, h, rc, +1);

        double outerSweep = Angle(center, outerEnd.Arc) - Angle(center, outerStart.Arc);
        double innerSweep = Angle(center, innerEnd.Arc) - Angle(center, innerStart.Arc);
        outerSweep = Normalize(outerSweep);
        innerSweep = Normalize(innerSweep);

        var geometry = new StreamGeometry { FillRule = FillRule.Nonzero };
        using (var ctx = geometry.Open())
        {
            var fillet = new Size(rc, rc);
            ctx.BeginFigure(innerStart.Line, isFilled: true, isClosed: true);
            ctx.LineTo(outerStart.Line, true, true);
            ctx.ArcTo(outerStart.Arc, fillet, 0, false, SweepDirection.Clockwise, true, true);
            ctx.ArcTo(outerEnd.Arc, new Size(outerRadius, outerRadius), 0, outerSweep > Math.PI, SweepDirection.Clockwise, true, true);
            ctx.ArcTo(outerEnd.Line, fillet, 0, false, SweepDirection.Clockwise, true, true);
            ctx.LineTo(innerEnd.Line, true, true);
            ctx.ArcTo(innerEnd.Arc, fillet, 0, false, SweepDirection.Clockwise, true, true);
            ctx.ArcTo(innerStart.Arc, new Size(innerRadius, innerRadius), 0, innerSweep > Math.PI, SweepDirection.Counterclockwise, true, true);
            ctx.ArcTo(innerStart.Line, fillet, 0, false, SweepDirection.Clockwise, true, true);
        }

        geometry.Freeze();
        return geometry;
    }

    /// <summary>A full ring (N = 1).</summary>
    public static Geometry Ring(Point center, double innerRadius, double outerRadius)
    {
        var geometry = new StreamGeometry { FillRule = FillRule.EvenOdd };
        using (var ctx = geometry.Open())
        {
            AddCircle(ctx, center, outerRadius);
            AddCircle(ctx, center, innerRadius);
        }

        geometry.Freeze();
        return geometry;
    }

    /// <summary>Point at the visual centre of the slice (where its label goes).</summary>
    public static Point LabelPoint(Point center, double innerRadius, double outerRadius, int index, int count)
    {
        double r = (innerRadius + outerRadius) / 2;
        if (count == 1)
        {
            return new Point(center.X, center.Y - r);
        }

        double a = CenterAngle(index, count);
        return new Point(center.X + r * Math.Cos(a), center.Y + r * Math.Sin(a));
    }

    private static void AddCircle(StreamGeometryContext ctx, Point c, double r)
    {
        ctx.BeginFigure(new Point(c.X, c.Y - r), true, true);
        ctx.ArcTo(new Point(c.X, c.Y + r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
        ctx.ArcTo(new Point(c.X, c.Y - r), new Size(r, r), 0, false, SweepDirection.Clockwise, true, true);
    }

    private static bool Fits(double ri, double ro, double step, double h, double rc)
    {
        // Angular position of the fillet tangent on each circle measured from the radial edge.
        double innerDist = Math.Sqrt(Math.Max(0, (ri + rc) * (ri + rc) - (h + rc) * (h + rc)));
        double outerDist = Math.Sqrt(Math.Max(0, (ro - rc) * (ro - rc) - (h + rc) * (h + rc)));
        if (innerDist <= 0 || outerDist <= innerDist)
        {
            return false;
        }

        double innerTangent = Math.Atan2(h + rc, innerDist);
        double outerTangent = Math.Atan2(h + rc, outerDist);
        // Keep a visible stretch of arc between the two fillets on both circles.
        double minInnerArc = Math.Min(0.35 * step, 3.0 / ri);
        return 2 * innerTangent < step - minInnerArc && 2 * outerTangent < step - 0.05;
    }

    private readonly record struct Corner(Point Line, Point Arc);

    /// <param name="side">+1 for the start edge (slice lies at increasing angles), −1 for the end edge.</param>
    private static Corner OuterCorner(Point c, double ro, double edgeAngle, double h, double rc, int side)
    {
        var d = new Vector(Math.Cos(edgeAngle), Math.Sin(edgeAngle));
        var n = new Vector(-Math.Sin(edgeAngle), Math.Cos(edgeAngle)) * side;
        double t = Math.Sqrt(Math.Max(0, (ro - rc) * (ro - rc) - (h + rc) * (h + rc)));
        var filletCenter = c + n * (h + rc) + d * t;
        var line = c + n * h + d * t;
        var radial = filletCenter - c;
        radial.Normalize();
        return new Corner(line, c + radial * ro);
    }

    private static Corner InnerCorner(Point c, double ri, double edgeAngle, double h, double rc, int side)
    {
        var d = new Vector(Math.Cos(edgeAngle), Math.Sin(edgeAngle));
        var n = new Vector(-Math.Sin(edgeAngle), Math.Cos(edgeAngle)) * side;
        double t = Math.Sqrt(Math.Max(0, (ri + rc) * (ri + rc) - (h + rc) * (h + rc)));
        var filletCenter = c + n * (h + rc) + d * t;
        var line = c + n * h + d * t;
        var radial = filletCenter - c;
        radial.Normalize();
        return new Corner(line, c + radial * ri);
    }

    private static double Angle(Point c, Point p) => Math.Atan2(p.Y - c.Y, p.X - c.X);

    private static double Normalize(double sweep)
    {
        while (sweep < 0)
        {
            sweep += 2 * Math.PI;
        }

        while (sweep >= 2 * Math.PI)
        {
            sweep -= 2 * Math.PI;
        }

        return sweep;
    }
}
