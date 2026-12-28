using System.Text.RegularExpressions;

using Foundry.Shared;

namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// Identifies the exact bytes the Diff gate reverted: the run tip's blob at the path (<see cref="BlobId"/>,
/// <see cref="Sha256"/>, <see cref="Mode"/>) and the <see cref="Commit"/> that holds it, with the blob the revert put
/// back at the path, or <see langword="null"/> when the revert deleted it.
/// </summary>
public sealed partial record RevertedFileIdentity
{
    public RevertedFileIdentity(string blobId, string sha256, string mode, string? restoredBlobId, CommitSha commit)
    {
        ArgumentNullException.ThrowIfNull(blobId);
        ArgumentNullException.ThrowIfNull(sha256);
        ArgumentNullException.ThrowIfNull(mode);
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

        if (!ModePattern().IsMatch(mode))
        {
            throw new ArgumentException("A file mode is six octal digits, as git writes it.", nameof(mode));
        }

        BlobId = blobId;
        Sha256 = sha256;
        Mode = mode;
        RestoredBlobId = restoredBlobId;
        Commit = commit;
    }

    public string BlobId { get; }

    /// <summary>The sha256 of the reverted content, in lowercase hex.</summary>
    public string Sha256 { get; }

    /// <summary>The git tree mode of the reverted file, such as <c>100644</c>.</summary>
    public string Mode { get; }

    public string? RestoredBlobId { get; }

    public CommitSha Commit { get; }

    [GeneratedRegex("^(?:[0-9a-f]{40}|[0-9a-f]{64})$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ObjectNamePattern();

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Sha256Pattern();

    [GeneratedRegex("^[0-7]{6}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex ModePattern();
}
