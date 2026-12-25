using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Shared;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Features.ReviewConflict;

/// <summary>
/// The review conflict check (ADR 0128): checks the repository's pull requests waiting in review for a conflict with
/// the default branch, oldest-first, one check-only rebase at a time through the Branch Rebaser, and sends the first
/// conflicting one to a conflict fix with <see cref="ReviewPullRequestConflicted"/> while it holds the repository's
/// slot. A pair already checked is not checked again, so a check costs one provider read when nothing moved. It runs
/// on <see cref="NudgePass.ReviewConflict"/> nudges (a branch push, a check result, a freed slot) and on every
/// scheduled poll (the backstop). <see cref="ReviewConflictCheckCompletedHandler"/> records each result.
/// </summary>
internal sealed class ReviewConflictCheckStep(
    IIssuePollQueries issuePollQueries,
    ReviewConflictQueueStore store,
    IBranchRebaser branchRebaser,
    IIntegrationEventDispatcher integrationEventDispatcher,
    ILogger<ReviewConflictCheckStep> logger)
{
    public async Task RunAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        CancellationToken cancellationToken)
    {
        if (!repository.RebaseAfterRun)
        {
            return;
        }

        LoadedReviewConflictQueue loaded = await store.LoadAsync(repository.Id, cancellationToken);
        IReadOnlyList<ReviewIssueInfo> reviewIssues = await issuePollQueries.GetReviewIssuesAsync(
            repository.Id,
            cancellationToken);

        if (reviewIssues.Any(i => i.VerifiedHeadSha is not null))
        {
            await AdvanceAsync(repository, provider, loaded.Queue, reviewIssues, cancellationToken);
        }

        // A lost save means a conflict check took the slot first: the waiting conflict this pass promoted stays waiting,
        // and the discarded save took its ReviewPullRequestConflicted with it.
        await store.SaveAsync(loaded, cancellationToken);
    }

    private async Task AdvanceAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        ReviewConflictQueue queue,
        IReadOnlyList<ReviewIssueInfo> reviewIssues,
        CancellationToken cancellationToken)
    {
        Result<BranchHead> defaultHead = await provider.GetDefaultBranchHeadAsync(repository.Slug, cancellationToken);
        if (defaultHead is not Result<BranchHead>.Success { Value: BranchHead.Present present })
        {
            logger.LogWarning(
                "Review conflict check of repository '{Slug}' could not read the default branch's head ({Result}); the next push or poll checks again.",
                repository.Slug,
                defaultHead is Result<BranchHead>.Failure failure ? failure.Error.Message : "absent");
            return;
        }

        switch (queue.Advance(reviewIssues, present.Sha))
        {
            case ReviewConflictStep.Check check:
                await branchRebaser.RequestCheckAsync(
                    repository.Id,
                    check.Issue.IssueNumber,
                    check.Issue.BranchName,
                    check.Pair.CheckKey,
                    cancellationToken);
                logger.LogInformation(
                    "Requested a review conflict check of issue #{IssueNumber} in repository '{Slug}' ({CheckKey}).",
                    check.Issue.IssueNumber,
                    repository.Slug,
                    check.Pair.CheckKey);
                break;

            case ReviewConflictStep.Fix fix:
                await integrationEventDispatcher.DispatchAsync(
                    [new ReviewPullRequestConflicted(repository.Id, fix.Issue.IssueNumber, fix.Pair.PullRequestHeadSha)],
                    cancellationToken);
                logger.LogInformation(
                    "Issue #{IssueNumber} in repository '{Slug}' took the free conflict-fix slot; its pull request conflicts with the default branch.",
                    fix.Issue.IssueNumber,
                    repository.Slug);
                break;

            case ReviewConflictStep.Idle:
                break;
        }
    }
}
