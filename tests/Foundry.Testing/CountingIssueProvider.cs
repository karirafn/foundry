using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Providers.RootDirectory;
using Foundry.Modules.Monitoring.Features.Providers.TrackerReads;
using Foundry.Shared;

namespace Foundry.Testing;

/// <summary>
/// A test double for <see cref="IIssueProvider"/> that counts every provider call
/// and returns configurable data. Use with the real <c>RepositoryPoller.PollAsync</c>
/// to assert invariance — the counter lives on the fake, not on production code.
/// </summary>
internal sealed class CountingIssueProvider : IIssueProvider
{
    private readonly IReadOnlyList<ProviderIssue> _issues;
    private readonly IReadOnlyList<int> _dependencies;

    internal CountingIssueProvider(IReadOnlyList<ProviderIssue>? issues = null, IReadOnlyList<int>? dependencies = null)
    {
        _issues = issues ?? [];
        _dependencies = dependencies ?? [];
    }

    public int TotalCalls { get; private set; }
    public int GetIssuesCallCount { get; private set; }

    /// <summary>What <see cref="IsIssueClosedAsync"/> answers for every issue.</summary>
    public bool IssueClosed { get; set; }

    /// <summary>What <see cref="GetPullRequestStateAsync"/> answers for every pull request.</summary>
    public PullRequestState PullRequest { get; set; } =
        new PullRequestState.Open(CommitSha.From("0123456789abcdef0123456789abcdef01234567"), IsDraft: false);
    public int GetDependenciesCallCount { get; private set; }
    public int IsIssueClosedCallCount { get; private set; }
    public int GetPullRequestStateCallCount { get; private set; }
    public int GetReviewFeedbackCallCount { get; private set; }
    public int GetBranchProtectionCallCount { get; private set; }
    public int CreateBranchCallCount { get; private set; }
    public int DeleteBranchCallCount { get; private set; }
    public int ApplyBranchRulesCallCount { get; private set; }
    public int UpsertWebhookCallCount { get; private set; }
    public int TestWebhookCallCount { get; private set; }

    /// <summary>Slugs whose webhook registration the provider refuses with a provider error.</summary>
    public HashSet<string> FailingWebhookSlugs { get; } = new(StringComparer.Ordinal);

    public int GetMergeRequestByBranchCallCount { get; private set; }
    public int GetBranchCommitSummaryCallCount { get; private set; }
    public int CanPushCallCount { get; private set; }
    public int GetChecksCallCount { get; private set; }
    public int ListRootDirectoryCallCount { get; private set; }
    public int ReadBlobCallCount { get; private set; }

    /// <summary>The answer to every root directory listing; an empty root by default.</summary>
    public Result<RootDirectoryListing> RootListing { get; set; } =
        Result<RootDirectoryListing>.Ok(new RootDirectoryListing.Listed([], ETag: null));

    /// <summary>The ETag passed to the last root directory listing.</summary>
    public string? LastIfNoneMatch { get; private set; }

    /// <summary>Blob contents by SHA; a SHA not here fails the read.</summary>
    public Dictionary<string, Result<string>> Blobs { get; } = [];

    /// <summary>When set, the listing call fails with this error instead of returning the configured issues.</summary>
    public Error? ListingError { get; set; }

    /// <summary>What <see cref="GetDefaultBranchHeadAsync"/> answers; the interface's not-supported failure by default.</summary>
    public Result<BranchHead> DefaultBranchHead { get; set; } = Result<BranchHead>.Fail(TrackerReadErrors.NotSupported());

    public int GetDefaultBranchHeadCallCount { get; private set; }

    public Task<Result<BranchHead>> GetDefaultBranchHeadAsync(RepositorySlug slug, CancellationToken cancellationToken)
    {
        GetDefaultBranchHeadCallCount++;
        return Task.FromResult(DefaultBranchHead);
    }

    public Task<Result<IssueListing>> GetIssuesAsync(
        RepositorySlug slug,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        GetIssuesCallCount++;
        if (ListingError is not null)
        {
            return Task.FromResult(Result<IssueListing>.Fail(ListingError));
        }

        return Task.FromResult(Result<IssueListing>.Ok(new IssueListing(_issues, IsComplete: true)));
    }

