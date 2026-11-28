using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Ciranda.Core.Settings;

/// <summary>Loads, migrates and atomically saves <see cref="CirandaSettings"/>.</summary>
public sealed class SettingsStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>Migrations indexed by the version they upgrade FROM. Each receives the raw JSON and mutates it in place.</summary>
    private static readonly SortedDictionary<int, Action<JsonObject>> Migrations = new()
    {
        // v0 (pre-release prototype): flat "hotkey" string and "accent" field.
        [0] = json =>
        {
            if (json["hotkey"] is JsonValue hk)
            {
                json["hotkeys"] = new JsonObject { ["globalHotkey"] = hk.GetValue<string>() };
                json.Remove("hotkey");
            }

            if (json["accent"] is JsonValue accent)
            {
                json["appearance"] = new JsonObject { ["accentColor"] = accent.GetValue<string>() };
                json.Remove("accent");
            }
        },
    };

    private readonly ILogger<SettingsStore>? _logger;
    private readonly Lock _gate = new();

    public SettingsStore(string filePath, ILogger<SettingsStore>? logger = null)
    {
        FilePath = filePath;
        _logger = logger;
    }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Ciranda", "settings.json");

    public string FilePath { get; }

    /// <summary>Loads settings, migrating older schemas. A corrupt file is backed up and replaced by defaults.</summary>
    public CirandaSettings Load()
    {
        lock (_gate)
        {
            if (!File.Exists(FilePath))
            {
                return new CirandaSettings();
            }

            try
            {
                string text = File.ReadAllText(FilePath);
                var settings = Parse(text, out bool migrated);
                if (migrated)
                {
                    _logger?.LogInformation("Settings migrated to schema v{Version}", CirandaSettings.CurrentSchemaVersion);
                    SaveUnlocked(settings);
                }

                return settings;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
            {
                string backup = FilePath + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}";
                _logger?.LogError(ex, "Settings file is corrupt; backing it up to {Backup} and using defaults", backup);
                try
                {
                    File.Copy(FilePath, backup, overwrite: true);
                }
                catch (IOException)
                {
                }

                return new CirandaSettings();
            }
        }
    }

    /// <summary>Parses settings JSON of any known schema version.</summary>
    public static CirandaSettings Parse(string json, out bool migrated)
    {
        var node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
            as JsonObject ?? throw new JsonException("Settings root must be an object.");
        int version = node["schemaVersion"]?.GetValue<int>() ?? 0;
        if (version > CirandaSettings.CurrentSchemaVersion)
        {
            // Written by a newer Ciranda: read what we understand, keep going.
            migrated = false;
            return node.Deserialize<CirandaSettings>(JsonOptions) ?? new CirandaSettings();
        }

        migrated = version < CirandaSettings.CurrentSchemaVersion;
        foreach (var (from, migrate) in Migrations)
        {
            if (from >= version && from < CirandaSettings.CurrentSchemaVersion)
            {
                migrate(node);
            }
        }

        node["schemaVersion"] = CirandaSettings.CurrentSchemaVersion;
        return node.Deserialize<CirandaSettings>(JsonOptions) ?? new CirandaSettings();
    }

    public void Save(CirandaSettings settings)
    {
        lock (_gate)
        {
            SaveUnlocked(settings);
        }
    }

    private void SaveUnlocked(CirandaSettings settings)
    {
        settings.SchemaVersion = CirandaSettings.CurrentSchemaVersion;
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temp, FilePath, overwrite: true);
    }
}
