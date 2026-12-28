using System.Diagnostics;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Outcomes = Foundry.Modules.Monitoring.Features.Rebase.RebaseStep.RebaseOutcomes;

namespace Foundry.Modules.Monitoring.Features.Rebase;

/// <summary>
/// Resolves the rebase episode the Branch Rebaser finished (ADR 0087): maps its <see cref="BranchRebaseOutcome"/> to
/// <see cref="RebaseResolved"/>, or spends one of the episode's stale-head or transient budgets and nudges the rebase
/// step to ask again. An outcome for an episode that already resolved, restarted or was forgotten is ignored, and so
/// is a conflict check's completion (one with a <see cref="BranchRebaseCompleted.CheckKey"/>).
/// </summary>
[IntegrationEventHandlerIdentity("Monitoring.BranchRebaseCompleted")]
internal sealed class BranchRebaseCompletedHandler(
    DbContext dbContext,
    IIntegrationEventDispatcher integrationEventDispatcher,
    WebhookNudgeQueue nudgeQueue,
    TimeProvider timeProvider,
    ILogger<BranchRebaseCompletedHandler> logger)
    : IIntegrationEventHandler<BranchRebaseCompleted>
{
    public async Task HandleAsync(BranchRebaseCompleted @event, CancellationToken cancellationToken)
    {
        if (@event.CheckKey is not null)
        {
            logger.LogDebug(
                "Ignored a check-only completion for issue #{IssueNumber} in repository {RepositoryId}: a conflict check never resolves a rebase episode.",
                @event.IssueNumber,
                @event.RepositoryId.Value);
            return;
        }

        PendingRebase? rebase = await dbContext.Set<PendingRebase>()
            .FirstOrDefaultAsync(
                r => r.MonitoredRepositoryId == @event.RepositoryId && r.IssueNumber == @event.IssueNumber,
                cancellationToken);

        if (rebase is null || rebase.IsResolved || !rebase.IsForEpisode(@event.EnteredRebasePendingAt))
        {
            logger.LogInformation(
                "Ignored a {Outcome} rebase of issue #{IssueNumber} in repository {RepositoryId}: its episode is no longer pending.",
                @event.Outcome.GetType().Name,
                @event.IssueNumber,
                @event.RepositoryId.Value);
            return;
        }

        DateTimeOffset now = timeProvider.GetUtcNow();

        (string Outcome, string? Reason)? resolution = Resolve(@event.Outcome, rebase, now);

        if (resolution is { } resolved)
        {
            await integrationEventDispatcher.DispatchAsync(
                [new RebaseResolved(@event.RepositoryId, @event.IssueNumber, resolved.Outcome, resolved.Reason)],
                cancellationToken);
            rebase.MarkResolved(now);
            logger.LogInformation(
                "Rebase of issue #{IssueNumber} in repository {RepositoryId} resolved {Outcome} {Reason}.",
                @event.IssueNumber,
                @event.RepositoryId.Value,
                resolved.Outcome,
                resolved.Reason);
        }
        else
        {
            logger.LogWarning(
                "Rebase of issue #{IssueNumber} in repository {RepositoryId} ended {Outcome} (stale heads {StaleHeads}/{MaxStaleHeads}, transient failures {Transient}/{MaxTransient}); asking again.",
                @event.IssueNumber,
                @event.RepositoryId.Value,
                @event.Outcome,
                rebase.StaleHeadAttempts,
                RebaseStep.MaxStaleHeadAttempts,
                rebase.TransientFailures,
                PendingRebase.MaxTransientFailures);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        if (resolution is null)
        {
            nudgeQueue.TryEnqueue(new Nudge(
                new NudgeKey(@event.RepositoryId, NudgePass.Rebase, @event.IssueNumber),
                rebase.NextAttemptAt));
        }
    }

    /// <summary>
    /// The outcome and skip reason <paramref name="outcome"/> resolves the episode with, or <see langword="null"/> when
    /// a stale head or a transient failure leaves budget to ask again.
    /// </summary>
    private static (string Outcome, string? Reason)? Resolve(
        BranchRebaseOutcome outcome,
        PendingRebase rebase,
        DateTimeOffset now)
    {
        switch (outcome)
        {
            case BranchRebaseOutcome.UpToDate:
                return (Outcomes.UpToDate, null);
            case BranchRebaseOutcome.Rebased:
                return (Outcomes.Rebased, null);
            case BranchRebaseOutcome.Conflict:
                return (Outcomes.Conflict, null);
            case BranchRebaseOutcome.AlreadyUpstream:
                return (Outcomes.Skipped, RebaseSkipReasons.AlreadyUpstream);
            case BranchRebaseOutcome.ForcePushProtected:
                return (Outcomes.Skipped, RebaseSkipReasons.ForcePushProtected);
            case BranchRebaseOutcome.NotFound:
                return (Outcomes.Skipped, RebaseSkipReasons.NotFound);
            case BranchRebaseOutcome.PermissionDenied:
                return (Outcomes.Skipped, RebaseSkipReasons.PermissionDenied);
            case BranchRebaseOutcome.StaleHead:
                bool staleHeadsExhausted = rebase.RecordStaleHead(RebaseStep.MaxStaleHeadAttempts);
                return staleHeadsExhausted ? (Outcomes.Skipped, RebaseSkipReasons.StaleHead) : null;
            case BranchRebaseOutcome.Transient:
                bool transientExhausted = rebase.RecordTransientFailure(now);
                return transientExhausted ? (Outcomes.Skipped, RebaseSkipReasons.ProviderError) : null;
            default:
                throw new UnreachableException($"Unhandled branch rebase outcome {outcome}.");
        }
    }
}
