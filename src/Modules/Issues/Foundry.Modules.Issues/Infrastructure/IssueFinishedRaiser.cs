using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared.Infrastructure.Outbox;

using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Foundry.Modules.Issues.Infrastructure;

/// <summary>
/// Decides whether an issue a save adds is a terminal entry and, when it is, writes its <see cref="IssueFinished"/> to
/// the outbox in that same save. Blocked and diverged states are not terminal: they wait for something that moves them.
/// </summary>
internal static class IssueFinishedRaiser
{
    /// <summary>
    /// The outcome of entering <paramref name="issue"/>, or <see langword="null"/> when it is not terminal.
    /// <paramref name="isRetryExhausted"/> answers for a failure whose category retries automatically.
    /// </summary>
    public static async Task<string?> OutcomeOfAsync(
        Issue issue,
        Func<Issue, AutomaticRetrySchedule, Task<bool>> isRetryExhausted)
    {
        switch (issue)
        {
            case CompletedIssue:
                return IssueFinished.CompletedOutcome;
            case PublishFailedIssue:
                return IssueFinished.FailedOutcome;
            case IAutoRetryableFailedState failed:
                if (failed.FailureCategory.AutomaticRetry is not { } schedule)
                {
                    return IssueFinished.FailedOutcome;
                }

                return await isRetryExhausted(issue, schedule) ? IssueFinished.FailedOutcome : null;
            default:
                return null;
        }
    }

    /// <summary>Stages an <see cref="IssueFinished"/> outbox row for each terminal issue in <paramref name="added"/>.</summary>
    public static async Task StageAsync(DbContext context, IReadOnlyList<Issue> added, CancellationToken cancellationToken)
    {
        // A context without the outbox (a module-only test context) has nowhere to write the event.
        if (added.Count == 0 || context.Model.FindEntityType(typeof(OutboxMessage)) is null)
        {
            return;
        }

        IWorkerRunQueries? runQueries = ApplicationServices(context)?.GetService<IWorkerRunQueries>();

        foreach (Issue issue in added)
        {
            string? outcome = await OutcomeOfAsync(
                issue,
                async (failed, schedule) => runQueries is not null
                    && schedule.IsExhausted(await runQueries.CountConsecutiveTransientRunsAsync(
                        failed.Id.Value,
                        schedule.MaxRetries,
                        cancellationToken)));

            if (outcome is not null)
            {
                IssueFinished finished = new(
                    issue.Id.Value,
                    outcome,
                    Guid.CreateVersion7(),
                    PullRequestMerged: issue is CompletedIssue { PullRequestMerged: true },
                    FinishedAt: issue.EnteredStateAt);
                context.Set<OutboxMessage>().Add(OutboxMessage.Create(finished, DateTimeOffset.UtcNow));
            }
        }
    }

    // The interceptor is shared by every context, so it reaches the scope's services through the context's options.
    private static IServiceProvider? ApplicationServices(DbContext context) =>
        context.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider;
}
