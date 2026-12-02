using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Providers.IssueFiling;
using Foundry.Shared;

namespace Foundry.UnitTests.Modules.Monitoring.Features.SuggestionFiling.SuggestionIssueRequestedHandlerTests;

/// <summary>A provider answering the filing calls from scripted results and recording each call.</summary>
internal sealed class FilingIssueProvider : IIssueProvider
{
    public Result<MarkerSearch> SearchResult { get; set; } = Result<MarkerSearch>.Ok(new MarkerSearch.NotFound());

    public Result<IReadOnlyList<string>> LabelsResult { get; set; } =
        Result<IReadOnlyList<string>>.Ok(["foundry", "feature", "bug"]);

    /// <summary>The labels the created issue reads back with; <see langword="null"/> echoes the requested ones.</summary>
    public IReadOnlyList<string>? AppliedLabels { get; set; }

    public Error? CreateFailure { get; set; }

    public List<string> Calls { get; } = [];

    public string? CreatedBody { get; private set; }

    public IReadOnlyList<string>? RequestedLabels { get; private set; }

    public Task<Result<MarkerSearch>> FindIssueByMarkerAsync(RepositorySlug slug, string marker, CancellationToken cancellationToken)
    {
        Calls.Add($"search {slug} {marker}");
        return Task.FromResult(SearchResult);
    }

    public Task<Result<IReadOnlyList<string>>> ListLabelsAsync(RepositorySlug slug, CancellationToken cancellationToken)
    {
        Calls.Add($"labels {slug}");
        return Task.FromResult(LabelsResult);
    }

    public Task<Result<FiledIssue>> CreateIssueAsync(
        RepositorySlug slug,
        string title,
        string body,
        IReadOnlyList<string> labels,
        CancellationToken cancellationToken)
    {
        Calls.Add($"create {slug} {title}");
        CreatedBody = body;
        RequestedLabels = labels;
        return Task.FromResult(CreateFailure is { } error
            ? Result<FiledIssue>.Fail(error)
            : Result<FiledIssue>.Ok(new FiledIssue(31, "https://github.com/owner/repo/issues/31", AppliedLabels ?? labels)));
    }

    public Task<Result<bool>> IsIssueClosedAsync(RepositorySlug slug, int issueNumber, CancellationToken cancellationToken)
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
