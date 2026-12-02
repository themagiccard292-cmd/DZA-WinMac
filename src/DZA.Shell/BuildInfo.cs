using System.Reflection;

namespace DZA.Shell;

internal static class BuildInfo
{
    public const string GitHubOwner = "themagiccard292-cmd";
    public const string GitHubRepo = "DZA-WinMac";

    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var info = typeof(BuildInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(info))
        {
            return "0.0.0";
        }
        var plus = info.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? info[..plus] : info;
    }

    public static IReadOnlyList<string> LoadTrustedUpdateKeys()
    {
        using var stream = typeof(BuildInfo).Assembly.GetManifestResourceStream("update-public-keys.txt");
        if (stream is null)
        {
            return [];
        }
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd()
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => !l.StartsWith('#'))
            .ToList();
    }
}
