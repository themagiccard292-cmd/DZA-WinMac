namespace DZA.Shell;

/// <summary>
/// Seams used ONLY by the automated update/rollback tests. Every one requires DZA_ALLOW_TEST_HOOKS=1 in the process
/// environment. None of them bypasses signature verification, the rollback logic or any recovery path.
/// </summary>
internal static class TestHooks
{
    public static bool Enabled { get; } = Environment.GetEnvironmentVariable("DZA_ALLOW_TEST_HOOKS") == "1";

    public static int HealthySeconds { get; } =
        Enabled && int.TryParse(Environment.GetEnvironmentVariable("DZA_TEST_HEALTHY_SECONDS"), out var s) && s is > 0 and < 600 ? s : 60;
}
