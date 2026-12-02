using DZA.Core.Lifecycle;
using DZA.Core.Logging;

namespace DZA.Core.Tests;

public class ShellControllerTests
{
    private sealed class Probe(string name, bool critical, bool failEnable = false) : IShellComponent
    {
        public List<string> Events { get; } = [];
        public int ActiveCount { get; private set; }
        public string Name => name;
        public bool IsCritical => critical;

        public Task EnableAsync(CancellationToken ct)
        {
            if (failEnable) throw new InvalidOperationException("enable failed");
            ActiveCount++;
            Events.Add("enable");
            return Task.CompletedTask;
        }

        public Task DisableAsync(CancellationToken ct)
        {
            if (ActiveCount > 0) ActiveCount--;
            Events.Add("disable");
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task Enable_then_disable_returns_to_windows_mode_and_disables_in_reverse()
    {
        var order = new List<string>();
        var a = new OrderProbe("a", order);
        var b = new OrderProbe("b", order);
        using var shell = new ShellController([a, b], NullDiagnosticLog.Instance);

        var result = await shell.EnableAsync();
        Assert.True(result.Success);
        Assert.Equal(ShellState.Active, shell.State);

        await shell.DisableAsync();
        Assert.Equal(ShellState.WindowsMode, shell.State);
        Assert.Equal(["enable a", "enable b", "disable b", "disable a"], order);
    }

    private sealed class OrderProbe(string name, List<string> order) : IShellComponent
    {
        public string Name => name;
        public bool IsCritical => true;
        public Task EnableAsync(CancellationToken ct) { order.Add("enable " + name); return Task.CompletedTask; }
        public Task DisableAsync(CancellationToken ct) { order.Add("disable " + name); return Task.CompletedTask; }
    }

    [Fact]
    public async Task Critical_failure_rolls_back_everything_already_enabled()
    {
        var a = new Probe("a", critical: true);
        var bad = new Probe("bad", critical: true, failEnable: true);
        var c = new Probe("c", critical: true);
        using var shell = new ShellController([a, bad, c], NullDiagnosticLog.Instance);

        var result = await shell.EnableAsync();

        Assert.False(result.Success);
        Assert.Equal("bad", result.FailedComponent);
        Assert.Equal(ShellState.WindowsMode, shell.State);
        Assert.Equal(0, a.ActiveCount);
        Assert.Equal(0, c.ActiveCount);
        Assert.Empty(c.Events); // never reached
    }

    [Fact]
    public async Task Non_critical_failure_is_skipped_and_reported()
    {
        var a = new Probe("a", critical: true);
        var widgets = new Probe("widgets", critical: false, failEnable: true);
        using var shell = new ShellController([a, widgets], NullDiagnosticLog.Instance);

        var result = await shell.EnableAsync();

        Assert.True(result.Success);
        Assert.Equal(["widgets"], result.SkippedComponents);
        Assert.Equal(ShellState.Active, shell.State);
        Assert.Equal(1, a.ActiveCount);
    }

    [Fact]
    public async Task Repeated_toggling_never_duplicates_or_leaks_components()
    {
        var a = new Probe("a", true);
        using var shell = new ShellController([a], NullDiagnosticLog.Instance);

        for (var i = 0; i < 50; i++)
        {
            await shell.EnableAsync();
            await shell.EnableAsync(); // double-enable must be a no-op
            Assert.Equal(1, a.ActiveCount);
            await shell.DisableAsync();
            await shell.DisableAsync(); // double-disable must be a no-op
            Assert.Equal(0, a.ActiveCount);
        }
        Assert.Equal(ShellState.WindowsMode, shell.State);
    }

    [Fact]
    public async Task Concurrent_toggles_are_serialised()
    {
        var a = new Probe("a", true);
        using var shell = new ShellController([a], NullDiagnosticLog.Instance);

        var tasks = Enumerable.Range(0, 20).Select(i => i % 2 == 0 ? shell.EnableAsync() : shell.DisableAsync());
        await Task.WhenAll(tasks);
        await shell.DisableAsync();

        Assert.Equal(0, a.ActiveCount);
        Assert.Equal(ShellState.WindowsMode, shell.State);
    }
}
