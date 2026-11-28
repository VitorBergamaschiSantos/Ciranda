using Ciranda.Core.Catalog;
using Ciranda.Interop.Input;

namespace Ciranda.Engines.Tests;

public class HotkeyTests
{
    [Fact]
    public void Default_keys_map_both_sides_to_their_wheels()
    {
        var map = HotkeyMap.Default;
        map.TryGet(HotkeyKeys.VK_LSHIFT, out var a).Should().BeTrue();
        a.Should().Be(WheelKind.Convert);
        map.TryGet(HotkeyKeys.VK_RSHIFT, out var b).Should().BeTrue();
        b.Should().Be(WheelKind.Convert);
        map.TryGet(HotkeyKeys.VK_RCONTROL, out var c).Should().BeTrue();
        c.Should().Be(WheelKind.Tools);
        map.TryGet(HotkeyKeys.VK_LMENU, out var d).Should().BeTrue();
        d.Should().Be(WheelKind.Actions);
        map.TryGet(0x41, out _).Should().BeFalse("'A' is not a wheel key");
    }

    [Theory]
    [InlineData("RightCtrl", new[] { HotkeyKeys.VK_RCONTROL })]
    [InlineData("CapsLock", new[] { HotkeyKeys.VK_CAPITAL })]
    [InlineData("Win", new[] { HotkeyKeys.VK_LWIN, HotkeyKeys.VK_RWIN })]
    [InlineData("F13", new[] { 0x7C })]
    [InlineData("nonsense", new int[0])]
    public void Key_names_are_parsed(string name, int[] expected)
    {
        HotkeyKeys.Parse(name).Should().BeEquivalentTo(expected);
    }

    [Fact]
    public void Conflicts_are_reported()
    {
        HotkeyMap.Conflicts("Shift", "Ctrl", "Alt").Should().BeEmpty();
        HotkeyMap.Conflicts("Shift", "LeftShift", "Alt").Should().ContainSingle();
    }

    [Fact]
    public void A_duplicate_key_keeps_the_first_wheel()
    {
        var map = new HotkeyMap("Ctrl", "Ctrl", "Alt");
        map.TryGet(HotkeyKeys.VK_LCONTROL, out var kind).Should().BeTrue();
        kind.Should().Be(WheelKind.Convert);
    }
}
