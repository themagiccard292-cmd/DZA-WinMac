using System.Text.Json.Nodes;
using DZA.Core.Configuration;
using DZA.Core.Input;
using DZA.Core.Logging;

namespace DZA.Core.Tests;

public class ConfigTests
{
    private static ConfigStore Store(TempDir d, IReadOnlyList<IConfigMigration>? m = null) =>
        new(d.File("config.json"), d.File("backups"), NullDiagnosticLog.Instance, m);

    [Fact]
    public void Missing_file_gives_safe_defaults_with_documented_choices()
    {
        using var d = new TempDir();
        var r = Store(d).Load();
        Assert.Equal(ConfigLoadStatus.CreatedDefaults, r.Status);
        Assert.Equal(TaskbarMode.AutoHide, r.Config.Taskbar.Mode);      // approved default
        Assert.False(r.Config.Glass.DesktopSampling);                    // privacy: opt-in
        Assert.Equal(UpdateChannel.Stable, r.Config.Update.Channel);     // never silently less stable
        Assert.False(r.Config.General.StartWithWindows);                 // startup disabled by default
        Assert.Equal("Ctrl+Alt+Space", r.Config.Shortcuts.Spotlight);    // not Alt+Space
    }

    [Fact]
    public void Save_then_load_round_trips()
    {
        using var d = new TempDir();
        var s = Store(d);
        var c = AppConfig.Default with
        {
            General = new GeneralConfig { EnvironmentEnabled = true },
            Update = new UpdateConfig { Channel = UpdateChannel.Beta },
        };
        s.Save(c);
        var r = s.Load();
        Assert.Equal(ConfigLoadStatus.Loaded, r.Status);
        Assert.True(r.Config.General.EnvironmentEnabled);
        Assert.Equal(UpdateChannel.Beta, r.Config.Update.Channel);
    }

    [Fact]
    public void Corrupt_json_is_preserved_and_defaults_returned()
    {
        using var d = new TempDir();
        Directory.CreateDirectory(d.Path);
        File.WriteAllText(d.File("config.json"), "{ nope");
        var r = Store(d).Load();
        Assert.Equal(ConfigLoadStatus.RecoveredFromCorruption, r.Status);
        Assert.Single(Directory.GetFiles(d.File("backups"), "config.corrupt.*"));
    }

    [Fact]
    public void Unknown_enum_value_does_not_crash_load()
    {
        using var d = new TempDir();
        Directory.CreateDirectory(d.Path);
        File.WriteAllText(d.File("config.json"), """{"SchemaVersion":1,"Update":{"Channel":"Nightly"}}""");
        var r = Store(d).Load();
        Assert.Equal(ConfigLoadStatus.RecoveredFromCorruption, r.Status);
        Assert.Equal(UpdateChannel.Stable, r.Config.Update.Channel);
    }

    [Fact]
    public void Out_of_range_values_are_clamped_and_bad_shortcuts_reset()
    {
        using var d = new TempDir();
        Directory.CreateDirectory(d.Path);
        File.WriteAllText(d.File("config.json"),
            """{"SchemaVersion":1,"Glass":{"RefractionStrength":99},"Shortcuts":{"Spotlight":"Space"},"Update":{"CheckIntervalMinutes":0}}""");
        var r = Store(d).Load();
        Assert.Equal(2.0, r.Config.Glass.RefractionStrength);
        Assert.Equal("Ctrl+Alt+Space", r.Config.Shortcuts.Spotlight); // bare key refused
        Assert.Equal(5, r.Config.Update.CheckIntervalMinutes);
        Assert.NotEmpty(r.Notes);
    }

    [Fact]
    public void Newer_schema_is_not_overwritten()
    {
        using var d = new TempDir();
        Directory.CreateDirectory(d.Path);
        File.WriteAllText(d.File("config.json"), """{"SchemaVersion":99,"Future":true}""");
        var r = Store(d).Load();
        Assert.Equal(ConfigLoadStatus.NewerSchemaReadOnly, r.Status);
        Assert.False(r.CanSave);
        Assert.Contains("Future", File.ReadAllText(d.File("config.json")));
    }

    [Fact]
    public void Migration_chain_runs_and_keeps_a_backup()
    {
        // Prove the framework: simulate a v0 document by temporarily treating CurrentSchemaVersion=1 as the target.
        using var d = new TempDir();
        Directory.CreateDirectory(d.Path);
        File.WriteAllText(d.File("config.json"), """{"SchemaVersion":0,"General":{"OldName":"x"}}""");
        var r = Store(d, [new RenameMigration()]).Load();
        Assert.Equal(ConfigLoadStatus.Migrated, r.Status);
        Assert.Equal(1, r.Config.SchemaVersion);
        Assert.Equal("en-GB", r.Config.General.Language);
        Assert.Single(Directory.GetFiles(d.File("backups"), "config.schema0.*"));
    }

    private sealed class RenameMigration : IConfigMigration
    {
        public int FromVersion => 0;
        public void Migrate(JsonObject root) => root["General"] = new JsonObject { ["Language"] = "en-GB" };
    }

    [Fact]
    public void Import_rejects_garbage_and_newer_schema()
    {
        Assert.False(ConfigStore.TryImport("not json", out _, out var e1));
        Assert.NotEmpty(e1);
        Assert.False(ConfigStore.TryImport("""{"SchemaVersion":50}""", out _, out _));
        Assert.True(ConfigStore.TryImport(ConfigStore.Export(AppConfig.Default), out var ok, out _));
        Assert.Equal(AppConfig.Default.Taskbar.Mode, ok.Taskbar.Mode);
    }

    [Theory]
    [InlineData("Ctrl+Alt+Space", true)]
    [InlineData("ctrl + shift + f12", true)]
    [InlineData("Win+Alt+L", true)]
    [InlineData("Alt+Space", true)]
    [InlineData("Space", false)]
    [InlineData("Shift+A", false)]
    [InlineData("Ctrl+", false)]
    [InlineData("Ctrl+Alt", false)]
    [InlineData("Ctrl+A+B", false)]
    [InlineData("Ctrl+F25", false)]
    [InlineData("", false)]
    public void KeyChord_parsing_is_strict(string text, bool valid)
    {
        Assert.Equal(valid, KeyChord.TryParse(text, out _));
    }

    [Fact]
    public void KeyChord_maps_virtual_keys_and_round_trips()
    {
        Assert.True(KeyChord.TryParse("Ctrl+Alt+Shift+R", out var c));
        Assert.Equal(0x52, c.VirtualKey);
        Assert.Equal(KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift, c.Modifiers);
        Assert.Equal("Ctrl+Alt+Shift+R", c.Format());
        Assert.True(KeyChord.TryParse("Ctrl+F1", out var f));
        Assert.Equal(0x70, f.VirtualKey);
    }
}
