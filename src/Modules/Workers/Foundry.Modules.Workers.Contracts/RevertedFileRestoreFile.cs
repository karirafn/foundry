using System.Text.RegularExpressions;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>
/// One file a person allowed, identified as the Diff gate reported it: the reverted blob at <see cref="Path"/>, its
/// <see cref="Sha256"/> and <see cref="Mode"/>, and the blob the gate restored the path to (<see langword="null"/> when
/// the gate deleted the path). The Publisher's restore mode checks each before it restores the bytes.
/// </summary>
public sealed partial record RevertedFileRestoreFile
{
    public RevertedFileRestoreFile(string path, string blobId, string sha256, string mode, string? restoredBlobId)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(blobId);
        ArgumentNullException.ThrowIfNull(sha256);
        ArgumentNullException.ThrowIfNull(mode);

        // The Publisher reads one request line per file with the path as its last tab-separated field.
        if (path.AsSpan().IndexOfAny('\t', '\n', '\r') >= 0)
        {
            throw new ArgumentException("A restored path holds no tab or line break.", nameof(path));
        }

        if (!ObjectNamePattern().IsMatch(blobId))
        {
            throw new ArgumentException("A blob id is 40 or 64 lowercase hex digits.", nameof(blobId));
        }

        if (restoredBlobId is not null && !ObjectNamePattern().IsMatch(restoredBlobId))
        {
            throw new ArgumentException("A blob id is 40 or 64 lowercase hex digits.", nameof(restoredBlobId));
        }

        if (!Sha256Pattern().IsMatch(sha256))
        {
            throw new ArgumentException("A sha256 is 64 lowercase hex digits.", nameof(sha256));
        }

        // A symlink or a submodule is never reverted by the gate, so only a regular file's modes are restorable.
        if (mode is not (RegularMode or ExecutableMode))
        {
            throw new ArgumentException($"A restored file's mode is {RegularMode} or {ExecutableMode}.", nameof(mode));
        }

        Path = path;
        BlobId = blobId;
        Sha256 = sha256;
        Mode = mode;
        RestoredBlobId = restoredBlobId;
    }

    public const string RegularMode = "100644";

    public const string ExecutableMode = "100755";

    /// <summary>The file, relative to the repository root.</summary>
    public string Path { get; }

    public string BlobId { get; }

    /// <summary>The sha256 of the content the person allowed, in lowercase hex.</summary>
    public string Sha256 { get; }

    /// <summary>The git tree mode the file is restored with.</summary>
    public string Mode { get; }

    public string? RestoredBlobId { get; }

    [GeneratedRegex("^(?:[0-9a-f]{40}|[0-9a-f]{64})$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ObjectNamePattern();

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Sha256Pattern();
}
