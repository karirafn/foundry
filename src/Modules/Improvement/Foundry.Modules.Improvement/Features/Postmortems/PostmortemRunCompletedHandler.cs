using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Domain.Postmortems;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Intake;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Foundry.Modules.Improvement.Features.Postmortems;

/// <summary>
/// Takes a postmortem's verdict in: stores its diagnosis with snapshots of the cited facts, and sends its suggestion or
/// its sighting of a supplied suggestion through the intake rules. The run's supplied facts become the metric entries it
/// may cite, and its supplied suggestions the ones a sighting may name. Its
/// postmortem record ends completed in the same save, or failed with <c>verdict_invalid</c> when the verdict is rejected.
/// </summary>
[IntegrationEventHandlerIdentity("Improvement.PostmortemRunCompleted")]
internal sealed partial class PostmortemRunCompletedHandler(
    DbContext dbContext,
    VerdictIntake intake,
    PostmortemRecords records,
    ILogger<PostmortemRunCompletedHandler> logger) : IIntegrationEventHandler<PostmortemRunCompleted>
{
    public async Task HandleAsync(PostmortemRunCompleted @event, CancellationToken cancellationToken)
    {
        Guid runId = @event.WorkerRunId.Value;

        if (await dbContext.Set<Diagnosis>().AnyAsync(d => d.WorkerRunId == runId, cancellationToken))
        {
            return;
        }

        Postmortem? postmortem = await records.FindForRunAsync(@event.IssueId, runId, cancellationToken);

        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.From(@event.RepositoryId);
        List<MetricEntry> entries = [.. @event.Facts.Select(fact => ToEntry(fact, repositoryId)).OfType<MetricEntry>()];

        Result<Diagnosis> recorded = Diagnosis.Record(
            @event.IssueId,
            runId,
            @event.Diagnosis.Category,
            @event.Diagnosis.Summary,
            @event.Diagnosis.Evidence,
            entries,
            [.. @event.Diagnosis.Friction.Select(item => $"{item.Category}: {item.Note}")],
            @event.CompletedAt);

        if (recorded is not Result<Diagnosis>.Success { Value: { } diagnosis })
        {
            LogVerdictRejected(runId, ((Result<Diagnosis>.Failure)recorded).Error.Message);

            if (postmortem?.Fail(runId, FailureCategory.VerdictInvalidToken) == true)
            {
                await records.SaveAsync(postmortem, cancellationToken);
            }

            return;
        }

        dbContext.Set<Diagnosis>().Add(diagnosis);

        if (postmortem?.Complete(runId) == true)
        {
            await records.EnqueueChangesAsync(postmortem, cancellationToken);
        }

        // An event enqueued before postmortems were given suggestions deserializes without them.
        IReadOnlyList<PostmortemSuggestionRef> supplied = @event.Suggestions ?? [];
        ImprovementVerdict verdict = new(
            @event.Suggestion is { } suggestion ? [ToProposal(suggestion, repositoryId)] : [],
            @event.Sighting is { } sighting ? [ToCitation(sighting, supplied)] : [],
            []);
        HashSet<SuggestionId> given = [.. supplied.Select(reference => SuggestionId.From(reference.SuggestionId))];

        // The intake saves the diagnosis and the record with its own outcome, in one save.
        await intake.TakeInAsync(ImprovementRole.Postmortem, runId, verdict, entries, given, cancellationToken);
    }

    private MetricEntry? ToEntry(PostmortemFact fact, MonitoredRepositoryId repositoryId)
    {
        if (MetricEntryId.Create(fact.Id) is not Result<MetricEntryId>.Success id
            || MetricEntry.Create(id.Value, fact.Definition, fact.Value, null, fact.RunIds, repositoryId)
                is not Result<MetricEntry>.Success entry)
        {
            LogFactSkipped(fact.Id);
            return null;
        }

        return entry.Value;
    }

    // A short id the run was not supplied maps to no suggestion, so intake drops the sighting as an unknown suggestion id.
    private static SuggestionCitation ToCitation(PostmortemSighting sighting, IReadOnlyList<PostmortemSuggestionRef> supplied) =>
        new(
            supplied.FirstOrDefault(s => s.Id == sighting.SuggestionId)?.SuggestionId ?? Guid.Empty,
            sighting.Evidence,
            sighting.ReRaiseReason);

    private static SuggestionProposal ToProposal(PostmortemSuggestion suggestion, MonitoredRepositoryId repositoryId) =>
        new(
            suggestion.TargetsRepository ? repositoryId : null,
            suggestion.Title,
            suggestion.Summary,
            suggestion.Change,
            suggestion.AcceptanceCriteria,
            suggestion.Type,
            suggestion.Benefit,
            suggestion.Effort,
            suggestion.Confidence,
            suggestion.Evidence);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Postmortem run {WorkerRunId} stored no diagnosis: {Reason}")]
    private partial void LogVerdictRejected(Guid workerRunId, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Postmortem fact {FactId} is not a valid metric entry; it cannot be cited")]
    private partial void LogFactSkipped(string factId);
}
