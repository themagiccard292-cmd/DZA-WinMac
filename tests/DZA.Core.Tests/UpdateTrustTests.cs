using System.Text;
using System.Text.Json;
using DZA.Core.Configuration;
using DZA.Core.Update;

namespace DZA.Core.Tests;

public class UpdateTrustTests
{
    private static readonly (string Priv, string Pub) Key = ManifestSigner.GenerateKeyPair();

    private static (byte[] Bytes, byte[] Sig) Signed(UpdateManifest m, string? privateKey = null)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(m);
        return (bytes, ManifestSigner.Sign(bytes, privateKey ?? Key.Priv));
    }

    private static UpdateManifest Good(string version = "1.2.0", string channel = "stable") => new()
    {
        Channel = channel,
        Version = version,
        PublishedUtc = DateTimeOffset.UtcNow,
        ReleaseUrl = "https://github.com/example/repo/releases/tag/v1.2.0",
        Packages =
        [
            new ManifestPackage { FileName = "DZAWinMac-1.2.0-full.nupkg", Sha256 = new string('a', 64), Size = 1000, Kind = "full" },
        ],
    };

    private static ManifestExpectations Expect(string channel = "stable", string current = "1.0.0", params string[] keys) =>
        new(channel, SemanticVersion.Parse(current), keys.Length == 0 ? [Key.Pub] : keys);

    [Fact]
    public void Valid_signed_manifest_verifies()
    {
        var (b, s) = Signed(Good());
        var r = ManifestVerifier.Verify(b, s, Expect());
        Assert.True(r.IsValid, r.Error);
        Assert.Equal("1.2.0", r.Manifest!.Version);
    }

    [Fact]
    public void Tampered_manifest_is_rejected()
    {
        var (b, s) = Signed(Good());
        var evil = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(b).Replace("1.2.0", "9.9.9"));
        Assert.False(ManifestVerifier.Verify(evil, s, Expect()).IsValid);
    }

    [Fact]
    public void Manifest_signed_by_an_untrusted_key_is_rejected()
    {
        var attacker = ManifestSigner.GenerateKeyPair();
        var (b, s) = Signed(Good(), attacker.PrivateKeyPkcs8Base64);
        var r = ManifestVerifier.Verify(b, s, Expect());
        Assert.False(r.IsValid);
        Assert.Contains("signature", r.Error);
    }

    [Fact]
    public void No_configured_key_means_no_updates_not_unsigned_updates()
    {
        var (b, s) = Signed(Good());
        var r = ManifestVerifier.Verify(b, s, new ManifestExpectations("stable", SemanticVersion.Parse("1.0.0"), []));
        Assert.False(r.IsValid);
    }

    [Fact]
    public void Key_rotation_any_trusted_key_may_sign()
    {
        var old = ManifestSigner.GenerateKeyPair();
        var (b, s) = Signed(Good());
        Assert.True(ManifestVerifier.Verify(b, s, Expect("stable", "1.0.0", old.PublicKeySpkiBase64, Key.Pub)).IsValid);
    }

    [Fact]
    public void Garbage_signature_or_key_never_throws()
    {
        var (b, _) = Signed(Good());
        Assert.False(ManifestVerifier.Verify(b, new byte[] { 1, 2, 3 }, Expect()).IsValid);
        Assert.False(ManifestVerifier.Verify(b, new byte[64], Expect("stable", "1.0.0", "###notbase64###")).IsValid);
    }

    [Fact]
    public void Wrong_channel_manifest_is_rejected()
    {
        var (b, s) = Signed(Good("1.2.0-beta.1", "beta"));
        Assert.False(ManifestVerifier.Verify(b, s, Expect("stable")).IsValid);
    }

    [Theory]
    [InlineData("stable", "1.2.0-beta.1", false)]
    [InlineData("stable", "1.2.0", true)]
    [InlineData("beta", "1.2.0", false)]
    [InlineData("beta", "1.2.0-beta.3", true)]
    [InlineData("beta", "1.2.0-dev.3", false)]
    [InlineData("developer", "1.2.0-dev.9", true)]
    [InlineData("developer", "1.2.0-beta.1", false)]
    public void Channel_and_version_must_agree(string channel, string version, bool ok)
    {
        var (b, s) = Signed(Good(version, channel));
        Assert.Equal(ok, ManifestVerifier.Verify(b, s, Expect(channel)).IsValid);
    }

    [Theory]
    [InlineData("..\\evil.nupkg")]
    [InlineData("../evil.nupkg")]
    [InlineData("a/b.nupkg")]
    [InlineData("C:evil.nupkg")]
    [InlineData("")]
    public void Path_traversal_file_names_are_rejected(string name)
    {
        var m = Good() with { Packages = [new ManifestPackage { FileName = name, Sha256 = new string('a', 64), Size = 1 }] };
        var (b, s) = Signed(m);
        Assert.False(ManifestVerifier.Verify(b, s, Expect()).IsValid);
    }

    [Theory]
    [InlineData("http://github.com/x/y")]
    [InlineData("https://evil.example/x")]
    [InlineData("https://user:pw@github.com/x")]
    [InlineData("file:///c:/windows")]
    public void Non_github_https_release_urls_are_rejected(string url)
    {
        var (b, s) = Signed(Good() with { ReleaseUrl = url });
        Assert.False(ManifestVerifier.Verify(b, s, Expect()).IsValid);
    }

    [Fact]
    public void Bad_checksum_format_is_rejected()
    {
        var m = Good() with { Packages = [new ManifestPackage { FileName = "a.nupkg", Sha256 = "xyz", Size = 1 }] };
        var (b, s) = Signed(m);
        Assert.False(ManifestVerifier.Verify(b, s, Expect()).IsValid);
    }

    [Fact]
    public void Downgrade_and_same_version_are_not_upgrades()
    {
        var m = Good("1.0.0");
        Assert.False(ManifestVerifier.IsUpgrade(m, SemanticVersion.Parse("1.0.0")));
        Assert.False(ManifestVerifier.IsUpgrade(m, SemanticVersion.Parse("2.0.0")));
        Assert.True(ManifestVerifier.IsUpgrade(Good("1.0.1"), SemanticVersion.Parse("1.0.0")));
        Assert.True(ManifestVerifier.IsUpgrade(Good("1.0.0"), SemanticVersion.Parse("1.0.0-beta.4")));
    }

    [Fact]
    public void Feed_offer_must_match_the_signed_manifest()
    {
        var m = Good();
        Assert.True(ManifestVerifier.OfferMatchesManifest(m, "DZAWinMac-1.2.0-full.nupkg", new string('A', 64), "full"));
        Assert.False(ManifestVerifier.OfferMatchesManifest(m, "DZAWinMac-1.2.0-full.nupkg", new string('b', 64), "full"));
        Assert.False(ManifestVerifier.OfferMatchesManifest(m, "Other.nupkg", new string('a', 64), "full"));
    }

    [Fact]
    public void Oversized_manifest_is_rejected_before_any_crypto()
    {
        Assert.False(ManifestVerifier.Verify(new byte[ManifestVerifier.MaxManifestBytes + 1], new byte[64], Expect()).IsValid);
    }
}

