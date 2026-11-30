using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Providers.TrackerReads;
using Foundry.Modules.Monitoring.Infrastructure.GitHub;
using Foundry.Shared;

using ProviderChecks = Foundry.Modules.Monitoring.Features.Providers.Checks.Checks;

namespace Foundry.IntegrationTests.Smoke;

/// <summary>
/// One GitHub repository holding one open trigger-labelled issue, behind the provider seams production
/// uses (<see cref="IIssueProviderFactory"/> and <see cref="IGitHubWriteProber"/>). The repository is
/// writable and its default branch protected; the issue's pull request exists once the test opens it.
/// </summary>
internal sealed class FakeGitHub : IIssueProviderFactory, IIssueProvider, IGitHubWriteProber
{
    internal const string Owner = "smoke-owner";
    internal const string Slug = Owner + "/smoke-repo";
    internal const int IssueNumber = 42;
    internal const int BlockerNumber = 7;
    internal const int RelatedOpenIssueNumber = 8;
    internal const string PullRequestUrl = "https://github.com/" + Slug + "/pull/43";

    private static readonly ProviderIssue Issue = new(
        IssueNumber,
        "Smoke: drive an issue through its lifecycle",
        "smoke-author",
        $"https://github.com/{Slug}/issues/{IssueNumber}",
        ["foundry", "feature"],
        "feature");

    private volatile bool _pullRequestOpened;

    public string? OpenedPullRequestTitle { get; private set; }

    public IIssueProvider CreateProvider(Credential credential, string token) => this;

    public Task<Result<WritePermissionProbeResult>> ProbeWriteAccessAsync(
        Uri apiBaseUrl,
        RepositorySlug slug,
        string token,
        CancellationToken cancellationToken)
        => Task.FromResult(Result<WritePermissionProbeResult>.Ok(new WritePermissionProbeResult.Granted()));

    public Task<Result<IssueListing>> GetIssuesAsync(RepositorySlug slug, CancellationToken cancellationToken)
        => Task.FromResult(Result<IssueListing>.Ok(new IssueListing([Issue], IsComplete: true)));

    public Task<Result<IReadOnlyList<int>>> GetDependenciesAsync(RepositorySlug slug, int issueNumber, CancellationToken cancellationToken)
        => Task.FromResult(Result<IReadOnlyList<int>>.Ok([]));

    public Task<Result<bool>> IsIssueClosedAsync(RepositorySlug slug, int issueNumber, CancellationToken cancellationToken)
        => Task.FromResult(Result<bool>.Ok(false));

    public Task<Result<PullRequestState>> GetPullRequestStateAsync(RepositorySlug slug, string pullRequestUrl, CancellationToken cancellationToken)
        => Task.FromResult(Result<PullRequestState>.Ok(
            new PullRequestState.Open(CommitSha.From("0123456789abcdef0123456789abcdef01234567"), IsDraft: false)));

    public Task<Result<ReviewFeedback>> GetReviewFeedbackAsync(RepositorySlug slug, string pullRequestUrl, DateTimeOffset since, PostedCommentIds postedComments, CancellationToken cancellationToken)
        => Task.FromResult(Result<ReviewFeedback>.Ok(new ReviewFeedback([], OmittedCommentCount: 0, NewestCommentAt: null)));

    public Task<Result<BranchProtection>> GetBranchProtectionAsync(RepositorySlug slug, CancellationToken cancellationToken)
        => Task.FromResult(Result<BranchProtection>.Ok(new BranchProtection(
            "main",
            RejectDirectPushes: true,
            RejectForcePushes: true,
            RejectDeletion: true)));

    public Task<Result> ApplyBranchRulesAsync(RepositorySlug slug, CancellationToken cancellationToken)
        => Task.FromResult(Result.Ok());

    public Task<Result<bool>> CreateBranchAsync(RepositorySlug slug, string branchName, CancellationToken cancellationToken)
        => Task.FromResult(Result<bool>.Ok(true));

    public Task<Result<bool>> DeleteBranchAsync(RepositorySlug slug, string branchName, CancellationToken cancellationToken)
        => Task.FromResult(Result<bool>.Ok(true));

