using System.Windows.Input;
using Ciranda.Core.Catalog;

namespace Ciranda.Interop.Input;

/// <summary>Maps configured key names ("Shift", "RightCtrl", "CapsLock", "F13") to the virtual-key codes the hook sees.</summary>
public static class HotkeyKeys
{
    public const int VK_SHIFT = 0x10;
    public const int VK_CONTROL = 0x11;
    public const int VK_MENU = 0x12;
    public const int VK_ESCAPE = 0x1B;
    public const int VK_LSHIFT = 0xA0;
    public const int VK_RSHIFT = 0xA1;
    public const int VK_LCONTROL = 0xA2;
    public const int VK_RCONTROL = 0xA3;
    public const int VK_LMENU = 0xA4;
    public const int VK_RMENU = 0xA5;
    public const int VK_LWIN = 0x5B;
    public const int VK_RWIN = 0x5C;
    public const int VK_CAPITAL = 0x14;

    /// <summary>Virtual keys a low-level hook reports for the given name. Empty when the name is unknown.</summary>
    public static IReadOnlyList<int> Parse(string? name) => (name ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "shift" => [VK_LSHIFT, VK_RSHIFT, VK_SHIFT],
        "leftshift" or "lshift" => [VK_LSHIFT],
        "rightshift" or "rshift" => [VK_RSHIFT],
        "ctrl" or "control" => [VK_LCONTROL, VK_RCONTROL, VK_CONTROL],
        "leftctrl" or "lctrl" => [VK_LCONTROL],
        "rightctrl" or "rctrl" => [VK_RCONTROL],
        "alt" => [VK_LMENU, VK_RMENU, VK_MENU],
        "leftalt" or "lalt" => [VK_LMENU],
        "rightalt" or "ralt" or "altgr" => [VK_RMENU],
        "win" or "windows" => [VK_LWIN, VK_RWIN],
        "capslock" or "caps" => [VK_CAPITAL],
        "" => [],
        var other => Enum.TryParse<Key>(other, ignoreCase: true, out var key) && KeyInterop.VirtualKeyFromKey(key) is int vk and > 0 ? [vk] : [],
    };

    /// <summary>The generic modifier VK (VK_SHIFT/VK_CONTROL/VK_MENU) for side-specific codes, or the code itself.</summary>
    public static int Generic(int vk) => vk switch
    {
        VK_LSHIFT or VK_RSHIFT => VK_SHIFT,
        VK_LCONTROL or VK_RCONTROL => VK_CONTROL,
        VK_LMENU or VK_RMENU => VK_MENU,
        _ => vk,
    };

    /// <summary>Extended-key flag required when re-injecting right-hand modifiers.</summary>
    public static bool IsExtended(int vk) => vk is VK_RCONTROL or VK_RMENU or VK_LWIN or VK_RWIN;
}

/// <summary>Which wheel each tap key opens. Built from settings; immutable so the hook can read it lock-free.</summary>
public sealed class HotkeyMap
{
    private readonly Dictionary<int, WheelKind> _byVk = [];

    public HotkeyMap(string convertKey, string toolsKey, string actionsKey)
    {
        // Later entries never override earlier ones, so a misconfigured duplicate keeps Convert working.
        Add(convertKey, WheelKind.Convert);
        Add(toolsKey, WheelKind.Tools);
        Add(actionsKey, WheelKind.Actions);
    }

    public static HotkeyMap Default { get; } = new("Shift", "Ctrl", "Alt");

    public bool TryGet(int vk, out WheelKind kind) => _byVk.TryGetValue(vk, out kind);

    /// <summary>Names that map to overlapping keys (for the conflict warning in Settings).</summary>
    public static IReadOnlyList<string> Conflicts(string convertKey, string toolsKey, string actionsKey)
    {
        var all = new[] { convertKey, toolsKey, actionsKey };
        var conflicts = new List<string>();
        for (int i = 0; i < all.Length; i++)
        {
            for (int j = i + 1; j < all.Length; j++)
            {
                if (HotkeyKeys.Parse(all[i]).Intersect(HotkeyKeys.Parse(all[j])).Any())
                {
                    conflicts.Add($"{all[i]} / {all[j]}");
                }
            }
        }

        return conflicts;
    }

    private void Add(string name, WheelKind kind)
    {
        foreach (var vk in HotkeyKeys.Parse(name))
        {
            _byVk.TryAdd(vk, kind);
        }
    }
}
