using Ciranda.Core.Wheel;

namespace Ciranda.Core.Tests;

public class WheelMathTests
{
    private static double Deg(double degrees) => degrees * Math.PI / 180;

    [Theory]
    [InlineData(8, -90, 0)]   // top
    [InlineData(8, -45, 1)]   // top-right, clockwise
    [InlineData(8, 0, 2)]     // right
    [InlineData(8, 90, 4)]    // bottom
    [InlineData(8, 180, 6)]   // left
    [InlineData(8, -114, 7)]  // just left of the top boundary (-112.5)
    [InlineData(8, -111, 0)]  // just inside slice 0
    [InlineData(8, -66, 1)]   // just right of the top-right boundary (-67.5)
    [InlineData(2, -90, 0)]   // N = 2: top half
    [InlineData(2, 90, 1)]    // N = 2: bottom half
    [InlineData(2, -1, 0)]
    [InlineData(2, 1, 1)]
    [InlineData(1, 123, 0)]   // N = 1: any direction is the ring
    [InlineData(10, 270, 0)]  // wrap-around
    public void Selection_is_by_angle_starting_at_the_top_clockwise(int count, double degrees, int expected)
    {
        WheelMath.IndexAtAngle(Deg(degrees), count).Should().Be(expected);
    }

    [Fact]
    public void Every_slice_centre_selects_its_own_slice()
    {
        for (int n = 1; n <= 10; n++)
        {
            for (int i = 0; i < n; i++)
            {
                WheelMath.IndexAtAngle(WheelMath.CenterAngle(i, n), n).Should().Be(i, $"N={n}");
            }
        }
    }

    [Fact]
    public void Dead_zone_cancels_and_distance_beyond_the_rim_still_selects()
    {
        WheelMath.IndexAt(3, -4, 8, deadZoneRadius: 51).Should().Be(-1);
        WheelMath.IndexAt(0, -50.9, 8, 51).Should().Be(-1);
        WheelMath.IndexAt(0, -52, 8, 51).Should().Be(0);
        WheelMath.IndexAt(0, -5000, 8, 51).Should().Be(0, "far outside the outer radius still selects by angle");
        WheelMath.IndexAt(5000, 0, 8, 51).Should().Be(2);
        WheelMath.IndexAt(10, 10, 0, 1).Should().Be(-1, "no slices");
    }
}
