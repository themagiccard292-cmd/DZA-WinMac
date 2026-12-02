using System.Text.Json.Nodes;

namespace DZA.Core.Configuration;

/// <summary>A single forward-only schema migration operating on the raw JSON document.</summary>
public interface IConfigMigration
{
    /// <summary>The schema version this migration upgrades FROM. It upgrades to FromVersion + 1.</summary>
    int FromVersion { get; }

    void Migrate(JsonObject root);
}

public static class ConfigMigrations
{
    /// <summary>
    /// Registered migrations. Add a new entry here (and bump <see cref="AppConfig.CurrentSchemaVersion"/>)
    /// whenever the on-disk shape changes. Never edit an old migration.
    /// </summary>
    public static IReadOnlyList<IConfigMigration> All { get; } = [];

    public static int Apply(JsonObject root, int fromVersion, IReadOnlyList<IConfigMigration> migrations)
    {
        var version = fromVersion;
        while (version < AppConfig.CurrentSchemaVersion)
        {
            var step = migrations.FirstOrDefault(m => m.FromVersion == version)
                ?? throw new InvalidOperationException($"No migration registered from schema {version}.");
            step.Migrate(root);
            version++;
            root["SchemaVersion"] = version;
        }
        return version;
    }
}
