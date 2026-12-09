using System;
using System.IO;
using System.Linq;
using System.Text;
using RevitGeoSuite.Core.Updates;
using Xunit;

namespace RevitGeoSuite.Core.Tests.Updates;

// TestData holds TEST-ONLY keypairs made with minisign 0.11 (`minisign -G -W`). payload.bin.minisig
// is `minisign -S`, legacy.minisig is `minisign -S -l`, and other-key.minisig is signed with the
// second test key, each with the trusted comment "KanizuRevit-Setup-2024-0.1.5.exe v0.1.5".
public sealed class MinisignTests
{
    internal const string InstallerName = "KanizuRevit-Setup-2024-0.1.5.exe";
    internal static readonly ReleaseVersion Version = new(0, 1, 5);
    private static readonly string Expected = UpdateOffer.TrustedCommentFor(InstallerName, Version);

    internal static string TestData(string name) => TestPaths.GetRepoPath("tests/RevitGeoSuite.Core.Tests/Updates/TestData/" + name);

    internal static MinisignPublicKey TestKey(string name = "test-only.pub") =>
        MinisignPublicKey.Parse(File.ReadAllText(TestData(name)))!;

    private static SignatureCheck Verify(byte[] payload, string signatureFile, string? expected = null, string key = "test-only.pub")
    {
        using var stream = new MemoryStream(payload);
        return Minisign.Verify(TestKey(key), File.ReadAllText(TestData(signatureFile)), stream, expected ?? Expected);
    }

    private static byte[] Payload() => File.ReadAllBytes(TestData("payload.bin"));

    [Fact]
    public void A_minisign_signature_of_the_file_checks()
    {
        Assert.Equal(SignatureCheck.Valid, Verify(Payload(), "payload.bin.minisig"));
    }

    [Fact]
    public void A_changed_file_fails()
    {
        byte[] tampered = Payload();
        tampered[0] ^= 1;
        Assert.Equal(SignatureCheck.BadSignature, Verify(tampered, "payload.bin.minisig"));
        Assert.Equal(SignatureCheck.BadSignature, Verify(Payload().Concat(new byte[] { 0 }).ToArray(), "payload.bin.minisig"));
    }

    [Fact]
    public void A_signature_from_another_key_fails_on_its_key_id()
    {
        Assert.Equal(SignatureCheck.WrongKey, Verify(Payload(), "other-key.minisig"));
        Assert.Equal(SignatureCheck.WrongKey, Verify(Payload(), "payload.bin.minisig", key: "test-only-other.pub"));
    }

    [Fact]
    public void A_signature_with_the_right_key_id_but_another_keys_bytes_fails()
    {
        string signature = File.ReadAllText(TestData("other-key.minisig"));
        string[] lines = signature.Split('\n');
        byte[] blob = Convert.FromBase64String(lines[1]);
        Array.Copy(TestKey().KeyId, 0, blob, 2, 8);
        lines[1] = Convert.ToBase64String(blob);
        using var stream = new MemoryStream(Payload());
        Assert.Equal(SignatureCheck.BadSignature, Minisign.Verify(TestKey(), string.Join("\n", lines), stream, Expected));
    }

    [Fact]
    public void A_legacy_signature_is_refused()
    {
        Assert.Equal(SignatureCheck.Legacy, Verify(Payload(), "legacy.minisig"));
    }

    [Fact]
    public void A_good_signature_for_another_release_fails()
    {
        string newer = UpdateOffer.TrustedCommentFor("KanizuRevit-Setup-2024-0.1.6.exe", new ReleaseVersion(0, 1, 6));
        Assert.Equal(SignatureCheck.WrongRelease, Verify(Payload(), "payload.bin.minisig", newer));
    }

