using DZA.Core.Update;

namespace DZA.Core.Tests;

public class RollbackTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dza-rb-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    public RollbackTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static UpdateTransaction Tx(UpdateTxState s = UpdateTxState.Applying, int attempts = 0, DateTimeOffset? updated = null) =>
        new() { FromVersion = "1.0.0", ToVersion = "1.1.0", State = s, RollbackAttempts = attempts, UpdatedUtc = updated ?? Now };

    [Fact]
    public void No_transaction_or_committed_transaction_means_nothing_to_do()
    {
        Assert.Equal(RollbackAction.None, RollbackPolicy.Decide(null, "1.0.0", 0, Now, true).Action);
        Assert.Equal(RollbackAction.None, RollbackPolicy.Decide(Tx(UpdateTxState.Committed), "1.1.0", 5, Now, true).Action);
        Assert.Equal(RollbackAction.None, RollbackPolicy.Decide(Tx(UpdateTxState.RolledBack), "1.0.0", 0, Now, true).Action);
    }

    [Fact]
    public void New_version_still_proving_itself_is_left_alone()
    {
        Assert.Equal(RollbackAction.None, RollbackPolicy.Decide(Tx(), "1.1.0", 1, Now.AddMinutes(1), true).Action);
    }

    [Fact]
    public void Repeated_unhealthy_starts_trigger_rollback()
    {
        var d = RollbackPolicy.Decide(Tx(), "1.1.0", RollbackPolicy.MaxUnhealthyStarts, Now.AddMinutes(1), true);
        Assert.Equal(RollbackAction.RollBack, d.Action);
    }

    [Fact]
    public void Never_becoming_healthy_in_time_triggers_rollback()
    {
        var d = RollbackPolicy.Decide(Tx(), "1.1.0", 0, Now + RollbackPolicy.HealthyWithin + TimeSpan.FromSeconds(1), true);
        Assert.Equal(RollbackAction.RollBack, d.Action);
    }

    [Fact]
    public void Without_a_known_good_package_the_user_is_put_in_safe_mode_not_trapped()
    {
        var d = RollbackPolicy.Decide(Tx(), "1.1.0", 3, Now, knownGoodAvailable: false);
        Assert.Equal(RollbackAction.EnterSafeMode, d.Action);
    }

    [Fact]
    public void Failed_rollback_stays_in_safe_mode()
    {
        Assert.Equal(RollbackAction.EnterSafeMode, RollbackPolicy.Decide(Tx(UpdateTxState.RollbackFailed), "1.1.0", 0, Now, true).Action);
    }

    [Fact]
    public void Rollback_in_progress_completes_when_old_version_runs()
    {
        Assert.Equal(RollbackAction.MarkRolledBack, RollbackPolicy.Decide(Tx(UpdateTxState.RollingBack), "1.0.0", 0, Now, true).Action);
    }

    [Fact]
    public void Rollback_that_did_not_take_effect_is_retried_then_gives_up()
    {
        Assert.Equal(RollbackAction.RollBack, RollbackPolicy.Decide(Tx(UpdateTxState.RollingBack, attempts: 1), "1.1.0", 0, Now, true).Action);
        Assert.Equal(RollbackAction.EnterSafeMode, RollbackPolicy.Decide(Tx(UpdateTxState.RollingBack, attempts: RollbackPolicy.MaxRollbackAttempts), "1.1.0", 0, Now, true).Action);
    }

    [Fact]
    public void Update_that_never_installed_is_cleared()
    {
        Assert.Equal(RollbackAction.ClearStale, RollbackPolicy.Decide(Tx(UpdateTxState.Staged), "1.0.0", 0, Now, true).Action);
        Assert.Equal(RollbackAction.ClearStale, RollbackPolicy.Decide(Tx(), "9.9.9", 0, Now, true).Action);
    }

    [Fact]
    public void Transaction_store_round_trips_and_survives_corruption()
    {
        var store = new UpdateTransactionStore(Path.Combine(_dir, "tx.json"));
        Assert.Null(store.Load());
        var saved = store.Save(Tx(UpdateTxState.Staged));
        Assert.Equal(UpdateTxState.Staged, store.Load()!.State);
        Assert.Equal(saved.Id, store.Load()!.Id);
        File.WriteAllText(store.FilePath, "{ not json");
        Assert.Null(store.Load());
        store.Clear();
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public void Known_good_is_preserved_verified_and_pruned()
    {
        var src = Path.Combine(_dir, "DZAWinMac-1.0.0-full.nupkg");
        File.WriteAllText(src, "package one");
        var store = new KnownGoodStore(Path.Combine(_dir, "kg"));
        Assert.Null(store.TryGet());

        var kg = store.Preserve(src, "1.0.0");
        Assert.Equal("1.0.0", store.TryGet()!.Version);
        Assert.True(File.Exists(kg.FilePath));

        var src2 = Path.Combine(_dir, "DZAWinMac-1.1.0-full.nupkg");
        File.WriteAllText(src2, "package two");
        store.Preserve(src2, "1.1.0");
        Assert.Equal("1.1.0", store.TryGet()!.Version);
        Assert.Single(Directory.GetFiles(Path.Combine(_dir, "kg"), "*.nupkg"));   // older one pruned
    }

    [Fact]
    public void Corrupted_known_good_is_not_trusted()
    {
        var src = Path.Combine(_dir, "p-1.0.0-full.nupkg");
        File.WriteAllText(src, "original");
        var store = new KnownGoodStore(Path.Combine(_dir, "kg"));
        var kg = store.Preserve(src, "1.0.0");
        File.WriteAllText(kg.FilePath, "tampered or truncated");
        Assert.Null(store.TryGet());
    }

    private static int CopyTree(string from, string to)
    {
        var n = 0;
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(f, dest);
            n++;
        }
        return n;
    }

    private string MakeAppFolder(string name, string content)
    {
        var dir = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.Combine(dir, "sub"));
        File.WriteAllText(Path.Combine(dir, "DZAWinMac.exe"), "exe " + content);
        File.WriteAllText(Path.Combine(dir, KnownGoodStore.AnchorFile), "dll " + content);
        File.WriteAllText(Path.Combine(dir, "sub", "lib.dll"), "lib " + content);
        return dir;
    }

    [Fact]
    public void Folder_snapshot_survives_the_live_folder_being_replaced_and_is_pruned()
    {
        var live = MakeAppFolder("current", "v1");
        var store = new KnownGoodStore(Path.Combine(_dir, "kg"));
        var kg = store.PreserveFolder(live, "1.0.0", CopyTree);
        Assert.True(kg.IsFolder);

        Directory.Delete(live, recursive: true);   // what the installer does to the old version
        var got = store.TryGet();
        Assert.NotNull(got);
        Assert.True(got!.IsFolder);
        Assert.Equal("1.0.0", got.Version);
        Assert.True(File.Exists(Path.Combine(got.FilePath, "sub", "lib.dll")));

        store.PreserveFolder(MakeAppFolder("current2", "v2"), "1.1.0", CopyTree);
        Assert.Equal("1.1.0", store.TryGet()!.Version);
        Assert.Single(Directory.GetDirectories(Path.Combine(_dir, "kg")));   // older snapshot pruned
    }

    [Theory]
    [InlineData("anchor")]
    [InlineData("missing")]
    [InlineData("truncated")]
    public void Damaged_folder_snapshot_is_not_trusted(string damage)
    {
        var store = new KnownGoodStore(Path.Combine(_dir, "kg"));
        var kg = store.PreserveFolder(MakeAppFolder("cur", "v1"), "1.0.0", CopyTree);
        switch (damage)
        {
            case "anchor": File.WriteAllText(Path.Combine(kg.FilePath, KnownGoodStore.AnchorFile), "dll v1"[..^1] + "X"); break;   // same size, different content
            case "missing": File.Delete(Path.Combine(kg.FilePath, "sub", "lib.dll")); break;
            default: File.WriteAllText(Path.Combine(kg.FilePath, "sub", "lib.dll"), "x"); break;
        }
        Assert.Null(store.TryGet());
    }

    [Fact]
    public void Config_snapshot_is_restored_on_rollback_and_the_newer_file_kept_aside()
    {
        var cfg = Path.Combine(_dir, "config.json");
        var backups = Path.Combine(_dir, "backups");
        File.WriteAllText(cfg, "{\"SchemaVersion\":1}");
        Assert.True(ConfigSnapshots.Take(cfg, backups, "1.0.0"));

        File.WriteAllText(cfg, "{\"SchemaVersion\":2}");   // the new version migrated the file
        Assert.True(ConfigSnapshots.RestoreForRollback(cfg, backups, "1.0.0", "1.1.0"));

        Assert.Equal("{\"SchemaVersion\":1}", File.ReadAllText(cfg));
        Assert.Equal("{\"SchemaVersion\":2}", File.ReadAllText(Path.Combine(backups, "from-failed-1.1.0.json")));
    }

    [Fact]
    public void Rollback_without_a_snapshot_leaves_settings_untouched()
    {
        var cfg = Path.Combine(_dir, "config.json");
        File.WriteAllText(cfg, "keep");
        Assert.False(ConfigSnapshots.RestoreForRollback(cfg, Path.Combine(_dir, "none"), "1.0.0", "1.1.0"));
        Assert.Equal("keep", File.ReadAllText(cfg));
    }
}

