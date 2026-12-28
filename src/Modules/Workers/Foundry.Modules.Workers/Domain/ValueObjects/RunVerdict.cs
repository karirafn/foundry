using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// How a worker run's schema-validated verdict (ADR 0094) was read from the newest result event that carries one.
/// Recorded only for a run that exited 0 and whose role has a verdict.
/// </summary>
public enum RunVerdictStatus
{
    /// <summary>The role reported its work done.</summary>
    Done,

    /// <summary>The role needs answers from a person before the work can continue.</summary>
    NeedsInput,

    /// <summary>No result event carried a <c>structured_output</c> object.</summary>
    Missing,

    /// <summary>The <c>structured_output</c> failed the role's typed verdict parse.</summary>
    Invalid,
}

/// <summary>The verdict a worker run returned, as Foundry recorded it.</summary>
public sealed record RunVerdict
{
    private RunVerdict(RunVerdictStatus status, IReadOnlyList<InputQuestion> questions, IReadOnlyList<FrictionItem>? friction)
    {
        Status = status;
        Questions = questions;
        Friction = friction;
    }

    public RunVerdictStatus Status { get; }

    /// <summary>The run's questions; non-empty only for <see cref="RunVerdictStatus.NeedsInput"/>.</summary>
    public IReadOnlyList<InputQuestion> Questions { get; }

    /// <summary>
    /// The friction the verdict reported, empty when it reported none; <see langword="null"/> (unknown) for a
    /// <see cref="RunVerdictStatus.Missing"/> or <see cref="RunVerdictStatus.Invalid"/> verdict.
    /// </summary>
    public IReadOnlyList<FrictionItem>? Friction { get; }

    public static RunVerdict Done(IReadOnlyList<FrictionItem> friction)
    {
        ArgumentNullException.ThrowIfNull(friction);

        return new RunVerdict(RunVerdictStatus.Done, [], [.. friction]);
    }

    public static RunVerdict Missing() => new(RunVerdictStatus.Missing, [], null);

    public static RunVerdict Invalid() => new(RunVerdictStatus.Invalid, [], null);

    /// <summary>
    /// A verdict the role's parser accepted but code rejected against the run's facts: recorded as
    /// <see cref="RunVerdictStatus.Invalid"/>, keeping the friction it reported.
    /// </summary>
    public static RunVerdict Rejected(IReadOnlyList<FrictionItem> friction)
    {
        ArgumentNullException.ThrowIfNull(friction);

        return new RunVerdict(RunVerdictStatus.Invalid, [], [.. friction]);
    }

    public static RunVerdict NeedsInput(IReadOnlyList<InputQuestion> questions, IReadOnlyList<FrictionItem> friction)
    {
        ArgumentNullException.ThrowIfNull(questions);
        ArgumentNullException.ThrowIfNull(friction);

        if (questions.Count == 0)
        {
            throw new ArgumentException("A needs-input verdict must carry at least one question.", nameof(questions));
        }

        return new RunVerdict(RunVerdictStatus.NeedsInput, [.. questions], [.. friction]);
    }

    /// <summary>Rehydrates a verdict recorded on a worker run.</summary>
    internal static RunVerdict FromStored(
        RunVerdictStatus status,
        IReadOnlyList<InputQuestion>? questions,
        IReadOnlyList<FrictionItem>? friction) =>
        new(status, questions is null ? [] : [.. questions], friction is null ? null : [.. friction]);

    public bool Equals(RunVerdict? other) =>
        other is not null
        && Status == other.Status
        && Questions.SequenceEqual(other.Questions)
        && (Friction is null ? other.Friction is null : other.Friction is not null && Friction.SequenceEqual(other.Friction));

    public override int GetHashCode() => HashCode.Combine(Status, Questions.Count, Friction?.Count);
}
