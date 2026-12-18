namespace Foundry.Modules.Workers.Contracts;

/// <summary>Why the Publisher refused to restore the files a person allowed.</summary>
public enum RevertedFileRestoreRefusalReason
{
    /// <summary>The file's blob is not reachable from the branch, or its content does not have the allowed sha256.</summary>
    BlobUnreachable,

    /// <summary>The file's path no longer holds what the Diff gate restored it to.</summary>
    PathChanged,

    /// <summary>The branch's head is not the head the person allowed the files against.</summary>
    StaleHead,
}

/// <summary>One refused check: its <paramref name="Reason"/> and the file it names, <see langword="null"/> for a stale head.</summary>
public sealed record RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason Reason, string? Path);