    public Task<Result<IReadOnlyList<int>>> GetDependenciesAsync(
        RepositorySlug slug,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        GetDependenciesCallCount++;
        return Task.FromResult(Result<IReadOnlyList<int>>.Ok(_dependencies));
    }

    public Task<Result<bool>> IsIssueClosedAsync(
        RepositorySlug slug,
        int issueNumber,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        IsIssueClosedCallCount++;
        return Task.FromResult(Result<bool>.Ok(IssueClosed));
    }

    public Task<Result<PullRequestState>> GetPullRequestStateAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        GetPullRequestStateCallCount++;
        return Task.FromResult(Result<PullRequestState>.Ok(PullRequest));
    }

    public Task<Result<ReviewFeedback>> GetReviewFeedbackAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        DateTimeOffset since,
        PostedCommentIds postedComments,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        GetReviewFeedbackCallCount++;
        return Task.FromResult(Result<ReviewFeedback>.Ok(new ReviewFeedback([], OmittedCommentCount: 0, NewestCommentAt: null)));
    }

    public Task<Result<BranchProtection>> GetBranchProtectionAsync(
        RepositorySlug slug,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        GetBranchProtectionCallCount++;
        return Task.FromResult(
            Result<BranchProtection>.Ok(new BranchProtection("main", true, true, true)));
    }

    public Task<Result> ApplyBranchRulesAsync(

        RepositorySlug slug,

        CancellationToken cancellationToken)

    {

        TotalCalls++;

        ApplyBranchRulesCallCount++;

        return Task.FromResult(Result.Ok());

    }

    public Task<Result<WebhookUpsert>> UpsertWebhookAsync(
        RepositorySlug slug,
        WebhookHookSpec spec,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        UpsertWebhookCallCount++;
        return Task.FromResult(FailingWebhookSlugs.Contains(slug.FullPath)
            ? Result<WebhookUpsert>.Fail(new Error("Test.ProviderError", "Refused by the test provider."))
            : Result<WebhookUpsert>.Ok(new WebhookUpsert(WebhookUpsertKind.Updated, 1)));
    }

    public Task<Result> TestWebhookAsync(
        RepositorySlug slug,
        long providerHookId,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        TestWebhookCallCount++;
        return Task.FromResult(Result.Ok());
    }


    public Task<Result<bool>> CreateBranchAsync(
        RepositorySlug slug,
        string branchName,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        CreateBranchCallCount++;
        return Task.FromResult(Result<bool>.Ok(true));
    }

    public Task<Result<bool>> DeleteBranchAsync(
        RepositorySlug slug,
        string branchName,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        DeleteBranchCallCount++;
        return Task.FromResult(Result<bool>.Ok(true));
    }

    public Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(
        RepositorySlug slug,
        string branchName,
        CommitSha? publishedHead,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        GetMergeRequestByBranchCallCount++;
        return Task.FromResult(
            Result<MergeRequestByBranch>.Ok(new MergeRequestByBranch(MergeRequestPresence.None, null)));
    }

    public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
        RepositorySlug slug,
        string branchName,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        GetBranchCommitSummaryCallCount++;
        return Task.FromResult(
            Result<BranchCommitSummary>.Fail(new Error("Provider.NoCommit", "No commit found")));
    }

    public Task<Result<bool>> CanPushAsync(
        RepositorySlug slug,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        CanPushCallCount++;
        return Task.FromResult(Result<bool>.Ok(true));
    }

    public Task<Result<Checks>> GetChecksAsync(
        RepositorySlug slug,
        string pullRequestUrl,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        GetChecksCallCount++;
        return Task.FromResult(Result<Checks>.Ok(new Checks.NoneDetected()));
    }

    public Task<Result<RootDirectoryListing>> ListRootDirectoryAsync(
        RepositorySlug slug,
        string? ifNoneMatch,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        ListRootDirectoryCallCount++;
        LastIfNoneMatch = ifNoneMatch;
        return Task.FromResult(RootListing);
    }

    public Task<Result<string>> ReadBlobAsync(
        RepositorySlug slug,
        string blobSha,
        CancellationToken cancellationToken)
    {
        TotalCalls++;
        ReadBlobCallCount++;
        return Task.FromResult(Blobs.TryGetValue(blobSha, out Result<string>? blob)
            ? blob
            : Result<string>.Fail(new Error("Provider.NotFound", $"No blob {blobSha}.")));
    }
}
