using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Workers.Domain.Events;
using Foundry.Modules.Workers.Features.Vetting;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

using FailureCategory = Foundry.Modules.Workers.Contracts.FailureCategory;
using PostmortemRunFailed = Foundry.Modules.Workers.Contracts.PostmortemRunFailed;
using RetrospectiveRunFailed = Foundry.Modules.Workers.Contracts.RetrospectiveRunFailed;
using WorkerRunFailedIntegration = Foundry.Modules.Workers.Contracts.WorkerRunFailed;

namespace Foundry.Modules.Workers.Features.Outcome;

/// <summary>
/// Reports a failed run to its issue. A run of a role that does not claim its issue (the postmortem) never moves it: it
/// ends its postmortem record instead, and its failure is counted in the metrics. A run with no issue ends what it ran
/// for instead: a vetting run its vetting request, a retrospective its audit.
/// </summary>
internal sealed class WorkerRunFailedBridgeHandler(
    DbContext dbContext,
    IIntegrationEventDispatcher integrationEventDispatcher,
    TimeProvider timeProvider)
    : IDomainEventHandler<WorkerRunFailed>
{
    // A pause, a usage limit, or a host or Docker interruption: the run never had a fair try, so it spends no attempt.
    private static readonly HashSet<string> HoldCategories = new(StringComparer.Ordinal)
    {
        FailureCategory.UsageLimitedToken,
        FailureCategory.ProviderUnreachableToken,
        FailureCategory.StartInterruptedToken,
        FailureCategory.HostInterruptedToken,
    };

    public async Task HandleAsync(WorkerRunFailed @event, CancellationToken cancellationToken)
    {
        if (@event is { SuggestionId: { } suggestionId, VettingId: { } vettingId })
        {
            // Removed in the transition's trailing save, the one that harvests the failure event.
            await VettingRequests.RemoveForRunAsync(dbContext, @event.WorkerRunId, cancellationToken);
            await integrationEventDispatcher.DispatchAsync(
                [new SuggestionVettingFailed(
                    suggestionId,
                    vettingId,
                    @event.WorkerRunId.Value,
                    @event.Category,
                    @event.ReasonDescription,
                    HoldCategories.Contains(@event.Category),
                    timeProvider.GetUtcNow())],
                cancellationToken);
            return;
        }

        await DispatchAsync(@event, cancellationToken);
    }

    private Task DispatchAsync(WorkerRunFailed @event, CancellationToken cancellationToken)
    {
        if (@event.AuditId is { } auditId)
        {
            return integrationEventDispatcher.DispatchAsync(
                [new RetrospectiveRunFailed(auditId, @event.WorkerRunId, @event.Category, @event.ReasonDescription, timeProvider.GetUtcNow())],
                cancellationToken);
        }

        if (@event.IssueId is not { } issueId)
        {
            return Task.CompletedTask;
        }

        // A run that holds an issue without claiming it reads a finished issue, which only the postmortem role does.
        if (!@event.ClaimsIssue)
        {
            return integrationEventDispatcher.DispatchAsync(
                [new PostmortemRunFailed(issueId.Value, @event.WorkerRunId, @event.Category, @event.ReasonDescription, timeProvider.GetUtcNow())],
                cancellationToken);
        }

        WorkerRunFailedIntegration integrationEvent = new(
            @event.WorkerRunId,
            issueId.Value,
            @event.ReasonDescription,
            @event.Category,
            @event.BranchName);

        return integrationEventDispatcher.DispatchAsync([integrationEvent], cancellationToken);
    }
}
