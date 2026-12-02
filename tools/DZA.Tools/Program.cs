using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DZA.Core.Configuration;
using DZA.Core.Update;

namespace DZA.Tools;

/// <summary>
/// Release-engineering tool used by CI. Keeps all release logic in tested C# instead of shell scripts.
///   keygen        --purpose prod|dev --out-dir DIR    create an update-signing key pair (private key goes to a FILE, never stdout)
///   key-id        --public-key BASE64                 print the key id used for revocation
///   next-version  --channel stable|beta|developer [--repo DIR]
///   make-manifest --channel C --version V --packages DIR --out FILE [--notes-file F] [--release-url U] [--revoke-key-ids id1,id2]
///   sign          --manifest FILE --out FILE          private key is read from env DZA_UPDATE_SIGNING_KEY only
///   verify        --manifest FILE --sig FILE --channel C --keys-file FILE [--current V] [--require-purpose prod|dev]
/// </summary>
internal static class Program
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0)
            {
                Console.Error.WriteLine("usage: dza-tools <keygen|next-version|make-manifest|sign|verify> [options]");
                return 64;
            }
            var opts = ParseOptions(args.Skip(1).ToArray());
            return args[0] switch
            {
                "keygen" => KeyGen(opts),
                "key-id" => KeyId(opts),
                "next-version" => NextVersion(opts),
                "make-manifest" => MakeManifest(opts),
                "sign" => Sign(opts),
                "verify" => Verify(opts),
                _ => Fail($"unknown command '{args[0]}'"),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static Dictionary<string, string> ParseOptions(string[] args)
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal))
            {
                throw new ArgumentException($"unexpected argument '{args[i]}'");
            }
            d[args[i][2..]] = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : "true";
        }
        return d;
    }

    private static string Req(Dictionary<string, string> o, string key) =>
        o.TryGetValue(key, out var v) ? v : throw new ArgumentException($"missing --{key}");

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 64;
    }

    private static UpdateChannel ParseChannel(string text) =>
        Enum.TryParse<UpdateChannel>(text, ignoreCase: true, out var c) ? c : throw new ArgumentException($"bad channel '{text}'");

    private static KeyPurpose ParsePurpose(string text) => text.ToLowerInvariant() switch
    {
        "prod" or "production" => KeyPurpose.Production,
        "dev" or "development" => KeyPurpose.Development,
        _ => throw new ArgumentException("--purpose must be 'prod' or 'dev'"),
    };

    private static int KeyId(Dictionary<string, string> o)
    {
        Console.WriteLine(TrustedKeys.ComputeKeyId(Req(o, "public-key")));
        return 0;
    }

    private static int KeyGen(Dictionary<string, string> o)
    {
        var purpose = ParsePurpose(Req(o, "purpose"));
        var tag = purpose == KeyPurpose.Production ? "prod" : "dev";
        var dir = Req(o, "out-dir");
        Directory.CreateDirectory(dir);
        var (priv, pub) = ManifestSigner.GenerateKeyPair();
        var privPath = Path.Combine(dir, $"dza-update-{tag}.PRIVATE.b64");
        var pubPath = Path.Combine(dir, $"dza-update-{tag}.public.txt");
        File.WriteAllText(privPath, priv);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(privPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        var line = $"{tag} {pub}";
        File.WriteAllText(pubPath, line + Environment.NewLine);
        Console.WriteLine($"{purpose} signing key created. Key id: {TrustedKeys.ComputeKeyId(pub)}");
        Console.WriteLine("Add this line to src/DZA.Shell/Assets/update-public-keys.txt (public, safe to commit):");
        Console.WriteLine(line);
        Console.WriteLine();
        Console.WriteLine($"The PRIVATE key was written ONLY to this file (not printed anywhere): {privPath}");
        Console.WriteLine("Store its contents as the GitHub Actions environment secret DZA_UPDATE_SIGNING_KEY, keep an offline encrypted backup, then securely delete the file. Never commit it.");
        return 0;
    }

    private static int NextVersion(Dictionary<string, string> o)
    {
        var channel = ParseChannel(Req(o, "channel"));
        var repo = o.GetValueOrDefault("repo", ".");
        var tags = Git(repo, "tag", "--list").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var lastStable = tags
            .Select(t => (Tag: t, Ok: SemanticVersion.TryParse(t.TrimStart('v'), out var v), V: v))
            .Where(x => x.Ok && !x.V!.IsPreRelease)
            .OrderByDescending(x => x.V)
            .Select(x => x.Tag)
            .FirstOrDefault();
        var range = lastStable is null ? "HEAD" : $"{lastStable}..HEAD";
        var log = Git(repo, "log", range, "--format=%B%x00");
        var messages = log.Split('\0', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
        var next = VersionCalculator.Next(tags, messages, channel);
        Console.WriteLine(next);
        var gh = Environment.GetEnvironmentVariable("GITHUB_OUTPUT");
        if (!string.IsNullOrEmpty(gh))
        {
            File.AppendAllText(gh, $"version={next}\ntag=v{next}\n");
        }
        return 0;
    }

    private static int MakeManifest(Dictionary<string, string> o)
    {
        var channel = ParseChannel(Req(o, "channel")).ToString().ToLowerInvariant();
        var version = SemanticVersion.Parse(Req(o, "version"));
        var problem = ChannelRules.Validate(channel, version);
        if (problem is not null)
        {
            throw new InvalidOperationException(problem);
        }
        var dir = Req(o, "packages");
        var packages = Directory.GetFiles(dir, "*.nupkg")
            .Select(Path.GetFileName)
            .Where(n => n is not null)
            .Select(n => n!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .Select(name =>
            {
                var path = Path.Combine(dir, name);
                using var fs = File.OpenRead(path);
                return new ManifestPackage
                {
                    FileName = name,
                    Sha256 = Convert.ToHexString(SHA256.HashData(fs)),
                    Size = new FileInfo(path).Length,
                    Kind = name.EndsWith("-delta.nupkg", StringComparison.OrdinalIgnoreCase) ? "delta" : "full",
                };
            })
            .ToList();
        if (!packages.Any(p => p.Kind == "full"))
        {
            throw new InvalidOperationException($"No full package (*-full.nupkg) found in '{dir}'.");
        }

        var notes = o.TryGetValue("notes-file", out var nf) && File.Exists(nf) ? File.ReadAllText(nf) : string.Empty;
        var manifest = new UpdateManifest
        {
            Channel = channel,
            Version = version.ToString(),
            PublishedUtc = DateTimeOffset.UtcNow,
            ReleaseNotes = notes.Length > 8000 ? notes[..8000] : notes,
            ReleaseUrl = o.GetValueOrDefault("release-url", string.Empty),
            RevokedKeyIds = o.TryGetValue("revoke-key-ids", out var rk)
                ? [.. rk.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)]
                : [],
            Packages = packages,
        };
        File.WriteAllText(Req(o, "out"), JsonSerializer.Serialize(manifest, Json), new UTF8Encoding(false));
        Console.WriteLine($"Manifest for {version} ({channel}) with {packages.Count} package(s) written.");
        return 0;
    }

    private static int Sign(Dictionary<string, string> o)
    {
        var key = Environment.GetEnvironmentVariable("DZA_UPDATE_SIGNING_KEY");
        if (string.IsNullOrWhiteSpace(key))
        {
            Console.Error.WriteLine("DZA_UPDATE_SIGNING_KEY is not set; refusing to produce an unsigned update. No update will be published.");
            return 2;
        }
        var bytes = File.ReadAllBytes(Req(o, "manifest"));
        File.WriteAllBytes(Req(o, "out"), ManifestSigner.Sign(bytes, key.Trim()));
        Console.WriteLine("Manifest signed.");
        return 0;
    }

    private static int Verify(Dictionary<string, string> o)
    {
        var keys = TrustedKeys.Parse(File.ReadAllLines(Req(o, "keys-file")), out var problems);
        foreach (var problem in problems)
        {
            Console.Error.WriteLine($"warning: {problem}");
        }
        var current = SemanticVersion.Parse(o.GetValueOrDefault("current", "0.0.0"));
        var channel = ParseChannel(Req(o, "channel")).ToString().ToLowerInvariant();
        var result = ManifestVerifier.Verify(File.ReadAllBytes(Req(o, "manifest")), File.ReadAllBytes(Req(o, "sig")),
            new ManifestExpectations(channel, current, keys));
        if (result.IsValid && o.TryGetValue("require-purpose", out var req) && result.Signer!.Purpose != ParsePurpose(req))
        {
            Console.WriteLine($"INVALID: manifest was signed by a {result.Signer.Purpose} key but {req} is required for this release.");
            return 3;
        }
        Console.WriteLine(result.IsValid
            ? $"OK: manifest for {result.Manifest!.Version} verifies (signer key id {result.Signer!.KeyId}, {result.Signer.Purpose})."
            : $"INVALID: {result.Error}");
        return result.IsValid ? 0 : 3;
    }

    private static string Git(string repo, params string[] args)
    {
        var psi = new ProcessStartInfo("git") { WorkingDirectory = repo, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("git could not be started");
        var output = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0 ? output : throw new InvalidOperationException($"git {string.Join(' ', args)} failed");
    }
}
