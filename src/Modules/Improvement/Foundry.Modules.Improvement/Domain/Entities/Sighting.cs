using Foundry.Modules.Improvement.Domain.ValueObjects;

namespace Foundry.Modules.Improvement.Domain.Entities;

/// <summary>
/// One role run raising or re-raising a suggestion, with a snapshot of the entries it cited. It counts towards the
/// suggestion's sightings only when it brings a run id no earlier sighting cited.
/// </summary>
internal sealed class Sighting
{
    // Private parameterless constructor for EF Core materialization.
    private Sighting()
    {
    }

    public Guid Id { get; private set; }

    public ImprovementRole Role { get; private set; }

    /// <summary>The role run whose verdict recorded this sighting; <see langword="null"/> on sightings stored before it was kept.</summary>
    public Guid? WorkerRunId { get; private set; }

    public DateTimeOffset RecordedAt { get; private set; }

    public bool Counted { get; private set; }

    public IReadOnlyList<EvidenceSnapshot> Evidence { get; private set; } = [];

    /// <summary>Why a closed suggestion's dismissal or withdrawal no longer holds; set only on the sighting that reopened it.</summary>
    public string? ReRaiseReason { get; private set; }

    public IEnumerable<Guid> RunIds => Evidence.SelectMany(e => e.RunIds);

    internal static Sighting Record(
        ImprovementRole role,
        Guid workerRunId,
        IReadOnlyList<EvidenceSnapshot> evidence,
        bool counted,
        string? reRaiseReason,
        DateTimeOffset recordedAt) =>
        new()
        {
            Id = Guid.CreateVersion7(),
            Role = role,
            WorkerRunId = workerRunId,
            RecordedAt = recordedAt,
            Counted = counted,
            Evidence = evidence,
            ReRaiseReason = reRaiseReason,
        };
}