    [Fact]
    public void An_edited_trusted_comment_breaks_the_global_signature()
    {
        string signature = File.ReadAllText(TestData("payload.bin.minisig")).Replace("v0.1.5", "v0.1.6");
        using var stream = new MemoryStream(Payload());
        Assert.Equal(
            SignatureCheck.BadSignature,
            Minisign.Verify(TestKey(), signature, stream, UpdateOffer.TrustedCommentFor("KanizuRevit-Setup-2024-0.1.6.exe", new ReleaseVersion(0, 1, 6))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a signature")]
    [InlineData("untrusted comment: x\nRUQ=\ntrusted comment: y\nAAAA\n")]
    public void A_malformed_signature_is_refused(string signature)
    {
        using var stream = new MemoryStream(Payload());
        Assert.Equal(SignatureCheck.Malformed, Minisign.Verify(TestKey(), signature, stream, Expected));
    }

    [Fact]
    public void The_key_id_reads_as_minisign_prints_it()
    {
        Assert.Equal("41897C28CFB6842F", TestKey().KeyIdText);
    }

    [Fact]
    public void The_placeholder_key_parses_as_no_key()
    {
        Assert.Null(MinisignPublicKey.Parse(File.ReadAllText(TestPaths.GetRepoPath("install/kanizu-revit.pub"))));
    }

    [Fact]
    public void The_built_in_key_is_the_install_folder_key()
    {
        MinisignPublicKey? committed = MinisignPublicKey.Parse(File.ReadAllText(TestPaths.GetRepoPath("install/kanizu-revit.pub")));
        Assert.Equal(committed?.KeyIdText, ReleaseKey.Current?.KeyIdText);
    }

    [Fact]
    public void Blake2b_matches_the_rfc_7693_vector()
    {
        Assert.Equal(
            "ba80a53f981c4d0d6a2797b69f12f6e94c212f14685ac4b74b12bb6fdbffa2d17d87c5392aab792dc252d5de4533cc9518d38aa8dbf1925ab92386edd4009923",
            Hex(Blake2b.Hash512(Encoding.ASCII.GetBytes("abc"))));
    }

    [Theory]
    [InlineData(0, "786a02f742015903c6c6fd852552d272912f4740e15847618a86e217f71f5419d25e1031afee585313896444934eb04b903a685b1448b755d56f701afe9be2ce")]
    [InlineData(128, null)]
    [InlineData(129, null)]
    [InlineData(1000, null)]
    public void Blake2b_streams_across_block_boundaries(int length, string? expected)
    {
        byte[] data = Enumerable.Range(0, length).Select(i => (byte)i).ToArray();
        byte[] whole = Blake2b.Hash512(data);
        using var trickle = new TrickleStream(data);
        Assert.Equal(Hex(whole), Hex(Blake2b.Hash512(trickle)));
        if (expected is not null)
        {
            Assert.Equal(expected, Hex(whole));
        }
    }

    // RFC 8032 section 7.1, tests 1 and 2.
    [Theory]
    [InlineData(
        "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a",
        "",
        "e5564300c360ac729086e2cc806e828a84877f1eb8e5d974d873e065224901555fb8821590a33bacc61e39701cf9b46bd25bf5f0595bbe24655141438e7a100b")]
    [InlineData(
        "3d4017c3e843895a92b70aa74d1b7ebc9c982ccf2ec4968cc0cd55f12af4660c",
        "72",
        "92a009a9f0d4cab8720e820b5f642540a2b27b5416503f8fb3762223ebdb69da085ac1e43e15996e458f3613d0f11d8c387b2eaeb4302aeeb00d291612bb0c00")]
    public void Ed25519_matches_the_rfc_8032_vectors(string publicKey, string message, string signature)
    {
        byte[] key = FromHex(publicKey);
        byte[] sig = FromHex(signature);
        Assert.True(Ed25519.Verify(key, FromHex(message), sig));
        sig[63] ^= 0x10;
        Assert.False(Ed25519.Verify(key, FromHex(message), sig));
    }

    private static string Hex(byte[] bytes) => string.Concat(bytes.Select(b => b.ToString("x2")));

    private static byte[] FromHex(string hex) =>
        Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();

    private sealed class TrickleStream : MemoryStream
    {
        public TrickleStream(byte[] data)
            : base(data)
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 7));
    }
}
