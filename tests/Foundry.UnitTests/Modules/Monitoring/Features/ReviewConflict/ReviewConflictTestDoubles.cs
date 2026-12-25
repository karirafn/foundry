using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Shared;

namespace Foundry.UnitTests.Modules.Monitoring.Features.ReviewConflict;

/// <summary>An <see cref="IIssuePollQueries"/> that reads only the review issues a test sets.</summary>
internal sealed class ReviewIssuePollQueries : IIssuePollQueries
{
    public List<ReviewIssueInfo> ReviewIssues { get; } = [];

    public Task<IReadOnlyList<AwaitingInputIssueInfo>> GetAwaitingInputIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<AwaitingInputIssueInfo>>([]);

    public Task<IReadOnlySet<int>> GetKnownIssueNumbersAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());

    public Task<IReadOnlyDictionary<int, IssueSnapshot>> GetIssueSnapshotsAsync(
        MonitoredRepositoryId repositoryId,
        IReadOnlySet<int> issueNumbers,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyDictionary<int, IssueSnapshot>>(new Dictionary<int, IssueSnapshot>());

    public Task<IReadOnlyList<DependencyEdge>> GetDependencyGraphAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<DependencyEdge>>([]);

    public Task<IReadOnlyList<ReviewStepIssueInfo>> GetReviewStepIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<ReviewStepIssueInfo>>([]);


    public Task<IReadOnlyList<QueuedRevisionIssueInfo>> GetQueuedRevisionIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>

        Task.FromResult<IReadOnlyList<QueuedRevisionIssueInfo>>([]);

    public Task<IReadOnlyList<MarkReadyPendingIssueInfo>> GetMarkReadyPendingIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<MarkReadyPendingIssueInfo>>([]);

    public Task<IReadOnlyList<ReviewIssueInfo>> GetReviewIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ReviewIssueInfo>>(ReviewIssues);

    public Task<IReadOnlyList<MergePendingIssueInfo>> GetMergePendingIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<MergePendingIssueInfo>>([]);

    public Task<IReadOnlyList<MergeQueueIssueInfo>> GetMergeQueueIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<MergeQueueIssueInfo>>([]);

    public Task<IReadOnlyList<RebasePendingIssueInfo>> GetRebasePendingIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<RebasePendingIssueInfo>>([]);

    public Task<IReadOnlyList<ChecksPendingIssueInfo>> GetChecksPendingIssuesAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<ChecksPendingIssueInfo>>([]);

    public Task<IReadOnlySet<int>> GetUnpublishedRunIssueNumbersAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());

    public Task<IReadOnlySet<int>> GetUntrackableIssueNumbersAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());

    public Task<IReadOnlySet<int>> GetDispatchCandidateIssueNumbersAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());
}

/// <summary>An <see cref="IIssueQueries"/> that reads only the issue summaries a test sets.</summary>
internal sealed class IssueSummaryQueries : IIssueQueries
{
    public Dictionary<IssueId, IssueSummary> Summaries { get; } = [];

    public Task<IReadOnlyList<IssueSummary>> GetIssueSummariesAsync(
        MonitoredRepositoryId? repositoryId,
        CancellationToken cancellationToken)
        => Task.FromResult<IReadOnlyList<IssueSummary>>([]);

    public Task<IssueSummary?> GetIssueSummaryAsync(
        IssueId issueId,
        CancellationToken cancellationToken)
        => Task.FromResult(Summaries.GetValueOrDefault(issueId));

    public Task<Result<IssueDetail>> GetIssueDetailAsync(
        IssueId issueId,
        CancellationToken cancellationToken)
        => Task.FromResult(Result<IssueDetail>.Fail(IssueErrors.NotFound(issueId)));

    public Task<IReadOnlyList<IssueSummary>> GetActiveIssueSummariesAsync(
        MonitoredRepositoryId? repositoryId,
        IReadOnlyCollection<string>? states,
        CancellationToken cancellationToken)
        => throw new NotImplementedException();

