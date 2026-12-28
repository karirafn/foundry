using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Workers.Domain.Entities;

/// <summary>
/// A requested vetting of one suggestion version, keyed by the suggestion and the round it vets, so a redelivered request
/// adds nothing. It waits for a free Worker Slot while <see cref="WorkerRunId"/> is <see langword="null"/>, and stays,
/// holding its run, until that run's verdict or failure is published.
/// </summary>
public sealed class PendingVetting
{
    // Private parameterless constructor for EF Core materialization.
    private PendingVetting()
    {
    }

    public Guid SuggestionId { get; private set; }

    public int Round { get; private set; }

    /// <summary>The request the run's verdict or failure carries back to the suggestion.</summary>
    public Guid VettingId { get; private set; }

    public DateTimeOffset RequestedAt { get; private set; }

    /// <summary>The run serving the request; <see langword="null"/> while it waits for a slot.</summary>
    public WorkerRunId? WorkerRunId { get; private set; }

    public static PendingVetting Request(Guid suggestionId, int round, Guid vettingId, DateTimeOffset requestedAt) =>
        new() { SuggestionId = suggestionId, Round = round, VettingId = vettingId, RequestedAt = requestedAt };

    public void Start(WorkerRunId workerRunId)
    {
        if (WorkerRunId is not null)
        {
            throw new InvalidOperationException(
                $"The vetting of suggestion {SuggestionId} round {Round} is already served by run {WorkerRunId}.");
        }

        WorkerRunId = workerRunId;
    }
}
