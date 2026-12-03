using DZA.Core.Dock;

namespace DZA.Core.Tests;

public class DockModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dza-dock-" + Guid.NewGuid().ToString("N"));

    public DockModelTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Directory.Delete(_dir, recursive: true);
        GC.SuppressFinalize(this);
    }

    private static DockApp App(string n) => DockApp.FromTarget(n, $@"C:\Apps\{n}.exe");
    private static RunningApp Run(string n) => new(DockApp.MakeId($@"C:\Apps\{n}.exe"), n, $@"C:\Apps\{n}.exe");

    [Fact]
    public void Pinned_apps_keep_their_order_and_running_unpinned_apps_follow()
    {
        var entries = DockModel.Merge([App("a"), App("b")], [Run("z"), Run("b")], null);
        Assert.Equal(["a", "b", "z"], entries.Select(e => e.App.Name));
        Assert.Equal([false, true, true], entries.Select(e => e.Running));
        Assert.Equal([true, true, false], entries.Select(e => e.Pinned));
    }

    [Fact]
    public void Matching_ignores_case_and_slash_style()
    {
        var pinned = DockApp.FromTarget("x", "C:/Apps/X.EXE");
        var running = new RunningApp(DockApp.MakeId(@"c:\apps\x.exe"), "x", @"c:\apps\x.exe");
        var e = DockModel.Merge([pinned], [running], null).Single();
        Assert.True(e.Running);
    }

    [Fact]
    public void Only_the_foreground_app_is_active()
    {
        var entries = DockModel.Merge([App("a"), App("b")], [Run("a"), Run("b")], DockApp.MakeId(@"C:\Apps\b.exe"));
        Assert.Equal([false, true], entries.Select(e => e.Active));
    }

    [Fact]
    public void Duplicates_collapse_and_the_list_is_capped()
    {
        var many = Enumerable.Range(0, 40).Select(i => Run("r" + i)).ToList();
        Assert.Equal(DockModel.MaxItems, DockModel.Merge([App("a"), App("a")], many, null).Count);
        Assert.Single(DockModel.Merge([App("a"), App("a")], [], null));
    }

    [Theory]
    [InlineData("a", 2, new[] { "b", "c", "a" })]
    [InlineData("c", 0, new[] { "c", "a", "b" })]
    [InlineData("b", 99, new[] { "a", "c", "b" })]
    [InlineData("b", -5, new[] { "b", "a", "c" })]
    [InlineData("nope", 1, new[] { "a", "b", "c" })]
    public void Reorder_moves_one_pinned_app_and_clamps(string name, int index, string[] expected)
    {
        var result = DockModel.Reorder([App("a"), App("b"), App("c")], DockApp.MakeId($@"C:\Apps\{name}.exe"), index);
        Assert.Equal(expected, result.Select(a => a.Name));
    }

    [Fact]
    public void Pin_is_idempotent_and_unpin_removes()
    {
        var pinned = DockModel.Pin(DockModel.Pin([], App("a")), App("a"));
        Assert.Single(pinned);
        Assert.Empty(DockModel.Unpin(pinned, pinned[0].Id));
    }

    [Fact]
    public void Defaults_only_include_apps_that_exist()
    {
        var list = DockModel.Defaults(p => p.EndsWith("notepad.exe", StringComparison.OrdinalIgnoreCase), @"C:\Windows", @"C:\PF86");
        Assert.Equal(["Notepad"], list.Select(a => a.Name));
    }

    [Fact]
    public void Store_round_trips_and_survives_corruption()
    {
        var store = new DockStore(Path.Combine(_dir, "dock.json"));
        Assert.Null(store.Load());
        store.Save([App("a"), App("b")]);
        Assert.Equal(["a", "b"], store.Load()!.Select(a => a.Name));
        File.WriteAllText(Path.Combine(_dir, "dock.json"), "{ nope");
        Assert.Null(store.Load());
    }
}