    public Task<PagedIssues> GetResolvedIssueSummariesAsync(
        MonitoredRepositoryId? repositoryId,
        IReadOnlyCollection<string> states,
        string? cursor,
        int limit,
        CancellationToken cancellationToken)
        => throw new NotImplementedException();

    public Task<IssueStateCounts> GetIssueStateCountsAsync(
        MonitoredRepositoryId? repositoryId,
        CancellationToken cancellationToken)
        => throw new NotImplementedException();
}

/// <summary>An <see cref="IReviewCycleQueries"/> answering the review-cycle issue numbers a test sets.</summary>
internal sealed class StubReviewCycleQueries : IReviewCycleQueries
{
    public HashSet<int> IssueNumbers { get; } = [];

    /// <summary>Runs once, on the next read: a concurrent scope saving between this scope's load and save.</summary>
    public Func<Task>? BeforeNextRead { get; set; }

    public async Task<IReadOnlySet<int>> GetReviewCycleIssueNumbersAsync(
        MonitoredRepositoryId repositoryId,
        CancellationToken cancellationToken)
    {
        if (BeforeNextRead is { } concurrent)
        {
            BeforeNextRead = null;
            await concurrent();
        }

        return new HashSet<int>(IssueNumbers);
    }
}

/// <summary>An <see cref="IIssueProvider"/> that answers the default branch's head and counts the reads.</summary>
internal sealed class DefaultHeadProvider : IIssueProvider
{
    public Result<BranchHead> DefaultHead { get; set; } = Result<BranchHead>.Ok(new BranchHead.Absent());

    public int DefaultHeadReads { get; private set; }

    public Task<Result<BranchHead>> GetDefaultBranchHeadAsync(RepositorySlug slug, CancellationToken cancellationToken)
    {
        DefaultHeadReads++;
        return Task.FromResult(DefaultHead);
    }

    public Task<Result<bool>> IsAncestorAsync(
        RepositorySlug slug,
        string ancestorRef,
        string branchName,
        CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public Task<Result<bool>> IsIssueClosedAsync(
        RepositorySlug slug,
        int issueNumber,
        CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public Task<Result<PullRequestState>> GetPullRequestStateAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public Task<Result<IssueListing>> GetIssuesAsync(RepositorySlug slug, CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public Task<Result<IReadOnlyList<int>>> GetDependenciesAsync(
        RepositorySlug slug,
        int issueNumber,
        CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public Task<Result<ReviewFeedback>> GetReviewFeedbackAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        DateTimeOffset since,
        PostedCommentIds postedComments,
        CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public Task<Result<BranchProtection>> GetBranchProtectionAsync(RepositorySlug slug, CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public Task<Result> ApplyBranchRulesAsync(RepositorySlug slug, CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public Task<Result<bool>> CreateBranchAsync(RepositorySlug slug, string branchName, CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public Task<Result<bool>> DeleteBranchAsync(RepositorySlug slug, string branchName, CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(
        RepositorySlug slug,
        string branchName,
        CommitSha? publishedHead,
        CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
        RepositorySlug slug,
        string branchName,
        CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public Task<Result<bool>> CanPushAsync(RepositorySlug slug, CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public Task<Result<Checks>> GetChecksAsync(RepositorySlug slug, string pullRequestUrl, CancellationToken cancellationToken)
        => throw new NotSupportedException();
}

/// <summary>An <see cref="IBranchRebaser"/> that records the conflict checks it is asked for.</summary>
internal sealed class RecordingCheckRebaser : IBranchRebaser
{
    public List<(MonitoredRepositoryId RepositoryId, int IssueNumber, string Branch, string CheckKey)> Checks { get; } = [];

    public Task RequestAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        DateTimeOffset enteredRebasePendingAt,
        string branchName,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException("The review conflict check never asks for a rebase.");

    public Task RequestCheckAsync(
        MonitoredRepositoryId repositoryId,
        int issueNumber,
        string branchName,
        string checkKey,
        CancellationToken cancellationToken)
    {
        Checks.Add((repositoryId, issueNumber, branchName, checkKey));
        return Task.CompletedTask;
    }
}
