using DZA.Core.Animation;
using DZA.Core.Changes;
using DZA.Core.Configuration;
using DZA.Core.Lifecycle;
using DZA.Core.Logging;
using DZA.Core.Transactions;

namespace DZA.Core.Tests;

public class TaskbarChangeTests
{
    /// <summary>Fake taskbar whose state changes only after N reads, like Explorer's async update.</summary>
    private sealed class FakeTaskbar(int initial, int readsUntilApplied = 0, bool ignoreWrites = false) : ITaskbarStateAccessor
    {
        private int _current = initial;
        private int _pending = initial;
        private int _reads;
        public int Writes { get; private set; }

        public int GetState()
        {
            if (_reads++ >= readsUntilApplied) _current = _pending;
            return _current;
        }

        public void SetState(int state)
        {
            Writes++;
            if (ignoreWrites) return;
            _pending = state;
            _reads = 0;
        }
    }

    private static TaskbarAutoHideChange Change(FakeTaskbar t) =>
        new(t, TimeSpan.FromMilliseconds(500), _ => { });

    [Theory]
    [InlineData(0)]   // autohide off, not always-on-top
    [InlineData(2)]   // autohide off, always on top (Windows default)
    [InlineData(1)]   // already autohide
    [InlineData(3)]
    public void Restores_the_exact_original_flags_not_an_assumed_default(int original)
    {
        using var d = new TempDir();
        var tb = new FakeTaskbar(original);
        var journal = new ChangeJournal(d.File("j.json"), NullDiagnosticLog.Instance);
        var change = Change(tb);

        journal.Apply(change);
        Assert.Equal(original | 1, tb.GetState());

        Assert.True(journal.Restore(change));
        Assert.Equal(original, tb.GetState());
    }

    [Fact]
    public void Tolerates_explorer_applying_the_change_asynchronously()
    {
        using var d = new TempDir();
        var tb = new FakeTaskbar(2, readsUntilApplied: 5);
        var journal = new ChangeJournal(d.File("j.json"), NullDiagnosticLog.Instance);
        journal.Apply(Change(tb));
        Assert.Equal(3, tb.GetState());
    }

    [Fact]
    public void Unverifiable_change_is_rolled_back_and_reported()
    {
        using var d = new TempDir();
        var tb = new FakeTaskbar(2, ignoreWrites: true);
        var journal = new ChangeJournal(d.File("j.json"), NullDiagnosticLog.Instance);
        Assert.Throws<ChangeFailedException>(() => journal.Apply(Change(tb)));
        Assert.Equal(2, tb.GetState());
    }

    [Fact]
    public async Task Component_in_compatibility_mode_never_touches_the_taskbar()
    {
        using var d = new TempDir();
        var tb = new FakeTaskbar(2);
        var journal = new ChangeJournal(d.File("j.json"), NullDiagnosticLog.Instance);
        var c = new TaskbarComponent(TaskbarMode.Compatibility, journal, Change(tb), NullDiagnosticLog.Instance);
        await c.EnableAsync(default);
        Assert.Equal(0, tb.Writes);
        Assert.False(journal.HasPending);
    }

    [Fact]
    public async Task Full_toggle_cycle_through_the_controller_restores_the_taskbar()
    {
        using var d = new TempDir();
        var tb = new FakeTaskbar(2);
        var journal = new ChangeJournal(d.File("j.json"), NullDiagnosticLog.Instance);
        var c = new TaskbarComponent(TaskbarMode.AutoHide, journal, Change(tb), NullDiagnosticLog.Instance);
        using var shell = new ShellController([c], NullDiagnosticLog.Instance);

        for (var i = 0; i < 10; i++)
        {
            Assert.True((await shell.EnableAsync()).Success);
            Assert.Equal(3, tb.GetState());
            await shell.DisableAsync();
            Assert.Equal(2, tb.GetState());
            Assert.False(journal.HasPending);
        }
    }

    [Fact]
    public async Task Failed_hide_degrades_to_compatibility_instead_of_failing_activation()
    {
        using var d = new TempDir();
        var tb = new FakeTaskbar(2, ignoreWrites: true);
        var journal = new ChangeJournal(d.File("j.json"), NullDiagnosticLog.Instance);
        var c = new TaskbarComponent(TaskbarMode.AutoHide, journal, Change(tb), NullDiagnosticLog.Instance);
        using var shell = new ShellController([c], NullDiagnosticLog.Instance);

        var r = await shell.EnableAsync();
        Assert.True(r.Success);
        Assert.Equal(["Taskbar"], r.SkippedComponents);
    }
}

public class SpringTests
{
    [Fact]
    public void Converges_to_target_and_settles()
    {
        var s = new Spring(0) { Target = 1 };
        for (var i = 0; i < 600 && !s.IsSettled(); i++) s.Step(1.0 / 120);
        Assert.True(s.IsSettled());
        Assert.InRange(s.Value, 0.999, 1.001);
    }

    [Fact]
    public void Underdamped_spring_overshoots_critically_damped_does_not()
    {
        var bouncy = new Spring(0) { Target = 1 };
        var critical = new Spring(0) { Target = 1 };
        double maxBouncy = 0, maxCritical = 0;
        for (var i = 0; i < 400; i++)
        {
            bouncy.Step(1.0 / 120, 380, 0.5);
            critical.Step(1.0 / 120, 380, 1.0);
            maxBouncy = Math.Max(maxBouncy, bouncy.Value);
            maxCritical = Math.Max(maxCritical, critical.Value);
        }
        Assert.True(maxBouncy > 1.05);
        Assert.True(maxCritical <= 1.001);
    }

    [Fact]
    public void Result_is_independent_of_frame_rate_and_stable_after_a_long_stall()
    {
        var a = new Spring(0) { Target = 1 };
        var b = new Spring(0) { Target = 1 };
        for (var i = 0; i < 60; i++) a.Step(1.0 / 60);
        for (var i = 0; i < 240; i++) b.Step(1.0 / 240);
        Assert.InRange(Math.Abs(a.Value - b.Value), 0, 0.01);

        var stalled = new Spring(0) { Target = 1 };
        stalled.Step(30.0); // 30 s hitch is clamped, must not explode
        Assert.True(double.IsFinite(stalled.Value) && Math.Abs(stalled.Value) < 5);
    }
}

public class TaskbarSafetyTests
{
    private sealed class Tb : ITaskbarStateAccessor
    {
        public int State { get; set; } = 2;
        public int GetState() => State;
        public void SetState(int state) => State = state;
    }

    [Fact]
    public async Task Taskbar_is_never_hidden_when_the_recovery_watchdog_is_not_armed()
    {
        using var d = new TempDir();
        var tb = new Tb();
        var journal = new ChangeJournal(d.File("j.json"), NullDiagnosticLog.Instance);
        var c = new TaskbarComponent(TaskbarMode.AutoHide, journal,
            new TaskbarAutoHideChange(tb, TimeSpan.FromMilliseconds(100), _ => { }), NullDiagnosticLog.Instance,
            recoveryIsArmed: () => false);
        using var shell = new ShellController([c], NullDiagnosticLog.Instance);

        var r = await shell.EnableAsync();

        Assert.True(r.Success);
        Assert.Equal(["Taskbar"], r.SkippedComponents);
        Assert.Equal(2, tb.State);          // untouched
        Assert.False(journal.HasPending);   // nothing recorded because nothing changed
    }
}
