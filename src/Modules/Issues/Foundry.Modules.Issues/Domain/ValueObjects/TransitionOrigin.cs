using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Issues.Domain.ValueObjects;

/// <summary>
/// What caused an issue to enter its state: who acted, and the worker run whose event drove the transition, or
/// <see langword="null"/> when no run did. Recorded on the issue's step transition log (ADR 0122).
/// </summary>
public sealed record TransitionOrigin(TransitionActor Actor, WorkerRunId? WorkerRunId)
{
    public static TransitionOrigin System { get; } = new(TransitionActor.System, null);

    public static TransitionOrigin Operator { get; } = new(TransitionActor.Operator, null);

    public static TransitionOrigin Person { get; } = new(TransitionActor.Person, null);

    public static TransitionOrigin Run(WorkerRunId workerRunId) => new(TransitionActor.System, workerRunId);
}
