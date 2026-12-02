using System.Reflection;
using DZA.Core.Logging;

namespace DZA.Shell;

internal static class BuildInfo
{
    public const string GitHubOwner = "themagiccard292-cmd";
    public const string GitHubRepo = "DZAWinMac-Releases";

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

    public static IReadOnlyList<DZA.Core.Update.TrustedKey> LoadTrustedUpdateKeys(DZA.Core.Logging.IDiagnosticLog log)
    {
        using var stream = typeof(BuildInfo).Assembly.GetManifestResourceStream("update-public-keys.txt");
        if (stream is null)
        {
            return [];
        }
        using var reader = new StreamReader(stream);
        var keys = DZA.Core.Update.TrustedKeys.Parse(reader.ReadToEnd().Split('\n'), out var problems);
        foreach (var p in problems)
        {
            log.Warn("update", p);
        }
        return keys;
    }
}
