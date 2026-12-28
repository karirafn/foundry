using System.Diagnostics;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.PullRequestWatch;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Watch = Foundry.Modules.Monitoring.Features.PullRequestWatch.PullRequestWatch;

namespace Foundry.Modules.Monitoring.Features.Rebase;

/// <summary>
/// The rebase step (ADR 0087): for every rebase-pending issue, reads whether the pull request branch already holds
/// the default-branch head and, when it does not, asks the Branch Rebaser to rebase it through the Publisher. An
/// up-to-date branch, a check-only pass, a disabled toggle or an exhausted retry budget resolve here; a requested
/// rebase resolves in <see cref="BranchRebaseCompletedHandler"/>. The step runs on every scheduled poll (the backstop,
/// which re-sends a request lost to a restart) and on <see cref="NudgePass.Rebase"/> nudges; its progress is
/// persisted in <see cref="PendingRebase"/>.
/// </summary>
internal sealed class RebaseStep(
    IIssuePollQueries issuePollQueries,
    DbContext dbContext,
    IIntegrationEventDispatcher integrationEventDispatcher,
    IBranchRebaser branchRebaser,
    WebhookNudgeQueue nudgeQueue,
    ILogger<RebaseStep> logger)
{
    /// <summary>
    /// How many rebases of one episode the lease may refuse because the branch moved before the episode resolves
    /// <c>skipped(stale-head)</c>.
    /// </summary>
    internal const int MaxStaleHeadAttempts = 3;

    /// <summary>The ref <see cref="IIssueProvider.IsAncestorAsync"/> resolves to the default-branch head.</summary>
    private const string DefaultBranchHead = "HEAD";

    /// <summary>
    /// Runs the step for every rebase-pending issue of <paramref name="repository"/>, or only
    /// <paramref name="issueNumber"/> when supplied (nudged).
    /// </summary>
    public async Task RunAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        int? issueNumber,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<RebasePendingIssueInfo> pendingIssues = await issuePollQueries.GetRebasePendingIssuesAsync(
            repository.Id,
            cancellationToken);

        Dictionary<int, PendingRebase> progress = await dbContext.Set<PendingRebase>()
            .Where(r => r.MonitoredRepositoryId == repository.Id)
            .ToDictionaryAsync(r => r.IssueNumber, cancellationToken);

        if (issueNumber is null)
        {
            // Forget progress for issues that left rebase-pending (resolved, closed or untracked).
            HashSet<int> pendingNumbers = pendingIssues.Select(i => i.IssueNumber).ToHashSet();
            dbContext.Set<PendingRebase>().RemoveRange(progress.Values.Where(r => !pendingNumbers.Contains(r.IssueNumber)));
        }

        List<IIntegrationEvent> events = [];

        // HTTP calls are sequential: rebase-pending issues per repository are expected to be small (design decision D6).
        foreach (RebasePendingIssueInfo pending in pendingIssues)
        {
            if (issueNumber is { } targetNumber && pending.IssueNumber != targetNumber)
            {
                continue;
            }

            PendingRebase rebase = TrackEpisode(repository, pending, progress);

            if (rebase.IsResolved)
            {
                // Resolved earlier; the issue leaves rebase-pending once the outbox delivers the outcome.
                continue;
            }

            if (!rebase.IsDue(now))
            {
                ScheduleNudge(repository, pending.IssueNumber, rebase.NextAttemptAt);
                continue;
            }

            StepResult result = await StepSafelyAsync(repository, provider, pending, cancellationToken);
            await ApplyAsync(repository, pending, rebase, result, now, events, cancellationToken);
        }

        await integrationEventDispatcher.DispatchAsync(events, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private PendingRebase TrackEpisode(
        MonitoredRepository repository,
        RebasePendingIssueInfo pending,
        Dictionary<int, PendingRebase> progress)
    {
        if (!progress.TryGetValue(pending.IssueNumber, out PendingRebase? rebase))
        {
            rebase = PendingRebase.Start(repository.Id, pending.IssueNumber, pending.EnteredRebasePendingAt);
            dbContext.Set<PendingRebase>().Add(rebase);
            progress[pending.IssueNumber] = rebase;
            return rebase;
        }

        if (!rebase.IsForEpisode(pending.EnteredRebasePendingAt))
        {
            rebase.Restart(pending.EnteredRebasePendingAt);
        }

        return rebase;
    }

    private async Task ApplyAsync(
        MonitoredRepository repository,
        RebasePendingIssueInfo pending,
        PendingRebase rebase,
        StepResult result,
        DateTimeOffset now,
        List<IIntegrationEvent> events,
        CancellationToken cancellationToken)
    {
        switch (result)
        {
            case StepResult.Resolved resolved:
                Resolve(repository, pending.IssueNumber, rebase, resolved.Outcome, resolved.Reason, now, events);
                break;

            case StepResult.Closed closed:
                events.Add(closed.Event);
                rebase.MarkResolved(now);
                break;

            case StepResult.Behind:
                // A request already queued or running for this episode makes this a no-op, so re-sending one the
                // Branch Rebaser still holds (a paused host, Docker down) spends no budget.
                await branchRebaser.RequestAsync(
                    repository.Id,
                    pending.IssueNumber,
                    pending.EnteredRebasePendingAt,
                    pending.BranchName,
                    cancellationToken);
                rebase.RecordRequested(now);
                logger.LogInformation(
                    "Requested a rebase of issue #{IssueNumber}'s branch '{Branch}' in '{Slug}'.",
                    pending.IssueNumber,
                    pending.BranchName,
                    repository.Slug);
                ScheduleNudge(repository, pending.IssueNumber, rebase.NextAttemptAt);
                break;

            case StepResult.Idle:
                break;

            case StepResult.Transient transient:
                bool exhausted = rebase.RecordTransientFailure(now);
                logger.LogWarning(
                    "Rebase of issue #{IssueNumber} in '{Slug}' hit a transient failure ({Attempt}/{Max}): {Error}",
                    pending.IssueNumber,
                    repository.Slug,
                    rebase.TransientFailures,
                    PendingRebase.MaxTransientFailures,
                    transient.Message);

                if (exhausted)
                {
                    Resolve(
                        repository,
                        pending.IssueNumber,
                        rebase,
                        RebaseOutcomes.Skipped,
                        RebaseSkipReasons.ProviderError,
                        now,
                        events);
                    return;
                }

                ScheduleNudge(repository, pending.IssueNumber, rebase.NextAttemptAt);
                break;
        }
    }

    private void Resolve(
        MonitoredRepository repository,
        int issueNumber,
        PendingRebase rebase,
        string outcome,
        string? reason,
        DateTimeOffset now,
        List<IIntegrationEvent> events)
    {
        events.Add(new RebaseResolved(repository.Id, issueNumber, outcome, reason));
        rebase.MarkResolved(now);
        logger.LogInformation(
            "Rebase of issue #{IssueNumber} in '{Slug}' resolved {Outcome} {Reason}.",
            issueNumber,
            repository.Slug,
            outcome,
            reason);
    }

    private static async Task<StepResult> StepSafelyAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        RebasePendingIssueInfo pending,
        CancellationToken cancellationToken)
    {
        try
        {
            return await StepAsync(repository, provider, pending, cancellationToken);
        }
        catch (HttpRequestException ex)
        {
            return new StepResult.Transient(ex.Message);
        }
        catch (TaskCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient timeout.
            return new StepResult.Transient(ex.Message);
        }
    }

    private static async Task<StepResult> StepAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        RebasePendingIssueInfo pending,
        CancellationToken cancellationToken)
    {
        // The toggle is read at rebase time, not snapshotted when the issue entered rebase-pending.
        if (!repository.RebaseAfterRun)
        {
            return new StepResult.Resolved(RebaseOutcomes.Disabled);
        }

        StepResult? closed = await DetectClosedAsync(repository, provider, pending, cancellationToken);
        if (closed is not null)
        {
            return closed;
        }

        Result<bool> upToDate = await provider.IsAncestorAsync(
            repository.Slug,
            DefaultBranchHead,
            pending.BranchName,
            cancellationToken);

        return upToDate switch
        {
            Result<bool>.Success { Value: true } => new StepResult.Resolved(RebaseOutcomes.UpToDate),

            // A Before Ready rebase that spent its rounds (ADR 0128) only reads the branch: behind, it enters review
            // as skipped(fell-behind).
            Result<bool>.Success when pending.CheckOnly => Skipped(RebaseSkipReasons.FellBehind),
            Result<bool>.Success => new StepResult.Behind(),
            Result<bool>.Failure { Error.Code: RunPublishingErrors.RefNotFoundCode } => Skipped(RebaseSkipReasons.NotFound),
            Result<bool>.Failure failure => new StepResult.Transient(failure.Error.Message),
            _ => throw new UnreachableException($"Unhandled ancestry result: {upToDate}"),
        };
    }

    /// <summary>
    /// A pull request (or issue) closed while rebase-pending takes the same Complete / Fail transitions as a
    /// checks-pending one. A merged pull request raises nothing: the issue completes when its provider issue closes.
    /// </summary>
    private static async Task<StepResult?> DetectClosedAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        RebasePendingIssueInfo pending,
        CancellationToken cancellationToken)
    {
        Result<PullRequestWayOut> wayOutResult = await Watch.ReadAsync(
            provider,
            repository.Slug,
            pending.IssueNumber,
            pending.PullRequestUrl,
            cancellationToken);

        return wayOutResult switch
        {
            Result<PullRequestWayOut>.Failure failure => new StepResult.Transient(failure.Error.Message),
            Result<PullRequestWayOut>.Success { Value: PullRequestWayOut.IssueClosed closed } =>
                new StepResult.Closed(new ProviderIssueClosed(repository.Id, pending.IssueNumber, closed.PullRequestMerged)),
            Result<PullRequestWayOut>.Success { Value: PullRequestWayOut.PullRequestClosed } =>
                new StepResult.Closed(new ProviderPullRequestClosed(repository.Id, pending.IssueNumber)),

            // Merged: nothing to rebase; the issue completes on a later poll when its provider issue closes.
            Result<PullRequestWayOut>.Success { Value: PullRequestWayOut.Merged } => new StepResult.Idle(),
            _ => null,
        };
    }

    private void ScheduleNudge(MonitoredRepository repository, int issueNumber, DateTimeOffset? notBefore)
    {
        nudgeQueue.TryEnqueue(new Nudge(new NudgeKey(repository.Id, NudgePass.Rebase, issueNumber), notBefore));
    }

    private static StepResult.Resolved Skipped(string reason) => new(RebaseOutcomes.Skipped, reason);

    /// <summary>The wire discriminators of <see cref="RebaseResolved.Outcome"/>.</summary>
    internal static class RebaseOutcomes
    {
        public const string UpToDate = "up_to_date";
        public const string Rebased = "rebased";
        public const string Disabled = "disabled";
        public const string Skipped = "skipped";
        public const string Conflict = "conflict";
    }

    private abstract record StepResult
    {
        public sealed record Resolved(string Outcome, string? Reason = null) : StepResult;

        public sealed record Closed(IIntegrationEvent Event) : StepResult;

        public sealed record Behind : StepResult;

        public sealed record Idle : StepResult;

        public sealed record Transient(string Message) : StepResult;
    }
}
