using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Issues.Contracts.Events;

/// <summary>
/// A person allowed the files at <paramref name="Paths"/> that the Diff gate reverted on issue
/// <paramref name="IssueNumber"/>'s branch <paramref name="BranchName"/>, against the head
/// <paramref name="ExpectedHeadSha"/> they saw. Only paths are named: Workers resolves each file's bytes from its own run
/// records, so a request cannot name bytes the person was not shown.
/// </summary>
public sealed record AllowRevertedFilesRequested(
    MonitoredRepositoryId RepositoryId,
    int IssueNumber,
    string BranchName,
    string ExpectedHeadSha,
    IReadOnlyList<string> Paths) : IIntegrationEvent
{
    public bool Equals(AllowRevertedFilesRequested? other) =>
        other is not null
        && RepositoryId == other.RepositoryId
        && IssueNumber == other.IssueNumber
        && BranchName == other.BranchName
        && ExpectedHeadSha == other.ExpectedHeadSha
        && Paths.SequenceEqual(other.Paths);

    public override int GetHashCode() => HashCode.Combine(RepositoryId, IssueNumber, BranchName, ExpectedHeadSha, Paths.Count);
}
