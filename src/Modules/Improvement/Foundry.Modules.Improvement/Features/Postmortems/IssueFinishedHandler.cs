using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Postmortems;

/// <summary>
/// Requests a postmortem for a finished issue when the Self-improvement switch is on and the issue's runs show friction
/// that needs judgment (<see cref="PostmortemFrictionRule"/>).
/// </summary>
[IntegrationEventHandlerIdentity("Improvement.IssueFinished")]
internal sealed partial class IssueFinishedHandler(
    IGlobalSettingsQueries settingsQueries,
    IFinishedIssueQueries finishedIssueQueries,
    IIssueRunFactQueries runFactQueries,
    IIntegrationEventDispatcher integrationEventDispatcher,
    ILogger<IssueFinishedHandler> logger) : IIntegrationEventHandler<IssueFinished>
{
    public async Task HandleAsync(IssueFinished @event, CancellationToken cancellationToken)
    {
        if (!await settingsQueries.GetSelfImprovementEnabledAsync(cancellationToken))
        {
            return;
        }

        if (await finishedIssueQueries.GetFinishedIssueAsync(IssueId.From(@event.IssueId), cancellationToken) is not { } issue)
        {
            LogSkipped(@event.IssueId);
            return;
        }

        IReadOnlyList<IssueRunFact> runs = await runFactQueries.GetIssueRunFactsAsync(@event.IssueId, cancellationToken);

        if (!PostmortemFrictionRule.NeedsJudgment(issue, runs))
        {
            return;
        }

        await integrationEventDispatcher.DispatchAsync(
            [new PostmortemRequested(@event.IssueId, @event.TransitionId)],
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "No postmortem for finished issue {IssueId}: the issue or its repository no longer exists")]
    private partial void LogSkipped(Guid issueId);
}
