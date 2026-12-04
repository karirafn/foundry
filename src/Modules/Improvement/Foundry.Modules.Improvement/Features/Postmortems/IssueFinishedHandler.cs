using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Postmortems;

/// <summary>
/// Records whether a finished issue gets a postmortem: it is requested when the Self-improvement switch is on and the
/// issue's runs show friction that needs judgment (<see cref="PostmortemFrictionRule"/>), and skipped with the reason
/// otherwise. A terminal entry already recorded is a no-op.
/// </summary>
[IntegrationEventHandlerIdentity("Improvement.IssueFinished")]
internal sealed partial class IssueFinishedHandler(
    IGlobalSettingsQueries settingsQueries,
    IFinishedIssueQueries finishedIssueQueries,
    IIssueRunFactQueries runFactQueries,
    PostmortemRecords records,
    IIntegrationEventDispatcher integrationEventDispatcher,
    TimeProvider timeProvider,
    ILogger<IssueFinishedHandler> logger) : IIntegrationEventHandler<IssueFinished>
{
    public async Task HandleAsync(IssueFinished @event, CancellationToken cancellationToken)
    {
        if (await records.ExistsForTransitionAsync(@event.TransitionId, cancellationToken))
        {
            return;
        }

        // An event written before FinishedAt existed falls back to now, which is never earlier than the terminal entry.
        DateTimeOffset finishedAt = @event.FinishedAt ?? timeProvider.GetUtcNow();
        PostmortemId id = PostmortemId.New();
        Postmortem postmortem = await DecideAsync(@event, cancellationToken) is { } reason
            ? Postmortem.Skip(id, @event.IssueId, @event.TransitionId, finishedAt, reason)
            : Postmortem.Request(id, @event.IssueId, @event.TransitionId, finishedAt);

        records.Add(postmortem);

        if (postmortem.Status == PostmortemStatus.Requested)
        {
            await integrationEventDispatcher.DispatchAsync(
                [new PostmortemRequested(@event.IssueId, @event.TransitionId)],
                cancellationToken);
        }

        await records.SaveAsync(postmortem, cancellationToken);
    }

    // The reason the issue gets no postmortem, or null when it gets one.
    private async Task<PostmortemSkippedReason?> DecideAsync(IssueFinished @event, CancellationToken cancellationToken)
    {
        if (!await settingsQueries.GetSelfImprovementEnabledAsync(cancellationToken))
        {
            return PostmortemSkippedReason.SwitchedOff;
        }

        if (await finishedIssueQueries.GetFinishedIssueAsync(IssueId.From(@event.IssueId), cancellationToken) is not { } issue)
        {
            LogSkipped(@event.IssueId);
            return PostmortemSkippedReason.IssueRemoved;
        }

        IReadOnlyList<IssueRunFact> runs = await runFactQueries.GetIssueRunFactsAsync(@event.IssueId, cancellationToken);

        return PostmortemFrictionRule.NeedsJudgment(issue, runs) ? null : PostmortemSkippedReason.NoFriction;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "No postmortem for finished issue {IssueId}: the issue or its repository no longer exists")]
    private partial void LogSkipped(Guid issueId);
}
