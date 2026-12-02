using DZA.Core.IO;
using DZA.Core.Logging;
using DZA.Core.Paths;

namespace DZA.Core.Tests;

public class LoggingAndPathTests
{
    [Fact]
    public void Log_rotates_when_size_cap_is_hit_and_keeps_bounded_files()
    {
        using var d = new TempDir();
        var log = new FileDiagnosticLog(d.Path, "dza", maxBytes: 600, keepFiles: 3);
        for (var i = 0; i < 100; i++) log.Info("t", new string('x', 80));
        var files = Directory.GetFiles(d.Path, "dza*.log");
        Assert.InRange(files.Length, 2, 3);
    }

    [Fact]
    public void Log_never_throws_even_when_directory_is_unusable()
    {
        var log = new FileDiagnosticLog("/proc/definitely/not/writable", "dza");
        log.Error("t", "msg", new InvalidOperationException("x"));
    }

    [Fact]
    public void Atomic_write_replaces_content_and_leaves_no_temp_files()
    {
        using var d = new TempDir();
        var f = d.File("a.json");
        AtomicFile.WriteAllText(f, "one");
        AtomicFile.WriteAllText(f, "two");
        Assert.Equal("two", File.ReadAllText(f));
        Assert.Single(Directory.GetFiles(d.Path));
    }

    [Fact]
    public void Data_directory_is_separate_from_any_install_directory()
    {
        var p = new AppPaths(Path.Combine(Path.GetTempPath(), "x", AppPaths.DataFolderName));
        Assert.EndsWith("DZAWinMacData", p.Root);
        Assert.StartsWith(p.Root, p.JournalFile);
    }
}
