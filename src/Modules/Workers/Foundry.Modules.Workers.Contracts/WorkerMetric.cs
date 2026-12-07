using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>
/// One code-computed run figure. A figure is identified by its <see cref="Id"/> together with its
/// <see cref="IssueId"/>: a per-issue figure is returned once per issue with runs in the window.
/// </summary>
public sealed record WorkerMetric
{
    /// <summary>The most run ids a figure carries, so a long list never crowds out the figure itself.</summary>
    public const int MaxRunIds = 20;

    /// <param name="value">The figure, or <see langword="null"/> when it is unknown; an unknown figure is never 0.</param>
    /// <param name="denominator">What <paramref name="value"/> is a share of, or <see langword="null"/> when it has none.</param>
    /// <param name="runIds">The runs behind the figure, newest first; only the first <see cref="MaxRunIds"/> are kept.</param>
    /// <param name="issueId">The issue a per-issue figure is about; <see langword="null"/> for any other figure.</param>
    /// <param name="unknownCount">The runs left out of the figure because a field it needs was not recorded.</param>
    public WorkerMetric(
        WorkerMetricDefinition definition,
        decimal? value,
        int? denominator,
        IReadOnlyList<WorkerRunId> runIds,
        Guid? issueId = null,
        int unknownCount = 0)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(runIds);
        ArgumentOutOfRangeException.ThrowIfNegative(unknownCount);

        if (denominator is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(denominator), denominator, "A denominator is never negative.");
        }

        Id = definition.Id;
        Definition = definition.Definition;
        Family = definition.Family;
        Key = definition.Key;
        Template = definition.Template;
        Direction = definition.Direction;
        Value = value;
        Denominator = denominator;
        RunIds = [.. runIds.Take(MaxRunIds)];
        IssueId = issueId;
        UnknownCount = unknownCount;
    }

    public string Id { get; }

    public string Definition { get; }

    /// <summary>The family the figure belongs to; see <see cref="MetricTemplate"/>.</summary>
    public string Family { get; }

    public string Key { get; }

    /// <summary>The family's definition, which renders to <see cref="Definition"/> with <see cref="Key"/>.</summary>
    public string Template { get; }

    /// <summary>Which way the figure improves, as its definition declares.</summary>
    public MetricDirection Direction { get; }

    public decimal? Value { get; }

    public int? Denominator { get; }

    public IReadOnlyList<WorkerRunId> RunIds { get; }

    public Guid? IssueId { get; }

    public int UnknownCount { get; }

    public bool Equals(WorkerMetric? other) =>
        other is not null
        && Id == other.Id
        && Definition == other.Definition
        && Family == other.Family
        && Key == other.Key
        && Template == other.Template
        && Direction == other.Direction
        && Value == other.Value
        && Denominator == other.Denominator
        && RunIds.SequenceEqual(other.RunIds)
        && IssueId == other.IssueId
        && UnknownCount == other.UnknownCount;

    public override int GetHashCode() => HashCode.Combine(Id, Value, Denominator, RunIds.Count, IssueId, UnknownCount);
}
