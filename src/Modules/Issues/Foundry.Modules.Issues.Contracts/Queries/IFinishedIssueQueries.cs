namespace Foundry.Modules.Issues.Contracts;

public interface IFinishedIssueQueries
{
    /// <summary>
    /// The issue with what a run that reads it without claiming it needs; <see langword="null"/> when the issue no longer
    /// exists or its repository no longer resolves.
    /// </summary>
    Task<FinishedIssueDispatch?> GetFinishedIssueAsync(IssueId issueId, CancellationToken cancellationToken);
}