public class SemanticVersionTests
{
    [Theory]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1", -1)]
    [InlineData("1.0.0-alpha.1", "1.0.0-alpha.beta", -1)]
    [InlineData("1.0.0-beta.2", "1.0.0-beta.11", -1)]
    [InlineData("1.0.0-rc.1", "1.0.0", -1)]
    [InlineData("1.0.0", "1.0.1", -1)]
    [InlineData("2.0.0", "1.9.9", 1)]
    [InlineData("1.0.0+build5", "1.0.0", 0)]
    public void Precedence_follows_semver(string a, string b, int expected) =>
        Assert.Equal(expected, Math.Sign(SemanticVersion.Parse(a).CompareTo(SemanticVersion.Parse(b))));

    [Theory]
    [InlineData("1.0")]
    [InlineData("01.0.0")]
    [InlineData("1.0.0-")]
    [InlineData("v1.0.0")]
    [InlineData("")]
    public void Invalid_versions_are_rejected(string text) => Assert.False(SemanticVersion.TryParse(text, out _));
}

public class VersionCalculatorTests
{
    [Fact]
    public void First_release_is_0_1_0() =>
        Assert.Equal("0.1.0", VersionCalculator.Next([], ["feat: x"], UpdateChannel.Stable).ToString());

    [Theory]
    [InlineData("1.2.3", "fix: bug", "1.2.4")]
    [InlineData("1.2.3", "feat: thing", "1.3.0")]
    [InlineData("1.2.3", "feat!: breaking", "2.0.0")]
    [InlineData("1.2.3", "fix: x\n\nBREAKING CHANGE: api", "2.0.0")]
    [InlineData("0.4.1", "feat: thing", "0.5.0")]
    [InlineData("0.4.1", "fix: bug", "0.4.2")]
    [InlineData("1.2.3", "docs: readme", "1.2.4")]
    public void Stable_bump_follows_conventional_commits(string last, string msg, string expected) =>
        Assert.Equal(expected, VersionCalculator.Next(["v" + last], [msg], UpdateChannel.Stable).ToString());

    [Fact]
    public void Prerelease_counters_increment_per_base_version()
    {
        string[] tags = ["v1.0.0", "v1.1.0-beta.1", "v1.1.0-beta.2", "v1.0.5-beta.9"];
        Assert.Equal("1.1.0-beta.3", VersionCalculator.Next(tags, ["feat: x"], UpdateChannel.Beta).ToString());
        Assert.Equal("1.1.0-dev.1", VersionCalculator.Next(tags, ["feat: x"], UpdateChannel.Developer).ToString());
    }

    [Fact]
    public void Non_version_tags_are_ignored() =>
        Assert.Equal("1.0.1", VersionCalculator.Next(["v1.0.0", "latest", "random"], ["fix: a"], UpdateChannel.Stable).ToString());
}
