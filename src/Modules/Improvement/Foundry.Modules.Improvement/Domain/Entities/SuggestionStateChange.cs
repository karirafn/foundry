using Foundry.Modules.Improvement.Domain.ValueObjects;

namespace Foundry.Modules.Improvement.Domain.Entities;

/// <summary>One row of a suggestion's state history. <see cref="From"/> is <see langword="null"/> on the row that raised it.</summary>
internal sealed class SuggestionStateChange
{
    // Private parameterless constructor for EF Core materialization.
    private SuggestionStateChange()
    {
    }

    public Guid Id { get; private set; }

    public SuggestionState? From { get; private set; }

    public SuggestionState To { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    /// <summary>
    /// The role run whose verdict caused the change; <see langword="null"/> for an operator or filing change and for
    /// changes stored before it was kept.
    /// </summary>
    public Guid? WorkerRunId { get; private set; }

    internal static SuggestionStateChange Record(
        SuggestionState? from,
        SuggestionState to,
        DateTimeOffset changedAt,
        string reason,
        Guid? workerRunId) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            From = from,
            To = to,
            ChangedAt = changedAt,
            Reason = reason,
            WorkerRunId = workerRunId,
        };
}
