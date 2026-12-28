using System.Diagnostics;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.PullRequestWatch;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Watch = Foundry.Modules.Monitoring.Features.PullRequestWatch.PullRequestWatch;

namespace Foundry.Modules.Monitoring.Features.MarkReady;

/// <summary>
/// The mark-ready step (ADR 0120): for every mark-ready-pending issue, reads its pull request, marks a draft ready
/// through the provider, and records a <see cref="MarkReadyResolved"/> outcome. Transient failures back off and, once
/// the budget in <see cref="PendingMarkReady"/> is spent, fail open with <c>Marked: false</c>, so the issue never
/// stays in the state. It runs on every scheduled poll (the backstop) and on <see cref="NudgePass.MarkReady"/> nudges.
/// No other pass reads mark-ready-pending issues, so the step raises the closure events itself, as the rebase step does.
/// </summary>
internal sealed class MarkReadyStep(
    IIssuePollQueries issuePollQueries,
    DbContext dbContext,
    IIntegrationEventDispatcher integrationEventDispatcher,
    WebhookNudgeQueue nudgeQueue,
    ILogger<MarkReadyStep> logger)
{
    /// <summary>
    /// Runs the step for every mark-ready-pending issue of <paramref name="repository"/>, or only
    /// <paramref name="issueNumber"/> when supplied (nudged).
    /// </summary>
    public async Task RunAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        int? issueNumber,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<MarkReadyPendingIssueInfo> pendingIssues = await issuePollQueries.GetMarkReadyPendingIssuesAsync(
            repository.Id,
            cancellationToken);

        Dictionary<int, PendingMarkReady> progress = await dbContext.Set<PendingMarkReady>()
            .Where(m => m.MonitoredRepositoryId == repository.Id)
            .ToDictionaryAsync(m => m.IssueNumber, cancellationToken);

        if (issueNumber is null)
        {
            // Forget progress for issues that left mark-ready-pending (resolved, closed or untracked).
            HashSet<int> pendingNumbers = pendingIssues.Select(i => i.IssueNumber).ToHashSet();
            dbContext.Set<PendingMarkReady>()
                .RemoveRange(progress.Values.Where(m => !pendingNumbers.Contains(m.IssueNumber)));
        }

        List<IIntegrationEvent> events = [];

        foreach (MarkReadyPendingIssueInfo pending in pendingIssues)
        {
            if (issueNumber is { } targetNumber && pending.IssueNumber != targetNumber)
            {
                continue;
            }

            PendingMarkReady markReady = TrackEpisode(repository, pending, progress);

            if (markReady.IsResolved)
            {
                // Resolved earlier; the issue leaves mark-ready-pending once the outbox delivers the outcome.
                continue;
            }

            if (!markReady.IsDue(now))
            {
                ScheduleNudge(repository, pending.IssueNumber, markReady.NextAttemptAt);
                continue;
            }

            StepResult result = await StepSafelyAsync(repository, provider, pending, cancellationToken);
            Apply(repository, pending, markReady, result, now, events);
        }

        await integrationEventDispatcher.DispatchAsync(events, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private PendingMarkReady TrackEpisode(
        MonitoredRepository repository,
        MarkReadyPendingIssueInfo pending,
        Dictionary<int, PendingMarkReady> progress)
    {
        if (!progress.TryGetValue(pending.IssueNumber, out PendingMarkReady? markReady))
        {
            markReady = PendingMarkReady.Start(repository.Id, pending.IssueNumber, pending.EnteredStateAt);
            dbContext.Set<PendingMarkReady>().Add(markReady);
            progress[pending.IssueNumber] = markReady;
            return markReady;
        }

        if (!markReady.IsForEpisode(pending.EnteredStateAt))
        {
            markReady.Restart(pending.EnteredStateAt);
        }

        return markReady;
    }

    private void Apply(
        MonitoredRepository repository,
        MarkReadyPendingIssueInfo pending,
        PendingMarkReady markReady,
        StepResult result,
        DateTimeOffset now,
        List<IIntegrationEvent> events)
    {
        switch (result)
        {
            case StepResult.Marked:
                events.Add(new MarkReadyResolved(repository.Id, pending.IssueNumber, Marked: true));
                markReady.MarkResolved(now);
                logger.LogInformation(
                    "Pull request of issue #{IssueNumber} in '{Slug}' is marked ready.",
                    pending.IssueNumber,
                    repository.Slug);
                break;

            case StepResult.Closed closed:
                events.Add(closed.Event);
                markReady.MarkResolved(now);
                break;

            case StepResult.Idle:
                break;

            case StepResult.Transient transient:
                bool exhausted = markReady.RecordTransientFailure(now);
                logger.LogWarning(
                    "Marking the pull request of issue #{IssueNumber} in '{Slug}' ready hit a transient provider failure ({Attempt}/{Max}): {Error}",
                    pending.IssueNumber,
                    repository.Slug,
                    markReady.TransientFailures,
                    PendingMarkReady.MaxTransientFailures,
                    transient.Message);

                if (exhausted)
                {
                    events.Add(new MarkReadyResolved(repository.Id, pending.IssueNumber, Marked: false));
                    markReady.MarkResolved(now);
                    return;
                }

                ScheduleNudge(repository, pending.IssueNumber, markReady.NextAttemptAt);
                break;

            default:
                throw new UnreachableException($"Unknown {nameof(StepResult)} variant: {result.GetType().Name}");
        }
    }

    private static async Task<StepResult> StepSafelyAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        MarkReadyPendingIssueInfo pending,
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
        MarkReadyPendingIssueInfo pending,
        CancellationToken cancellationToken)
    {
        // Marked once already: a person who re-drafted the pull request since keeps it a draft (ADR 0120).
        if (pending.IsPullRequestMarkedReady)
        {
            return new StepResult.Marked();
        }

        Result<PullRequestWayOut> wayOutResult = await Watch.ReadAsync(
            provider,
            repository.Slug,
            pending.IssueNumber,
            pending.PullRequestUrl,
            cancellationToken);

        switch (wayOutResult)
        {
            case Result<PullRequestWayOut>.Failure failure:
                return new StepResult.Transient(failure.Error.Message);

            case Result<PullRequestWayOut>.Success { Value: PullRequestWayOut.IssueClosed closed }:
                return new StepResult.Closed(
                    new ProviderIssueClosed(repository.Id, pending.IssueNumber, closed.PullRequestMerged));

            case Result<PullRequestWayOut>.Success { Value: PullRequestWayOut.PullRequestClosed }:
                return new StepResult.Closed(new ProviderPullRequestClosed(repository.Id, pending.IssueNumber));

            // Merged: nothing to mark; the issue completes on a later pass when its provider issue closes.
            case Result<PullRequestWayOut>.Success { Value: PullRequestWayOut.Merged }:
                return new StepResult.Idle();

            case Result<PullRequestWayOut>.Success { Value: PullRequestWayOut.Open { IsDraft: false } }:
                return new StepResult.Marked();
        }

        Result marked = await provider.MarkPullRequestReadyAsync(
            repository.Slug,
            pending.PullRequestUrl,
            cancellationToken);

        return marked is Result.Failure markFailure
            ? new StepResult.Transient(markFailure.Error.Message)
            : new StepResult.Marked();
    }

    private void ScheduleNudge(MonitoredRepository repository, int issueNumber, DateTimeOffset? notBefore)
    {
        nudgeQueue.TryEnqueue(new Nudge(new NudgeKey(repository.Id, NudgePass.MarkReady, issueNumber), notBefore));
    }

    private abstract record StepResult
    {
        /// <summary>The pull request reads non-draft, or Foundry marked it ready.</summary>
        public sealed record Marked : StepResult;

        public sealed record Closed(IIntegrationEvent Event) : StepResult;

        /// <summary>Nothing to do this pass, and no failure: a later pass settles the issue.</summary>
        public sealed record Idle : StepResult;

        public sealed record Transient(string Message) : StepResult;
    }
}
