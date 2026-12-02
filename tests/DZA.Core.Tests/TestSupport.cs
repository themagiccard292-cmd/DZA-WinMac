using DZA.Core.Transactions;

namespace DZA.Core.Tests;

/// <summary>Temp directory that cleans up after itself.</summary>
public sealed class TempDir : IDisposable
{
    public TempDir() => Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dza-tests-" + Guid.NewGuid().ToString("N"));
    public string Path { get; }
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch { /* ignore */ }
    }
}

/// <summary>In-memory fake of a Windows setting, so the journal protocol is testable on any OS.</summary>
public sealed class FakeSetting(string kind, string initial)
{
    public string Value { get; set; } = initial;
    public string Kind { get; } = kind;
}

public sealed class FakeChange(FakeSetting setting, string target) : IReversibleChange
{
    public bool ApplyThrows { get; init; }
    public bool VerifyFails { get; init; }
    public bool RestoreFails { get; init; }
    public Action? OnApply { get; init; }

    public string Kind => setting.Kind;
    public string Capture() => setting.Value;

    public void Apply()
    {
        OnApply?.Invoke();
        setting.Value = target;
        if (ApplyThrows) throw new InvalidOperationException("boom");
    }

    public bool Verify() => !VerifyFails && setting.Value == target;

    public bool Restore(string originalSnapshot)
    {
        if (RestoreFails) return false;
        setting.Value = originalSnapshot;
        return setting.Value == originalSnapshot;
    }
}

public sealed class FakeRestorer(FakeSetting setting) : IChangeRestorer
{
    public string Kind => setting.Kind;
    public bool Restore(string originalSnapshot)
    {
        setting.Value = originalSnapshot;
        return true;
    }
}

public sealed class FakeProbe(bool alive) : IProcessProbe
{
    public bool IsAlive(int pid, DateTimeOffset expectedStartUtc) => alive;
}
