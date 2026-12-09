using System;
using System.IO;
using System.Linq;
using System.Text;

namespace RevitGeoSuite.Core.Updates;

/// <summary>A minisign public key: the <c>.pub</c> file <c>minisign -G</c> writes.</summary>
public sealed class MinisignPublicKey
{
    private MinisignPublicKey(byte[] keyId, byte[] key)
    {
        KeyId = keyId;
        Key = key;
    }

    /// <summary>Eight bytes that name the key; a signature carries the id of the key that made it.</summary>
    public byte[] KeyId { get; }

    internal byte[] Key { get; }

    /// <summary>Hex as minisign prints it, most significant byte first.</summary>
    public string KeyIdText => string.Concat(KeyId.Reverse().Select(b => b.ToString("X2")));

    /// <summary>Reads a <c>.pub</c> file, or the bare base64 line of one. Returns null for anything else.</summary>
    public static MinisignPublicKey? Parse(string text)
    {
        string? line = text
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .FirstOrDefault(l => l.Length > 0 && !l.StartsWith("untrusted comment:", StringComparison.Ordinal));
        byte[]? bytes = Minisign.FromBase64(line);
        if (bytes is null || bytes.Length != 42 || bytes[0] != (byte)'E' || bytes[1] != (byte)'d')
        {
            return null;
        }

        return new MinisignPublicKey(bytes.Skip(2).Take(8).ToArray(), bytes.Skip(10).ToArray());
    }
}

/// <summary>A <c>.minisig</c> file.</summary>
public sealed class MinisignSignature
{
    private MinisignSignature(bool prehashed, byte[] keyId, byte[] signature, string trustedComment, byte[] globalSignature)
    {
        Prehashed = prehashed;
        KeyId = keyId;
        Signature = signature;
        TrustedComment = trustedComment;
        GlobalSignature = globalSignature;
    }

    /// <summary>True for the default format, which signs the file's BLAKE2b-512 hash; false for the legacy one.</summary>
    public bool Prehashed { get; }

    public byte[] KeyId { get; }

    internal byte[] Signature { get; }

    /// <summary>The signed comment line, without its <c>trusted comment: </c> prefix.</summary>
    public string TrustedComment { get; }

    internal byte[] GlobalSignature { get; }

    /// <summary>Reads a <c>.minisig</c> file. Returns null when it is not one.</summary>
    public static MinisignSignature? Parse(string text)
    {
        const string trustedPrefix = "trusted comment: ";
        string[] lines = text.Replace("\r\n", "\n").Split('\n');
        if (lines.Length < 4 || !lines[0].StartsWith("untrusted comment:", StringComparison.Ordinal) ||
            !lines[2].StartsWith(trustedPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        byte[]? signature = Minisign.FromBase64(lines[1].Trim());
        byte[]? global = Minisign.FromBase64(lines[3].Trim());
        if (signature is null || signature.Length != 74 || global is null || global.Length != 64 || signature[0] != (byte)'E')
        {
            return null;
        }

        bool prehashed;
        switch ((char)signature[1])
        {
            case 'D':
                prehashed = true;
                break;
            case 'd':
                prehashed = false;
                break;
            default:
                return null;
        }

        return new MinisignSignature(
            prehashed,
            signature.Skip(2).Take(8).ToArray(),
            signature.Skip(10).ToArray(),
            lines[2].Substring(trustedPrefix.Length),
            global);
    }
}

public enum SignatureCheck
{
    Valid,

    /// <summary>The <c>.minisig</c> file could not be read.</summary>
    Malformed,

    /// <summary>The signature was made with another key than the one built into Kanizu Revit.</summary>
    WrongKey,

    /// <summary>A legacy, not prehashed, signature. The release workflow never makes one.</summary>
    Legacy,

    /// <summary>The file or the trusted comment was changed after signing.</summary>
    BadSignature,

    /// <summary>A good signature for another file or release than the one expected.</summary>
    WrongRelease,
}

public static class Minisign
{
    /// <summary>
    /// Checks that <paramref name="signatureText"/> signs <paramref name="file"/> with <paramref name="key"/>
    /// in the prehashed format, and that its trusted comment is <paramref name="expectedTrustedComment"/>.
    /// The comment names the asset and its release, so a correctly signed older installer cannot pass as a newer one.
    /// </summary>
    public static SignatureCheck Verify(MinisignPublicKey key, string signatureText, Stream file, string expectedTrustedComment)
    {
        MinisignSignature? signature = MinisignSignature.Parse(signatureText);
        if (signature is null)
        {
            return SignatureCheck.Malformed;
        }

        if (!signature.KeyId.SequenceEqual(key.KeyId))
        {
            return SignatureCheck.WrongKey;
        }

        if (!signature.Prehashed)
        {
            return SignatureCheck.Legacy;
        }

        if (!Ed25519.Verify(key.Key, Blake2b.Hash512(file), signature.Signature))
        {
            return SignatureCheck.BadSignature;
        }

        byte[] comment = Encoding.UTF8.GetBytes(signature.TrustedComment);
        byte[] globalMessage = signature.Signature.Concat(comment).ToArray();
        if (!Ed25519.Verify(key.Key, globalMessage, signature.GlobalSignature))
        {
            return SignatureCheck.BadSignature;
        }

        return signature.TrustedComment == expectedTrustedComment ? SignatureCheck.Valid : SignatureCheck.WrongRelease;
    }

    internal static byte[]? FromBase64(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        try
        {
            return Convert.FromBase64String(text);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
