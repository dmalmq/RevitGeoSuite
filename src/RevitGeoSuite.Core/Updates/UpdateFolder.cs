using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace RevitGeoSuite.Core.Updates;

/// <summary>An installer whose minisign signature checked, with the SHA-256 of the bytes that were checked.</summary>
public sealed class VerifiedInstaller
{
    public VerifiedInstaller(string path, ReleaseVersion version, string sha256)
    {
        Path = path;
        Version = version;
        Sha256 = sha256;
    }

    public string Path { get; }
    public ReleaseVersion Version { get; }

    /// <summary>Uppercase hex. The exit helper compares it again before it runs the installer.</summary>
    public string Sha256 { get; }
}

/// <summary>The signature did not check, and the downloaded files were deleted.</summary>
public sealed class UpdateVerificationException : Exception
{
    public UpdateVerificationException(SignatureCheck check)
        : base($"The update's signature check failed: {check}.")
    {
        Check = check;
    }

    public SignatureCheck Check { get; }
}

/// <summary>
/// <c>%LOCALAPPDATA%\KanizuRevit\updates</c>: downloaded installers and their <c>.minisig</c> files.
/// An installer stays here only while its signature checks; every other file is deleted.
/// </summary>
public sealed class UpdateFolder
{
    public UpdateFolder()
        : this(System.IO.Path.Combine(KanizuLocalAppData, "updates"))
    {
    }

    public UpdateFolder(string root)
    {
        Root = root;
    }

    public static string KanizuLocalAppData =>
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KanizuRevit");

    public string Root { get; }

    /// <summary>
    /// Downloads <paramref name="offer"/>'s installer and signature unless a checked copy is already
    /// here, and checks the signature. On any mismatch the files are deleted and
    /// <see cref="UpdateVerificationException"/> is thrown.
    /// </summary>
    /// <param name="download">Writes the body at the URL to the stream.</param>
    public async Task<VerifiedInstaller> DownloadAsync(
        UpdateOffer offer,
        MinisignPublicKey key,
        Func<Uri, Stream, CancellationToken, Task> download,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Root);
        string installer = InstallerPath(offer.InstallerName);
        if (Check(installer, offer.InstallerName, offer.Version, key, out _) is VerifiedInstaller existing)
        {
            return existing;
        }

        string partial = installer + ".part";
        Delete(installer, SignaturePath(installer), partial);
        try
        {
            using (FileStream signature = File.Create(SignaturePath(installer)))
            {
                await download(offer.SignatureUrl, signature, cancellationToken).ConfigureAwait(false);
            }

            using (FileStream body = File.Create(partial))
            {
                await download(offer.InstallerUrl, body, cancellationToken).ConfigureAwait(false);
            }

            File.Move(partial, installer);
        }
        catch
        {
            Delete(installer, SignaturePath(installer), partial);
            throw;
        }

        return Check(installer, offer.InstallerName, offer.Version, key, out SignatureCheck check)
            ?? throw new UpdateVerificationException(check);
    }

    /// <summary>
    /// The newest installer here for <paramref name="revitYear"/> that is newer than
    /// <paramref name="current"/> and still checks. Installers that are not newer or do not check are deleted.
    /// </summary>
    public VerifiedInstaller? FindPending(ReleaseVersion current, string revitYear, MinisignPublicKey key)
    {
        if (!Directory.Exists(Root))
        {
            return null;
        }

        string prefix = $"KanizuRevit-Setup-{revitYear}-";
        var candidates = new List<(ReleaseVersion Version, string Path, string Name)>();
        foreach (string path in Directory.GetFiles(Root, prefix + "*.exe"))
        {
            string name = System.IO.Path.GetFileName(path);
            ReleaseVersion? version = ReleaseVersion.Parse(name.Substring(prefix.Length, name.Length - prefix.Length - ".exe".Length));
            if (version is ReleaseVersion v && v > current && name == UpdateOffer.InstallerNameFor(revitYear, v))
            {
                candidates.Add((v, path, name));
            }
            else
            {
                Delete(path, SignaturePath(path));
            }
        }

        VerifiedInstaller? newest = null;
        foreach (var candidate in candidates.OrderByDescending(c => c.Version))
        {
            if (newest is null && Check(candidate.Path, candidate.Name, candidate.Version, key, out _) is VerifiedInstaller verified)
            {
                newest = verified;
            }
            else
            {
                Delete(candidate.Path, SignaturePath(candidate.Path));
            }
        }

        return newest;
    }

    /// <summary>Deletes the downloaded installer of <paramref name="version"/>, as after "Skip this version".</summary>
    public void Discard(string revitYear, ReleaseVersion version)
    {
        string installer = InstallerPath(UpdateOffer.InstallerNameFor(revitYear, version));
        Delete(installer, SignaturePath(installer), installer + ".part");
    }

    /// <summary>
    /// Checks the installer at <paramref name="path"/> against its <c>.minisig</c>, hashing the same
    /// bytes with SHA-256 in one read. Returns null, and deletes both files, when it does not check.
    /// </summary>
    public static VerifiedInstaller? Check(string path, string installerName, ReleaseVersion version, MinisignPublicKey key, out SignatureCheck check)
    {
        string signaturePath = SignaturePath(path);
        check = SignatureCheck.Malformed;
        if (!File.Exists(path) || !File.Exists(signaturePath))
        {
            Delete(path, signaturePath);
            return null;
        }

        string signature = File.ReadAllText(signaturePath);
        using (FileStream file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (SHA256 hash = SHA256.Create())
        using (var hashing = new CryptoStream(file, hash, CryptoStreamMode.Read))
        {
            check = Minisign.Verify(key, signature, hashing, UpdateOffer.TrustedCommentFor(installerName, version));
            if (check == SignatureCheck.Valid && hash.Hash is byte[] sha256)
            {
                return new VerifiedInstaller(path, version, BitConverter.ToString(sha256).Replace("-", string.Empty));
            }
        }

        Delete(path, signaturePath);
        return null;
    }

    private string InstallerPath(string installerName) => System.IO.Path.Combine(Root, installerName);

    private static string SignaturePath(string installerPath) => installerPath + ".minisig";

    private static void Delete(params string[] paths)
    {
        foreach (string path in paths)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
