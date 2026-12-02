using System.Text.Json;

using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;

namespace Foundry.Modules.Improvement.Domain.Measurements;

/// <summary>How the measured suggestions measured up, as the retrospective reads it and as a packet entry counts it.</summary>
internal static class TrackRecord
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static PacketEntryDefinition Definition { get; } = new(
        "improvement.track_record",
        "(15) Measured suggestions whose outcome is helped; denominator: measured suggestions with outcome helped or no "
        + "improvement; items: <suggestion id> <outcome> per measured suggestion.");

    /// <summary>The track record document, newest measurement first; <see langword="null"/> when no suggestion is measured.</summary>
    public static string? ToJson(IEnumerable<Suggestion> suggestions)
    {
        List<MeasuredSuggestion> measured = [.. Measured(suggestions).Select(s => new MeasuredSuggestion(
            s.Id.Value,
            s.Title.Value,
            SuggestionTypeTokens.Table.ToToken(s.Type),
            s.Benefit.Value,
            MeasurementOutcomeTokens.Table.ToToken(s.Outcome!.Value),
            s.StateChangedAt,
            [.. s.MeasuredEntries.Select(e => new MeasuredEntryDocument(
                e.EntryId,
                e.Definition,
                e.Decides,
                Figure(e.Before),
                Figure(e.After)))]))];

        return measured.Count == 0 ? null : JsonSerializer.Serialize(new TrackRecordDocument(measured), JsonOptions);
    }

    /// <summary>The packet entry: helped over helped or no improvement, naming every measured suggestion and its outcome.</summary>
    public static (int Helped, int Decided, IReadOnlyList<string> Items) Count(IEnumerable<Suggestion> suggestions)
    {
        List<Suggestion> measured = Measured(suggestions);
        int helped = measured.Count(s => s.Outcome == MeasurementOutcome.Helped);
        int decided = measured.Count(s => s.Outcome is MeasurementOutcome.Helped or MeasurementOutcome.NoImprovement);
        return (helped, decided, [.. measured.Select(s => $"{s.Id.Value} {MeasurementOutcomeTokens.Table.ToToken(s.Outcome!.Value)}")]);
    }

    private static List<Suggestion> Measured(IEnumerable<Suggestion> suggestions) =>
        [.. suggestions
            .Where(s => s.State == SuggestionState.Measured && s.Outcome is not null)
            .OrderByDescending(s => s.StateChangedAt)];

    private static FigureDocument Figure(WindowFigure figure) => new(figure.Value, figure.Denominator, figure.Rate);

    private sealed record TrackRecordDocument(IReadOnlyList<MeasuredSuggestion> Measured);

    private sealed record MeasuredSuggestion(
        Guid Id,
        string Title,
        string Type,
        int Benefit,
        string Outcome,
        DateTimeOffset MeasuredAt,
        IReadOnlyList<MeasuredEntryDocument> Entries);

    private sealed record MeasuredEntryDocument(
        string EntryId,
        string Definition,
        bool Decides,
        FigureDocument Before,
        FigureDocument After);

    private sealed record FigureDocument(decimal? Value, decimal? Denominator, decimal? Rate);
}
