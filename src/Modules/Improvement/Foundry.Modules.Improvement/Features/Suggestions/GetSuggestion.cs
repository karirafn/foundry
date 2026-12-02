using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Filing;
using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Suggestions;

/// <summary>
/// One suggestion with its reasons and evidence. Summary, change and criteria are the role's text; every figure comes
/// from the metric snapshots its sightings stored (<see cref="Suggestion.CitedEntries"/>) or from its measurement.
/// </summary>
internal static class GetSuggestion
{
    internal sealed record CitedMetric(string Label, string Definition, decimal? Value, decimal? Denominator);

    internal sealed record SightingRecord(DateTimeOffset RecordedAt, string Role, Guid? WorkerRunId, bool Counted);

    internal sealed record MeasuredMetric(
        string Label,
        string Definition,
        bool Decides,
        decimal? BeforeValue,
        decimal? BeforeDenominator,
        decimal? AfterValue,
        decimal? AfterDenominator);

    internal sealed record MeasurementRecord(
        string Outcome,
        DateTimeOffset? AfterWindowStart,
        DateTimeOffset? AfterWindowEnd,
        IReadOnlyList<MeasuredMetric> Entries);

    internal sealed record Response(
        Guid Id,
        string Title,
        string State,
        string StateReason,
        DateTimeOffset StateChangedAt,
        Guid? TargetRepositoryId,
        string TargetName,
        string Type,
        int Benefit,
        string Effort,
        string Confidence,
        int Sightings,
        bool ReRaised,
        DateTimeOffset CreatedAt,
        string Summary,
        string Change,
        IReadOnlyList<string> AcceptanceCriteria,
        IReadOnlyList<string> Files,
        Guid? RevertOf,
        IReadOnlyList<CitedMetric> CitedMetrics,
        IReadOnlyList<SightingRecord> SightingHistory,
        MeasurementRecord? Measurement,
        string? FiledIssueUrl);

    public static Response Describe(Suggestion suggestion, SuggestionSummary summary) =>
        new(
            summary.Id,
            summary.Title,
            summary.State,
            summary.StateReason,
            summary.StateChangedAt,
            summary.TargetRepositoryId,
            summary.TargetName,
            summary.Type,
            summary.Benefit,
            summary.Effort,
            summary.Confidence,
            summary.Sightings,
            summary.ReRaised,
            summary.CreatedAt,
            suggestion.Summary.Value,
            suggestion.Change.Value,
            [.. suggestion.AcceptanceCriteria.Select(c => c.Value)],
            suggestion.Files,
            suggestion.RevertOf?.Value,
            [.. suggestion.CitedEntries.Select(e => new CitedMetric(e.EntryId, e.Definition, e.Value, e.Denominator))],
            [.. suggestion.Sightings
                .OrderBy(s => s.RecordedAt)
                .Select(s => new SightingRecord(s.RecordedAt, ImprovementRoleTokens.Table.ToToken(s.Role), s.WorkerRunId, s.Counted))],
            MeasurementOf(suggestion),
            suggestion.FiledIssueUrl);

    private static MeasurementRecord? MeasurementOf(Suggestion suggestion) =>
        suggestion.Outcome is not { } outcome
            ? null
            : new MeasurementRecord(
                MeasurementOutcomeTokens.Table.ToToken(outcome),
                suggestion.AfterWindowStart,
                suggestion.AfterWindowEnd,
                [.. suggestion.MeasuredEntries
                    .OrderBy(e => e.EntryId, StringComparer.Ordinal)
                    .Select(e => new MeasuredMetric(
                        e.EntryId,
                        e.Definition,
                        e.Decides,
                        e.BeforeValue,
                        e.BeforeDenominator,
                        e.AfterValue,
                        e.AfterDenominator))]);

    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/suggestions/{id:guid}", static async Task<Results<Ok<Response>, ProblemHttpResult>> (
                Guid id,
                DbContext dbContext,
                SuggestionSummaries summaries,
                CancellationToken cancellationToken) =>
            {
                SuggestionId suggestionId = SuggestionId.From(id);
                Suggestion? suggestion = await dbContext.Set<Suggestion>()
                    .AsNoTracking()
                    .SingleOrDefaultAsync(s => s.Id == suggestionId, cancellationToken);

                if (suggestion is null)
                {
                    return SuggestionFilingErrors.NotFound.ToProblem(StatusCodes.Status404NotFound);
                }

                SuggestionSummary summary = await summaries.DescribeAsync(suggestion, cancellationToken);
                return TypedResults.Ok(Describe(suggestion, summary));
            })
            .WithTags("Suggestions")
            .WithName("GetSuggestion")
            .WithSummary("Returns a suggestion's reasons, cited metric snapshots, sightings and measurement")
            .Produces<Response>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}
