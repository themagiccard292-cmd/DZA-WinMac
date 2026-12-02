using DZA.Core.Update;

namespace DZA.Core.Tests;

public class UpdateScheduleTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);

    [Fact]
    public void Healthy_state_uses_the_normal_interval_within_jitter()
    {
        var d = UpdateSchedule.NextDelay(Interval, 0, 0.5, Now);
        Assert.InRange(d.TotalMinutes, 13.5, 16.5);
    }

    [Fact]
    public void Failures_back_off_exponentially_but_never_beyond_the_cap()
    {
        var d1 = UpdateSchedule.NextDelay(Interval, 1, 0.5, Now);
        var d2 = UpdateSchedule.NextDelay(Interval, 2, 0.5, Now);
        var d9 = UpdateSchedule.NextDelay(Interval, 9, 0.5, Now);
        Assert.True(d2 > d1);
        Assert.True(d9 <= TimeSpan.FromHours(6) * 1.1);
    }

    [Fact]
    public void Rate_limit_reset_is_always_respected()
    {
        var reset = Now.AddMinutes(50);
        var d = UpdateSchedule.NextDelay(Interval, 0, 0.5, Now, reset);
        Assert.True(Now + d >= reset);
    }

    [Fact]
    public void Past_rate_limit_reset_is_ignored_and_delay_has_a_floor()
    {
        var d = UpdateSchedule.NextDelay(TimeSpan.FromSeconds(1), 0, 0.5, Now, Now.AddMinutes(-5));
        Assert.True(d >= TimeSpan.FromSeconds(30));
    }
}

public class StartupHealthTests
{
    [Fact]
    public void Healthy_runs_never_trigger_a_crash_loop()
    {
        using var d = new TempDir();
        var t = new StartupHealthTracker(d.File("h.json"));
        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(StartupVerdict.Normal, t.RecordStart("1.0.0"));
            t.MarkHealthy();
        }
    }

    [Fact]
    public void Three_unhealthy_starts_of_the_same_version_is_a_crash_loop_and_marks_it_bad()
    {
        using var d = new TempDir();
        var t = new StartupHealthTracker(d.File("h.json"));
        Assert.Equal(StartupVerdict.Normal, t.RecordStart("2.0.0"));      // never marked healthy (crashed)
        Assert.Equal(StartupVerdict.Normal, t.RecordStart("2.0.0"));      // 1
        Assert.Equal(StartupVerdict.Normal, t.RecordStart("2.0.0"));      // 2
        Assert.Equal(StartupVerdict.CrashLoop, t.RecordStart("2.0.0"));   // 3
        Assert.True(t.IsKnownBad("2.0.0"));
    }

    [Fact]
    public void A_new_version_gets_a_fresh_start()
    {
        using var d = new TempDir();
        var t = new StartupHealthTracker(d.File("h.json"));
        for (var i = 0; i < 5; i++) t.RecordStart("2.0.0");
        Assert.Equal(StartupVerdict.Normal, t.RecordStart("2.0.1"));
    }

    [Fact]
    public void Corrupt_health_file_is_tolerated()
    {
        using var d = new TempDir();
        Directory.CreateDirectory(d.Path);
        File.WriteAllText(d.File("h.json"), "garbage");
        Assert.Equal(StartupVerdict.Normal, new StartupHealthTracker(d.File("h.json")).RecordStart("1.0.0"));
    }
}
