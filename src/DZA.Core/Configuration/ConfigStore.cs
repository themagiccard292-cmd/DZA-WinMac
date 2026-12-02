using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using DZA.Core.IO;
using DZA.Core.Logging;

namespace DZA.Core.Configuration;

public enum ConfigLoadStatus
{
    /// <summary>Loaded normally.</summary>
    Loaded,

    /// <summary>No file existed; defaults were returned (file not written until Save).</summary>
    CreatedDefaults,

    /// <summary>Loaded after upgrading an older schema (a backup of the old file was kept).</summary>
    Migrated,

    /// <summary>File was unreadable; it was preserved aside and defaults were returned.</summary>
    RecoveredFromCorruption,

    /// <summary>File was written by a newer version; defaults used in memory, file left untouched.</summary>
    NewerSchemaReadOnly,
}

public sealed record ConfigLoadResult(
    AppConfig Config, ConfigLoadStatus Status, IReadOnlyList<string> Notes)
{
    /// <summary>False when saving would destroy data written by a newer version.</summary>
    public bool CanSave => Status != ConfigLoadStatus.NewerSchemaReadOnly;
}

public sealed class ConfigStore(string path, string backupDirectory, IDiagnosticLog log,
    IReadOnlyList<IConfigMigration>? migrations = null)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly IReadOnlyList<IConfigMigration> _migrations = migrations ?? ConfigMigrations.All;

    public ConfigLoadResult Load()
    {
        if (!File.Exists(path))
        {
            return new ConfigLoadResult(AppConfig.Default, ConfigLoadStatus.CreatedDefaults, []);
        }

        string text;
        try
        {
            text = File.ReadAllText(path);
        }
        catch (Exception ex)
        {
            log.Error("config", "Could not read configuration file.", ex);
            return new ConfigLoadResult(AppConfig.Default, ConfigLoadStatus.RecoveredFromCorruption,
                ["Configuration file could not be read; safe defaults are in use."]);
        }

        JsonObject? root;
        try
        {
            root = JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            }) as JsonObject;
        }
        catch (JsonException ex)
        {
            return Corrupt($"Configuration file is not valid JSON ({ex.Message}).", ex);
        }

        if (root is null)
        {
            return Corrupt("Configuration root is not a JSON object.", null);
        }

        var version = root["SchemaVersion"]?.GetValue<int>() ?? 1;
        var notes = new List<string>();
        var status = ConfigLoadStatus.Loaded;

        if (version > AppConfig.CurrentSchemaVersion)
        {
            notes.Add($"Configuration schema {version} is newer than this version supports ({AppConfig.CurrentSchemaVersion}). " +
                      "It will not be overwritten.");
            log.Warn("config", notes[0]);
            return new ConfigLoadResult(AppConfig.Default, ConfigLoadStatus.NewerSchemaReadOnly, notes);
        }

        try
        {
            if (version < AppConfig.CurrentSchemaVersion)
            {
                BackupExisting($"schema{version}");
                ConfigMigrations.Apply(root, version, _migrations);
                status = ConfigLoadStatus.Migrated;
                notes.Add($"Migrated configuration from schema {version} to {AppConfig.CurrentSchemaVersion}.");
            }

            var parsed = root.Deserialize<AppConfig>(Options)
                ?? throw new JsonException("Configuration deserialized to null.");
            var (sanitized, repairs) = ConfigValidator.Sanitize(parsed);
            notes.AddRange(repairs);
            foreach (var repair in repairs)
            {
                log.Warn("config", repair);
            }
            return new ConfigLoadResult(sanitized, status, notes);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
        {
            return Corrupt($"Configuration could not be interpreted ({ex.Message}).", ex);
        }
    }

    public void Save(AppConfig config)
    {
        var (sanitized, _) = ConfigValidator.Sanitize(config);
        AtomicFile.WriteAllText(path, JsonSerializer.Serialize(sanitized, Options));
    }

    /// <summary>Serialises configuration for export. Contains no secrets by construction.</summary>
    public static string Export(AppConfig config) => JsonSerializer.Serialize(config, Options);

    /// <summary>Parses and validates an imported configuration; never applies unvalidated input.</summary>
    public static bool TryImport(string json, out AppConfig config, out string error)
    {
        config = AppConfig.Default;
        error = string.Empty;
        try
        {
            var parsed = JsonSerializer.Deserialize<AppConfig>(json, Options);
            if (parsed is null)
            {
                error = "File is empty.";
                return false;
            }
            if (parsed.SchemaVersion > AppConfig.CurrentSchemaVersion)
            {
                error = "File was exported by a newer version.";
                return false;
            }
            config = ConfigValidator.Sanitize(parsed).Config;
            return true;
        }
        catch (JsonException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private ConfigLoadResult Corrupt(string message, Exception? ex)
    {
        log.Error("config", message, ex);
        string? preserved = null;
        try
        {
            preserved = BackupExisting("corrupt");
        }
        catch (Exception backupEx)
        {
            log.Error("config", "Could not preserve corrupt configuration.", backupEx);
        }
        var notes = new List<string> { message, "Safe defaults are in use." };
        if (preserved is not null)
        {
            notes.Add($"The original file was kept as {Path.GetFileName(preserved)}.");
        }
        return new ConfigLoadResult(AppConfig.Default, ConfigLoadStatus.RecoveredFromCorruption, notes);
    }

    private string? BackupExisting(string label)
    {
        if (!File.Exists(path))
        {
            return null;
        }
        Directory.CreateDirectory(backupDirectory);
        var target = Path.Combine(backupDirectory, $"config.{label}.{DateTime.UtcNow:yyyyMMddHHmmssfff}.json");
        File.Copy(path, target, overwrite: false);
        return target;
    }
}
