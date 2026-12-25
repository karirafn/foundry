using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Shared;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Eligibility.BranchRuleEnforcerTests;

internal sealed class ScriptedEvaluator(
    RepositoryEligibility fullEligibility,
    RepositoryEligibility? reReadEligibility = null,
    bool branchRulesUnavailableOnPlan = false) : IRepositoryEligibilityEvaluator
{
    public int FullEvaluations { get; private set; }

    public int BranchRuleEvaluations { get; private set; }

    public Task EvaluateFullyAndStoreAsync(
        MonitoredRepository repo,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        FullEvaluations++;
        repo.RecordBranchRulesAvailability(branchRulesUnavailableOnPlan, RulesMissing(fullEligibility));
        repo.SetEligibility(fullEligibility);
        return Task.CompletedTask;
    }

    public Task EvaluateBranchRulesAndStoreAsync(
        MonitoredRepository repo,
        CancellationToken cancellationToken)
    {
        BranchRuleEvaluations++;
        RepositoryEligibility reRead = reReadEligibility
            ?? throw new InvalidOperationException("No re-read was scripted.");

        // As the real evaluator: only a read that reached the branch rules records what it found.
        if (reRead is not RepositoryEligibility.Unreachable)
        {
            repo.RecordBranchRulesAvailability(unavailableOnPlan: false, RulesMissing(reRead));
        }

        repo.SetEligibility(reRead);
        return Task.CompletedTask;
    }

    private static bool RulesMissing(RepositoryEligibility eligibility) =>
        eligibility is RepositoryEligibility.Ineligible ineligible
        && ineligible.Violations.Any(v => v.Rule.StartsWith("branch-protection:", StringComparison.Ordinal));
}

internal sealed class RecordingProviderFactory : IIssueProviderFactory
{
    public RecordingProviderFactory(Result applyResult)
    {
        Provider = new ApplyOnlyProvider(applyResult, null);
    }

    public RecordingProviderFactory(Exception applyException)
    {
        Provider = new ApplyOnlyProvider(null, applyException);
    }

    public ApplyOnlyProvider Provider { get; }

    public List<string> TokensUsed { get; } = [];

    public IIssueProvider CreateProvider(Credential credential, string token)
    {
        TokensUsed.Add(token);
        return Provider;
    }
}

internal sealed class ApplyOnlyProvider(Result? applyResult, Exception? applyException) : IIssueProvider
{
    public int ApplyCalls { get; private set; }

    public Task<Result> ApplyBranchRulesAsync(RepositorySlug slug, CancellationToken cancellationToken)
    {
        ApplyCalls++;
        if (applyException is not null)
        {
            throw applyException;
        }

        return Task.FromResult(applyResult!);
    }

    public Task<Result<IssueListing>> GetIssuesAsync(RepositorySlug slug, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<Result<IReadOnlyList<int>>> GetDependenciesAsync(
        RepositorySlug slug, int issueNumber, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<Result<bool>> IsIssueClosedAsync(
        RepositorySlug slug, int issueNumber, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<Result<ReviewFeedback>> GetReviewFeedbackAsync(
        RepositorySlug slug, string pullRequestUrl, DateTimeOffset since, PostedCommentIds postedComments, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<Result<BranchProtection>> GetBranchProtectionAsync(
        RepositorySlug slug, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<Result<bool>> CreateBranchAsync(
        RepositorySlug slug, string branchName, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<Result<bool>> DeleteBranchAsync(
        RepositorySlug slug, string branchName, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<Result<MergeRequestByBranch>> GetMergeRequestByBranchAsync(
        RepositorySlug slug, string branchName, CommitSha? publishedHead, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<Result<BranchCommitSummary>> GetBranchCommitSummaryAsync(
        RepositorySlug slug, string branchName, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<Result<bool>> CanPushAsync(RepositorySlug slug, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<Result<Checks>> GetChecksAsync(
        RepositorySlug slug, string pullRequestUrl, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
