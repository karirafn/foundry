using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Suggestions;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Intake;

/// <summary>
/// Takes an improvement role's verdict in: loads the suggestions it may touch, asks Workers when the cited runs ended,
/// applies <see cref="SuggestionIntake"/>, stores the outcome with the vetting requests it raised and logs every drop with
/// its reason.
/// </summary>
internal sealed partial class VerdictIntake(
    DbContext dbContext,
    IWorkerRunQueries workerRunQueries,
    SuggestionUpdates updates,
    IIntegrationEventDispatcher integrationEventDispatcher,
    TimeProvider timeProvider,
    ILogger<VerdictIntake> logger)
{
    public async Task<IntakeResult> TakeInAsync(
        ImprovementRole role,
        Guid workerRunId,
        ImprovementVerdict verdict,
        IReadOnlyList<MetricEntry> suppliedEntries,
        IReadOnlySet<SuggestionId> givenSuggestionIds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(verdict);
        ArgumentNullException.ThrowIfNull(suppliedEntries);
        ArgumentNullException.ThrowIfNull(givenSuggestionIds);

        List<SuggestionId> given = [.. givenSuggestionIds];
        List<Suggestion> stored = await dbContext.Set<Suggestion>()
            .Where(s => s.State == SuggestionState.Open || given.Contains(s.Id))
            .ToListAsync(cancellationToken);

        IReadOnlyDictionary<Guid, DateTimeOffset> runEndTimes = await GetCitedRunEndTimesAsync(
            verdict,
            suppliedEntries,
            cancellationToken);

        IntakeResult result = SuggestionIntake.TakeIn(
            verdict,
            new IntakeContext(role, workerRunId, suppliedEntries, givenSuggestionIds, stored, runEndTimes, timeProvider.GetUtcNow()));

        dbContext.Set<Suggestion>().AddRange(result.Raised);

        // Raised and re-raised suggestions request vetting; the requests are saved with them through the outbox.
        foreach (Suggestion suggestion in result.Raised.Concat(stored))
        {
            await integrationEventDispatcher.DispatchAsync(suggestion.IntegrationEvents, cancellationToken);
            suggestion.ClearIntegrationEvents();
        }

        await updates.SaveAsync(cancellationToken);

        string roleToken = ImprovementRoleTokens.Table.ToToken(role);
        foreach (IntakeDrop drop in result.Drops)
        {
            LogDropped(roleToken, drop.Subject, drop.ReasonToken, drop.Detail);
        }

        return result;
    }

    // Only a citation of a closed suggestion needs end times, so only the runs behind cited entries are asked about.
    private async Task<IReadOnlyDictionary<Guid, DateTimeOffset>> GetCitedRunEndTimesAsync(
        ImprovementVerdict verdict,
        IReadOnlyList<MetricEntry> suppliedEntries,
        CancellationToken cancellationToken)
    {
        HashSet<string> citedEntryIds = [.. verdict.Citations.SelectMany(c => c.EntryIds).Select(id => id.Trim())];
        List<Guid> runIds = [.. suppliedEntries
            .Where(e => citedEntryIds.Contains(e.Id.Value))
            .SelectMany(e => e.RunIds)
            .Distinct()];

        return runIds.Count == 0
            ? new Dictionary<Guid, DateTimeOffset>()
            : await workerRunQueries.GetRunEndTimesAsync(runIds, cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Dropped {Subject} of a {Role} verdict: {Reason} ({Detail})")]
    private partial void LogDropped(string role, string subject, string reason, string detail);
}
