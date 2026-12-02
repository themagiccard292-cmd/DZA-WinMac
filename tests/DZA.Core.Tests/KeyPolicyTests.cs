using System.Text;
using System.Text.Json;
using DZA.Core.Update;

namespace DZA.Core.Tests;

/// <summary>Production vs development keys, rotation, revocation and the unauthorised-channel rules.</summary>
public class KeyPolicyTests
{
    private static readonly (string Priv, string Pub) Prod = ManifestSigner.GenerateKeyPair();
    private static readonly (string Priv, string Pub) Prod2 = ManifestSigner.GenerateKeyPair();
    private static readonly (string Priv, string Pub) Dev = ManifestSigner.GenerateKeyPair();

    private static readonly TrustedKey ProdKey = TrustedKeys.Create(Prod.Pub, KeyPurpose.Production);
    private static readonly TrustedKey Prod2Key = TrustedKeys.Create(Prod2.Pub, KeyPurpose.Production);
    private static readonly TrustedKey DevKey = TrustedKeys.Create(Dev.Pub, KeyPurpose.Development);

    private static UpdateManifest M(string version, string channel, params string[] revoke) => new()
    {
        Channel = channel,
        Version = version,
        PublishedUtc = DateTimeOffset.UtcNow,
        ReleaseUrl = "https://github.com/example/DZAWinMac-Releases/releases/tag/v" + version,
        Packages = [new ManifestPackage { FileName = $"DZAWinMac-{version}-full.nupkg", Sha256 = new string('b', 64), Size = 10, Kind = "full" }],
        RevokedKeyIds = [.. revoke],
    };

