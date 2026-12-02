using DZA.Core.Logging;
using DZA.Core.Transactions;

namespace DZA.Core.Tests;

public class ChangeJournalTests
{
    [Fact]
    public void Apply_then_restore_returns_the_exact_original_value_and_removes_journal()
    {
        using var dir = new TempDir();
        var setting = new FakeSetting("taskbar.autohide", "original-state-7");
        var journal = new ChangeJournal(dir.File("j.json"), NullDiagnosticLog.Instance);

        journal.Apply(new FakeChange(setting, "hidden"));
        Assert.Equal("hidden", setting.Value);
        Assert.True(File.Exists(dir.File("j.json")));
        Assert.True(journal.HasPending);

        Assert.True(journal.Restore(new FakeRestorer(setting)));
        Assert.Equal("original-state-7", setting.Value);
        Assert.False(journal.HasPending);
        Assert.False(File.Exists(dir.File("j.json")));
    }

    [Fact]
    public void Failed_verification_rolls_back_immediately_and_throws()
    {
        using var dir = new TempDir();
        var setting = new FakeSetting("k", "orig");
        var journal = new ChangeJournal(dir.File("j.json"), NullDiagnosticLog.Instance);

        var ex = Assert.Throws<ChangeFailedException>(() => journal.Apply(new FakeChange(setting, "new") { VerifyFails = true }));
        Assert.Equal("k", ex.Kind);
        Assert.Equal("orig", setting.Value);
        Assert.False(journal.HasPending);
    }

    [Fact]
    public void Apply_that_throws_midway_is_rolled_back()
    {
        using var dir = new TempDir();
        var setting = new FakeSetting("k", "orig");
        var journal = new ChangeJournal(dir.File("j.json"), NullDiagnosticLog.Instance);

        Assert.Throws<ChangeFailedException>(() => journal.Apply(new FakeChange(setting, "new") { ApplyThrows = true }));
        Assert.Equal("orig", setting.Value);
    }

    [Fact]
    public void Failed_restore_keeps_the_entry_pending_so_recovery_can_retry()
    {
        using var dir = new TempDir();
        var setting = new FakeSetting("k", "orig");
        var journal = new ChangeJournal(dir.File("j.json"), NullDiagnosticLog.Instance);

        Assert.Throws<ChangeFailedException>(() =>
            journal.Apply(new FakeChange(setting, "new") { VerifyFails = true, RestoreFails = true }));

        Assert.True(journal.HasPending);
        Assert.Equal(JournalEntryState.RestoreFailed, journal.Pending[0].State);
    }

    [Fact]
    public void Crash_mid_apply_is_recoverable_from_the_journal_by_a_different_instance()
    {
        using var dir = new TempDir();
        var setting = new FakeSetting("taskbar.autohide", "user-original");
        var path = dir.File("j.json");

        var crashing = new ChangeJournal(path, NullDiagnosticLog.Instance);
        // Simulate the process dying inside Apply(): the journal was already flushed with state=Applying.
        Assert.Throws<ChangeFailedException>(() => crashing.Apply(new FakeChange(setting, "hidden")
        {
            ApplyThrows = true,
            RestoreFails = true, // rollback also "fails" because the process is gone
        }));
        setting.Value = "hidden"; // the OS-level change did land before death

        var recovery = new ChangeJournal(path, NullDiagnosticLog.Instance);
        Assert.True(recovery.HasPending);
        var report = recovery.RestoreAll([new FakeRestorer(setting)]);

        Assert.True(report.AllRestored);
        Assert.Equal("user-original", setting.Value);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Reapplying_does_not_overwrite_the_true_original()
    {
        using var dir = new TempDir();
        var setting = new FakeSetting("k", "TRUE-ORIGINAL");
        var journal = new ChangeJournal(dir.File("j.json"), NullDiagnosticLog.Instance);

        journal.Apply(new FakeChange(setting, "ours-1"));
        journal.Apply(new FakeChange(setting, "ours-2")); // captures "ours-1" but must keep TRUE-ORIGINAL

        journal.Restore(new FakeRestorer(setting));
        Assert.Equal("TRUE-ORIGINAL", setting.Value);
    }

    [Fact]
    public void RestoreAll_restores_in_reverse_order_and_reports_unknown_kinds_honestly()
    {
        using var dir = new TempDir();
        var a = new FakeSetting("a", "a0");
        var b = new FakeSetting("b", "b0");
        var journal = new ChangeJournal(dir.File("j.json"), NullDiagnosticLog.Instance);
        journal.Apply(new FakeChange(a, "a1"));
        journal.Apply(new FakeChange(b, "b1"));

        var report = journal.RestoreAll([new FakeRestorer(a)]); // no restorer for "b"

        Assert.False(report.AllRestored);
        Assert.Equal("b", report.Outcomes[0].Kind);   // reverse order: b first
        Assert.False(report.Outcomes[0].Restored);
        Assert.True(report.Outcomes[1].Restored);
        Assert.Equal("a0", a.Value);
    }

    [Fact]
    public void Corrupt_journal_is_preserved_not_deleted()
    {
        using var dir = new TempDir();
        Directory.CreateDirectory(dir.Path);
        File.WriteAllText(dir.File("j.json"), "{ not json");
        var journal = new ChangeJournal(dir.File("j.json"), NullDiagnosticLog.Instance);

        Assert.False(journal.HasPending);
        Assert.Contains(Directory.GetFiles(dir.Path), f => f.Contains(".corrupt."));
    }

    [Fact]
    public void Coordinator_does_not_touch_changes_owned_by_a_live_process()
    {
        using var dir = new TempDir();
        var setting = new FakeSetting("k", "orig");
        var path = dir.File("j.json");
        new ChangeJournal(path, NullDiagnosticLog.Instance).Apply(new FakeChange(setting, "new"));

        // Journal owner is THIS process; a second journal instance with a "live" probe must not recover.
        var other = new ChangeJournal(path, NullDiagnosticLog.Instance);
        var coordinator = new RecoveryCoordinator(other, [new FakeRestorer(setting)], new FakeProbe(alive: true), NullDiagnosticLog.Instance);

        Assert.False(coordinator.IsOrphaned());
        Assert.Equal("new", setting.Value);
    }

    [Fact]
    public void Coordinator_force_restores_even_when_owner_looks_alive()
    {
        using var dir = new TempDir();
        var setting = new FakeSetting("k", "orig");
        var path = dir.File("j.json");
        new ChangeJournal(path, NullDiagnosticLog.Instance).Apply(new FakeChange(setting, "new"));

        var coordinator = new RecoveryCoordinator(new ChangeJournal(path, NullDiagnosticLog.Instance),
            [new FakeRestorer(setting)], new FakeProbe(alive: true), NullDiagnosticLog.Instance);

        var report = coordinator.RecoverIfNeeded(force: true);
        Assert.True(report.AllRestored);
        Assert.Equal("orig", setting.Value);
    }
}
