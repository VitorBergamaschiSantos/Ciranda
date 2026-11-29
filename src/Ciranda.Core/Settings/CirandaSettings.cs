using System.Text.Json;
using System.Text.Json.Serialization;
using Ciranda.Core.Output;

namespace Ciranda.Core.Settings;

/// <summary>User settings persisted to %APPDATA%\Ciranda\settings.json. Bump <see cref="CurrentSchemaVersion"/> and add a migration when the shape changes.</summary>
public sealed class CirandaSettings
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public GeneralSettings General { get; set; } = new();

    public HotkeySettings Hotkeys { get; set; } = new();

    public AppearanceSettings Appearance { get; set; } = new();

    public OutputSettings Output { get; set; } = new();

    public QualitySettings Quality { get; set; } = new();

    public EngineSettings Engines { get; set; } = new();

    public PerformanceSettings Performance { get; set; } = new();

    public ShelfSettings Shelf { get; set; } = new();

    /// <summary>Last options chosen in each tool window, keyed by "category/tool".</summary>
    public Dictionary<string, JsonElement> ToolMemory { get; set; } = [];

    public CirandaSettings Clone() =>
        JsonSerializer.Deserialize<CirandaSettings>(JsonSerializer.Serialize(this, SettingsStore.JsonOptions), SettingsStore.JsonOptions)!;
}

public enum ThemePreference
{
    System,
    Light,
    Dark,
}

public sealed class GeneralSettings
{
    public bool StartWithWindows { get; set; } = true;

    /// <summary>"system", "pt-BR" or "en".</summary>
    public string Language { get; set; } = "system";

    public ThemePreference Theme { get; set; } = ThemePreference.System;

    public bool FirstRunCompleted { get; set; }

    /// <summary>Warn when running elevated (UIPI blocks drags from Explorer).</summary>
    public bool WarnWhenElevated { get; set; } = true;

    public NotificationMode Notifications { get; set; } = NotificationMode.LongTasksAndErrors;
}

public sealed class HotkeySettings
{
    /// <summary>Tap key for the Convert wheel ("Shift", "Ctrl", "Alt", "Win", "CapsLock", or a key name).</summary>
    public string ConvertKey { get; set; } = "Shift";

    public string ToolsKey { get; set; } = "Ctrl";

    public string ActionsKey { get; set; } = "Alt";

    /// <summary>Maximum press duration counted as a tap.</summary>
    public int TapTimeoutMs { get; set; } = 400;

    /// <summary>Global shortcut that opens the wheel for the Explorer selection.</summary>
    public string GlobalHotkey { get; set; } = "Ctrl+Alt+Space";

    public bool Paused { get; set; }

    /// <summary>The shortcut we already told the user is taken by another app (so the warning shows once).</summary>
    public string? TakenWarningShownFor { get; set; }
}

public enum WheelSize
{
    Small,
    Medium,
    Large,
}

/// <summary>Visual style of the wheel.</summary>
public enum WheelStyle
{
    /// <summary>Soft, light "neumorphic" relief.</summary>
    Neumorphic,

    /// <summary>Translucent frosted glass with specular highlights (Frutiger Aero / modern mobile look).</summary>
    Glass,

    /// <summary>Clear "liquid" glass: the screen behind stays sharp and bends at the rims (refraction), like recent iOS.</summary>
    Liquid,
}

public enum NotificationMode
{
    Always,

    /// <summary>Only for jobs that took longer than a few seconds, and for failures.</summary>
    LongTasksAndErrors,
    Never,
}

public enum AnimationPreference
{
    /// <summary>Follow Windows "Show animations".</summary>
    System,
    Full,
    Reduced,
}

public sealed class AppearanceSettings
{
    /// <summary>Null = Windows accent color; otherwise "#RRGGBB".</summary>
    public string? AccentColor { get; set; }

    public WheelSize WheelSize { get; set; } = WheelSize.Medium;

    public WheelStyle WheelStyle { get; set; } = WheelStyle.Neumorphic;

    /// <summary>Convert wheel: each target format has its own colour (DOCX blue, XLSX green…) instead of the accent.</summary>
    public bool FormatColors { get; set; } = true;

    public AnimationPreference Animations { get; set; } = AnimationPreference.System;
}

public enum OutputLocation
{
    NextToOriginal,
    FixedFolder,
    AskEveryTime,
}

public sealed class OutputSettings
{
    public OutputLocation Location { get; set; } = OutputLocation.NextToOriginal;

    public string? FixedFolder { get; set; }

    public ConflictStyle ConflictStyle { get; set; } = ConflictStyle.Parenthesized;

    /// <summary>Recent destinations for "Mover", most recent first.</summary>
    public List<string> RecentMoveFolders { get; set; } = [];
}

public sealed class QualitySettings
{
    public int JpegQuality { get; set; } = 90;

    public int WebpQuality { get; set; } = 85;

    public int AvifQuality { get; set; } = 60;

    public int HeicQuality { get; set; } = 80;

    /// <summary>x264 CRF for conversions (lower = better).</summary>
    public int VideoCrf { get; set; } = 23;

    public int AudioBitrateKbps { get; set; } = 192;
}

public sealed class EngineSettings
{
    /// <summary>Optional overrides; null means auto-detect (bundled → system).</summary>
    public string? FfmpegPath { get; set; }

    public string? PandocPath { get; set; }

    public string? QpdfPath { get; set; }

    public string? LibreOfficePath { get; set; }

    /// <summary>Use Microsoft Office before LibreOffice when both exist.</summary>
    public bool PreferOffice { get; set; } = true;
}

public sealed class PerformanceSettings
{
    /// <summary>0 = cores / 2.</summary>
    public int MaxParallelJobs { get; set; }

    /// <summary>Zip-bomb guard: maximum total uncompressed size when extracting or re-packing archives.</summary>
    public long ArchiveMaxUncompressedMegabytes { get; set; } = 8192;
}

public enum TerminalPreference
{
    WindowsTerminal,
    PowerShell7,
    WindowsPowerShell,
    CommandPrompt,
}

public sealed class ShelfSettings
{
    public TerminalPreference Terminal { get; set; } = TerminalPreference.WindowsTerminal;

    /// <summary>"none", "left" or "right".</summary>
    public string DockEdge { get; set; } = "right";

    /// <summary>Top of the docked shelf as a fraction of the work area height.</summary>
    public double DockPosition { get; set; } = 0.3;

    [JsonIgnore]
    public bool IsDocked => DockEdge != "none";
}