    private static ManifestVerification Check(UpdateManifest m, string signWith, string channel, IReadOnlyList<TrustedKey> trusted,
        string current = "1.0.0", IReadOnlySet<string>? revoked = null)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(m);
        return ManifestVerifier.Verify(bytes, ManifestSigner.Sign(bytes, signWith),
            new ManifestExpectations(channel, SemanticVersion.Parse(current), trusted, revoked));
    }

    [Fact]
    public void Key_id_is_stable_and_16_hex_chars()
    {
        Assert.Equal(16, ProdKey.KeyId.Length);
        Assert.Equal(ProdKey.KeyId, TrustedKeys.ComputeKeyId(Prod.Pub));
        Assert.NotEqual(ProdKey.KeyId, DevKey.KeyId);
    }

    [Fact]
    public void Production_key_authorises_stable()
    {
        var r = Check(M("1.1.0", "stable"), Prod.Priv, "stable", [ProdKey, DevKey]);
        Assert.True(r.IsValid, r.Error);
        Assert.Equal(KeyPurpose.Production, r.Signer!.Purpose);
    }

    [Fact]
    public void Development_key_can_never_authorise_stable()
    {
        var r = Check(M("1.1.0", "stable"), Dev.Priv, "stable", [ProdKey, DevKey]);
        Assert.False(r.IsValid);
        Assert.Contains("Production", r.Error);
    }

    [Theory]
    [InlineData("beta", "1.1.0-beta.1")]
    [InlineData("developer", "1.1.0-dev.3")]
    public void Development_key_can_sign_prerelease_channels(string channel, string version)
    {
        Assert.True(Check(M(version, channel), Dev.Priv, channel, [DevKey]).IsValid);
    }

    [Fact]
    public void Stable_build_that_embeds_only_prod_keys_rejects_dev_signed_everything()
    {
        var r = Check(M("1.1.0-beta.1", "beta"), Dev.Priv, "beta", [ProdKey]);
        Assert.False(r.IsValid);
    }

    [Fact]
    public void Rotation_old_and_new_production_keys_are_both_accepted_during_the_overlap()
    {
        var trusted = new[] { ProdKey, Prod2Key };
        Assert.True(Check(M("1.1.0", "stable"), Prod.Priv, "stable", trusted).IsValid);
        Assert.True(Check(M("1.2.0", "stable"), Prod2.Priv, "stable", trusted).IsValid);
        // After the old key is dropped from a later build, it no longer verifies.
        Assert.False(Check(M("1.3.0", "stable"), Prod.Priv, "stable", [Prod2Key]).IsValid);
    }

    [Fact]
    public void Revoked_key_is_rejected_even_with_a_valid_signature()
    {
        var revoked = new HashSet<string> { ProdKey.KeyId };
        var r = Check(M("1.1.0", "stable"), Prod.Priv, "stable", [ProdKey, Prod2Key], revoked: revoked);
        Assert.False(r.IsValid);
        Assert.Contains("revoked", r.Error);
        Assert.True(Check(M("1.1.0", "stable"), Prod2.Priv, "stable", [ProdKey, Prod2Key], revoked: revoked).IsValid);
    }

    [Fact]
    public void Production_signed_manifest_can_revoke_another_key()
    {
        var r = Check(M("1.2.0", "stable", DevKey.KeyId), Prod2.Priv, "stable", [ProdKey, Prod2Key]);
        Assert.True(r.IsValid, r.Error);
        Assert.Contains(DevKey.KeyId, r.NewlyRevokedKeyIds!);
    }

    [Fact]
    public void A_manifest_cannot_revoke_its_own_signing_key()
    {
        var r = Check(M("1.2.0", "stable", ProdKey.KeyId), Prod.Priv, "stable", [ProdKey]);
        Assert.True(r.IsValid, r.Error);
        Assert.DoesNotContain(ProdKey.KeyId, r.NewlyRevokedKeyIds!);
    }

    [Fact]
    public void Development_signed_manifest_cannot_revoke_production_keys()
    {
        var r = Check(M("1.2.0-dev.1", "developer", ProdKey.KeyId), Dev.Priv, "developer", [ProdKey, DevKey]);
        Assert.True(r.IsValid, r.Error);
        Assert.Empty(r.NewlyRevokedKeyIds!);
    }

    [Fact]
    public void Revocations_persist_and_ignore_garbage_ids()
    {
        var path = Path.Combine(Path.GetTempPath(), $"dza-revoked-{Guid.NewGuid():N}.json");
        try
        {
            var store = new RevokedKeyStore(path);
            store.Add([DevKey.KeyId, "not-hex!", "short", "ZZZZZZZZZZZZZZZZ"]);
            var again = new RevokedKeyStore(path).Load();
            Assert.Contains(DevKey.KeyId, again);
            Assert.Single(again);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Wrong_channel_is_rejected_even_when_validly_signed()
    {
        var r = Check(M("1.1.0", "stable"), Prod.Priv, "beta", [ProdKey]);
        Assert.False(r.IsValid);
        Assert.Contains("channel", r.Error);
    }

    [Fact]
    public void Prerelease_version_on_stable_is_rejected()
    {
        Assert.False(Check(M("1.1.0-beta.2", "stable"), Prod.Priv, "stable", [ProdKey]).IsValid);
    }

    [Fact]
    public void Downgrade_and_same_version_are_not_upgrades()
    {
        var older = Check(M("0.9.0", "stable"), Prod.Priv, "stable", [ProdKey], current: "1.0.0");
        Assert.True(older.IsValid);
        Assert.False(ManifestVerifier.IsUpgrade(older.Manifest!, SemanticVersion.Parse("1.0.0")));
        Assert.False(ManifestVerifier.IsUpgrade(M("1.0.0", "stable"), SemanticVersion.Parse("1.0.0")));
    }

    [Fact]
    public void Tampered_package_hash_in_the_feed_is_not_offered()
    {
        var m = M("1.1.0", "stable");
        Assert.True(ManifestVerifier.OfferMatchesManifest(m, "DZAWinMac-1.1.0-full.nupkg", new string('B', 64), "full"));
        Assert.False(ManifestVerifier.OfferMatchesManifest(m, "DZAWinMac-1.1.0-full.nupkg", new string('c', 64), "full"));
        Assert.False(ManifestVerifier.OfferMatchesManifest(m, "evil.nupkg", new string('b', 64), "full"));
    }

    [Fact]
    public void Tampered_manifest_content_fails_the_signature()
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(M("1.1.0", "stable"));
        var sig = ManifestSigner.Sign(bytes, Prod.Priv);
        var evil = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(bytes).Replace(new string('b', 64), new string('e', 64)));
        Assert.False(ManifestVerifier.Verify(evil, sig,
            new ManifestExpectations("stable", SemanticVersion.Parse("1.0.0"), [ProdKey])).IsValid);
    }

    [Fact]
    public void Key_file_parser_requires_a_purpose_and_a_valid_key()
    {
        var keys = TrustedKeys.Parse(
            ["# comment", "", $"prod {Prod.Pub}", $"dev  {Dev.Pub}", Prod2.Pub, "prod not-a-key", "weird x"], out var problems);
        Assert.Equal(2, keys.Count);
        Assert.Equal(KeyPurpose.Production, keys[0].Purpose);
        Assert.Equal(KeyPurpose.Development, keys[1].Purpose);
        Assert.Equal(3, problems.Count);   // bare key, invalid key, unknown purpose: never silently trusted
    }
}