public class GuardPolicyTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
    private static UpdateTransaction Tx(UpdateTxState s) => new() { State = s, UpdatedUtc = T0 };

    [Fact]
    public void Guard_exits_when_the_update_is_settled_or_gone()
    {
        Assert.Equal(GuardAction.Exit, GuardPolicy.Decide(null, T0, false));
        foreach (var s in new[] { UpdateTxState.Committed, UpdateTxState.RolledBack, UpdateTxState.RollbackFailed })
        {
            Assert.Equal(GuardAction.Exit, GuardPolicy.Decide(Tx(s), T0.AddHours(1), false));
        }
    }

    [Fact]
    public void Guard_waits_while_the_new_version_is_running_normally()
    {
        Assert.Equal(GuardAction.Wait, GuardPolicy.Decide(Tx(UpdateTxState.Applying), T0.AddMinutes(1), installedAppRunning: false));
        Assert.Equal(GuardAction.Wait, GuardPolicy.Decide(Tx(UpdateTxState.Applying), T0.AddMinutes(10), installedAppRunning: true));
    }

    [Fact]
    public void Guard_rolls_back_when_the_new_version_died_without_committing()
    {
        var late = T0 + GuardPolicy.CrashGrace + TimeSpan.FromSeconds(1);
        Assert.Equal(GuardAction.RollBack, GuardPolicy.Decide(Tx(UpdateTxState.Applying), late, installedAppRunning: false));
    }

    [Fact]
    public void Guard_rolls_back_a_hung_new_version_at_the_deadline()
    {
        var late = T0 + GuardPolicy.Deadline + TimeSpan.FromSeconds(1);
        Assert.Equal(GuardAction.RollBack, GuardPolicy.Decide(Tx(UpdateTxState.Applying), late, installedAppRunning: true));
    }

    [Fact]
    public void Guard_gives_up_on_an_update_that_never_started_and_retries_a_stuck_rollback()
    {
        Assert.Equal(GuardAction.Exit, GuardPolicy.Decide(Tx(UpdateTxState.Staged), T0 + GuardPolicy.NeverAppliedAfter + TimeSpan.FromSeconds(1), false));
        Assert.Equal(GuardAction.RollBack, GuardPolicy.Decide(Tx(UpdateTxState.RollingBack), T0 + GuardPolicy.RollbackStuckAfter + TimeSpan.FromSeconds(1), false));
    }
}
