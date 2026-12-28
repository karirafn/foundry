using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Monitoring.Features.TriageFailed;

/// <summary>
/// The failed-triage step (issue #773, ADR 0097): an edit to a <c>triage_failed</c> issue's description sends it back
/// to triage. On every scheduled poll, and on a <see cref="NudgePass.TriageFailedEdit"/> nudge for one issue, it reads
/// each such issue's body and keeps the issue's <see cref="IssueWatch"/>: the first successful read is the baseline, a
/// different body becomes a pending change, and once that change has outlasted the quiet period it raises
/// <see cref="TriageFailedIssueEdited"/> and removes the watch in the same save. A change still inside the quiet period
/// nudges the issue again when it settles. A scheduled run also removes the watches of issues no longer
/// <c>triage_failed</c>.
/// </summary>
internal sealed class TriageFailedEditStep(
    ITriageFailedIssueQueries triageFailedQueries,
    DbContext dbContext,
    IIntegrationEventDispatcher integrationEventDispatcher,
    WebhookNudgeQueue nudgeQueue,
    ILogger<TriageFailedEditStep> logger)
{
    /// <summary>
    /// Runs the step for every <c>triage_failed</c> issue of <paramref name="repository"/>, or only
    /// <paramref name="issueNumber"/> when supplied (nudged).
    /// </summary>
    public async Task RunAsync(
        MonitoredRepository repository,
        IIssueProvider provider,
        int? issueNumber,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        IReadOnlySet<int> failed = await triageFailedQueries.GetTriageFailedIssueNumbersAsync(repository.Id, cancellationToken);

        Dictionary<int, IssueWatch> watches = await dbContext.Set<IssueWatch>()
            .Where(watch => watch.MonitoredRepositoryId == repository.Id)
            .ToDictionaryAsync(watch => watch.IssueNumber, cancellationToken);

        if (issueNumber is null)
        {
            ForgetWatchesOfIssuesNoLongerFailed(watches, failed);
        }

        List<IIntegrationEvent> events = [];

        // HTTP calls are sequential: failed triages per repository are few and operator-visible (issue #773).
        foreach (int failedIssue in failed.Where(number => issueNumber is null || number == issueNumber).Order())
        {
            // A failed read changes nothing; the next poll reads again. A closed issue is left to the listing's close path.
            if (await provider.GetIssueStatusAsync(repository.Slug, failedIssue, cancellationToken)
                is not Result<IssueStatus>.Success { Value: { IsClosed: false } status })
            {
                continue;
            }

            IssueBodyHash body = IssueBodyHash.Of(status.Body);

            if (!watches.TryGetValue(failedIssue, out IssueWatch? watch) || watch.Wait is not WatchedWait.TriageFailed)
            {
                ReplaceWatch(watches, IssueWatch.StartForFailedTriage(repository.Id, failedIssue, body));
                continue;
            }

            // An edit by someone without write access is not read until someone with write access makes or accepts it.
            if (watch.DiffersFromBaseline(body)
                && await provider.IsIssueTextAcceptedAsync(repository.Slug, failedIssue, cancellationToken)
                    is not Result<bool>.Success { Value: true })
            {
                continue;
            }

            watch.ObserveBody(body, now);

            switch (watch.SettleBodyChange(now))
            {
                case InputSettlement.Settled settled:
                    events.Add(new TriageFailedIssueEdited(repository.Id, failedIssue, settled.ArrivedAt));
                    dbContext.Set<IssueWatch>().Remove(watch);
                    watches.Remove(failedIssue);
                    logger.LogInformation(
                        "The description of triage-failed issue #{IssueNumber} in '{Slug}' changed; sending it back to triage.",
                        failedIssue,
                        repository.Slug);
                    break;

                case InputSettlement.Waiting waiting:
                    nudgeQueue.TryEnqueue(new Nudge(
                        new NudgeKey(repository.Id, NudgePass.TriageFailedEdit, failedIssue),
                        waiting.Until));
                    break;
            }
        }

        await integrationEventDispatcher.DispatchAsync(events, cancellationToken);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Removes the failed-triage watches of issues that left <c>triage_failed</c> by any other exit (Retry triage, Skip
    /// triage, an automatic retry, closing). An awaiting-input watch belongs to the awaiting-input step.
    /// </summary>
    private void ForgetWatchesOfIssuesNoLongerFailed(Dictionary<int, IssueWatch> watches, IReadOnlySet<int> failed)
    {
        foreach (IssueWatch stale in watches.Values
            .Where(watch => watch.Wait is WatchedWait.TriageFailed && !failed.Contains(watch.IssueNumber))
            .ToList())
        {
            dbContext.Set<IssueWatch>().Remove(stale);
            watches.Remove(stale.IssueNumber);
        }
    }

    /// <summary>
    /// Starts the issue's watch, replacing one left from an awaiting-input wait the awaiting-input step has not removed
    /// yet: its baseline predates the failure.
    /// </summary>
    private void ReplaceWatch(Dictionary<int, IssueWatch> watches, IssueWatch watch)
    {
        if (watches.Remove(watch.IssueNumber, out IssueWatch? previous))
        {
            dbContext.Set<IssueWatch>().Remove(previous);
        }

        dbContext.Set<IssueWatch>().Add(watch);
        watches[watch.IssueNumber] = watch;
    }
}
