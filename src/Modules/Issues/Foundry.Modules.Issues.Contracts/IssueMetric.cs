using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Issues.Contracts;

/// <summary>
/// One code-computed lifecycle figure. A figure is identified by its <see cref="Id"/> together with its
/// <see cref="RepositoryId"/>: a repository-scoped figure is returned once over all repositories (no repository id) and
/// once per monitored repository that has data.
/// </summary>
public sealed record IssueMetric
{
    /// <summary>The most issue ids a figure carries, so a long list never crowds out the figure itself.</summary>
    public const int MaxIssueIds = 20;

    /// <param name="value">The figure, or <see langword="null"/> when it is unknown; an unknown figure is never 0.</param>
    /// <param name="denominator">What <paramref name="value"/> is a share of, or <see langword="null"/> when it has none.</param>
    /// <param name="issueIds">The issues behind the figure, newest first; only the first <see cref="MaxIssueIds"/> are kept.</param>
    /// <param name="unknownCount">The rows or issues left out of the figure because a field it needs was not recorded.</param>
    public IssueMetric(
        IssueMetricDefinition definition,
        decimal? value,
        int? denominator,
        IReadOnlyList<IssueId> issueIds,
        MonitoredRepositoryId? repositoryId = null,
        int unknownCount = 0)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(issueIds);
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
        IssueIds = [.. issueIds.Take(MaxIssueIds)];
        RepositoryId = repositoryId;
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

    public IReadOnlyList<IssueId> IssueIds { get; }

    public MonitoredRepositoryId? RepositoryId { get; }

    public int UnknownCount { get; }

    public bool Equals(IssueMetric? other) =>
        other is not null
        && Id == other.Id
        && Definition == other.Definition
        && Family == other.Family
        && Key == other.Key
        && Template == other.Template
        && Direction == other.Direction
        && Value == other.Value
        && Denominator == other.Denominator
        && IssueIds.SequenceEqual(other.IssueIds)
        && RepositoryId == other.RepositoryId
        && UnknownCount == other.UnknownCount;

    public override int GetHashCode() => HashCode.Combine(Id, Value, Denominator, IssueIds.Count, RepositoryId, UnknownCount);
}