    public Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(RepositorySlug slug, string branchName, CommitSha? publishedHead, CancellationToken cancellationToken)
        => Task.FromResult(Result<MergeRequestByBranch>.Ok(_pullRequestOpened
            ? new MergeRequestByBranch(MergeRequestPresence.Open, PullRequestUrl)
            : new MergeRequestByBranch(MergeRequestPresence.None, null)));

    public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(RepositorySlug slug, string branchName, CancellationToken cancellationToken)
        => Task.FromResult(Result<BranchCommitSummary>.Ok(_pullRequestOpened
            ? new BranchCommitSummary(1, "0123456789abcdef0123456789abcdef01234567")
            : new BranchCommitSummary(0, null)));

    public Task<Result<bool>> CanPushAsync(RepositorySlug slug, CancellationToken cancellationToken)
        => Task.FromResult(Result<bool>.Ok(true));

    // Foundry, not the worker, opens the pull request once the run is published (ADR 0100).
    public Task<Result<string>> CreatePullRequestAsync(
        RepositorySlug slug,
        string sourceBranch,
        string title,
        string body,
        CancellationToken cancellationToken)
    {
        OpenedPullRequestTitle = title;
        _pullRequestOpened = true;
        return Task.FromResult(Result<string>.Ok(PullRequestUrl));
    }

    public Task<Result<CommitIdentity>> GetAuthenticatedIdentityAsync(CancellationToken cancellationToken)
        => Task.FromResult(Result<CommitIdentity>.Ok(new CommitIdentity("Smoke Owner", "1+smoke-owner@users.noreply.github.com")));

    // A triage run reads the issue through Foundry (ADR 0098).
    public Task<Result<ProviderIssueContent>> GetIssueContentAsync(RepositorySlug slug, int issueNumber, CancellationToken cancellationToken)
        => Task.FromResult(Result<ProviderIssueContent>.Ok(new ProviderIssueContent(Issue.Title, "Add a smoke-tested feature.", [])));

    // The Tracker Context reads at dispatch. Values follow the shapes the real GitHub client maps from live
    // captures: REST dependencies/blocked_by (X-GitHub-Api-Version 2026-03-10) lists issues by number, and the
    // GraphQL issueOrPullRequest read (rateLimit inside data) carries title, state, labels, closing pull request
    // state and body; the open-issue list is the GraphQL issues(states: OPEN) nodes of number and title.
    public Task<Result<IReadOnlyList<IssueReference>>> GetIssueLinksAsync(RepositorySlug slug, int issueNumber, CancellationToken cancellationToken)
        => Task.FromResult(Result<IReadOnlyList<IssueReference>>.Ok([new IssueReference(BlockerNumber, IssueRelation.BlockedBy)]));

    public Task<Result<ProviderReferencedIssue>> GetReferencedIssueAsync(RepositorySlug slug, int issueNumber, CancellationToken cancellationToken)
        => Task.FromResult(Result<ProviderReferencedIssue>.Ok(new ProviderReferencedIssue(
            "Smoke: the blocking issue",
            IsOpen: false,
            ["feature"],
            ClosingMergeRequestState.Merged,
            "The blocking issue's body.")));

    // Includes the dispatched issue so the reader's self-exclusion shows.
    public Task<Result<IReadOnlyList<OpenIssue>>> GetOpenIssuesAsync(RepositorySlug slug, CancellationToken cancellationToken)
        => Task.FromResult(Result<IReadOnlyList<OpenIssue>>.Ok([
            new OpenIssue(IssueNumber, Issue.Title),
            new OpenIssue(RelatedOpenIssueNumber, "Smoke: a related open issue")]));

    // The run's branch already holds the default-branch head, so the rebase step resolves up to date without a
    // Publisher rebase.
    public Task<Result<bool>> IsAncestorAsync(
        RepositorySlug slug,
        string ancestorRef,
        string branchName,
        CancellationToken cancellationToken)
        => Task.FromResult(Result<bool>.Ok(true));

    // Checks stay pending so the issue rests in checks-pending once the run is tracked.
    public Task<Result<ProviderChecks>> GetChecksAsync(RepositorySlug slug, string pullRequestUrl, CancellationToken cancellationToken)
        => Task.FromResult(Result<ProviderChecks>.Ok(new ProviderChecks.Pending()));
}
