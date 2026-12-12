using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>
/// One code-computed figure a verdict may cite: a stable id, its definition, a value over a denominator, the newest runs
/// or issues behind it and, for a repository-scoped source, that repository. A <see langword="null"/> value or
/// denominator is unknown, never zero; <see cref="UnknownCount"/> counts the rows a source left out as unknown.
/// <see cref="NoData"/> marks a figure over a window with nothing to count, so it is told apart from a figure of 0.
/// <see cref="Items"/> names what a list figure counts, such as the settings still at their default.
/// </summary>
internal sealed record MetricEntry
{
    public const int MaxRunIds = 20;

    public const int MaxIssueIds = 20;

    private MetricEntry(
        MetricEntryId id,
        string definition,
        EntryFamily family,
        decimal? value,
        decimal? denominator,
        IReadOnlyList<Guid> runIds,
        MonitoredRepositoryId? repositoryId,
        IReadOnlyList<Guid> issueIds,
        int? unknownCount,
        bool noData,
        IReadOnlyList<string> items,
        bool isNew,
        MetricDirection direction,
        MetricTrend? trend)
    {
        Id = id;
        Definition = definition;
        Family = family;
        Value = value;
        Denominator = denominator;
        RunIds = runIds;
        RepositoryId = repositoryId;
        IssueIds = issueIds;
        UnknownCount = unknownCount;
        NoData = noData;
        Items = items;
        IsNew = isNew;
        Direction = direction;
        Trend = trend;
    }

    public MetricEntryId Id { get; }

    public string Definition { get; }

    /// <summary>The entry's family and key; its template renders to <see cref="Definition"/>.</summary>
    public EntryFamily Family { get; }

    public decimal? Value { get; }

    public decimal? Denominator { get; }

    public IReadOnlyList<Guid> RunIds { get; }

    public MonitoredRepositoryId? RepositoryId { get; }

    public IReadOnlyList<Guid> IssueIds { get; }

    public int? UnknownCount { get; }

    public bool NoData { get; }

    public IReadOnlyList<string> Items { get; }

    /// <summary>Whether a run or issue behind the figure ended after the previous audit started.</summary>
    public bool IsNew { get; }

    /// <summary>Which way the figure improves, as its definition declares; a stored packet entry reads as none.</summary>
    public MetricDirection Direction { get; }

    /// <summary>How the latest finished week compares with the weeks before it; <see langword="null"/> when there is no trend.</summary>
    public MetricTrend? Trend { get; }

    public static Result<MetricEntry> Create(
        MetricEntryId id,
        string definition,
        decimal? value,
        decimal? denominator,
        IReadOnlyList<Guid> runIds,
        MonitoredRepositoryId? repositoryId,
        IReadOnlyList<Guid>? issueIds = null,
        int? unknownCount = null,
        bool noData = false,
        IReadOnlyList<string>? items = null,
        bool isNew = false,
        MetricDirection direction = MetricDirection.None,
        EntryFamily? family = null,
        MetricTrend? trend = null)
    {
        IReadOnlyList<Guid> issues = issueIds ?? [];
        EntryFamily entryFamily = family ?? EntryFamily.Single(id.Value, definition);

        if (string.IsNullOrWhiteSpace(definition))
        {
            return Result<MetricEntry>.Fail(new Error("Improvement.BlankDefinition", $"Metric entry '{id}' has no definition."));
        }

        if (entryFamily.Render() != definition)
        {
            return Result<MetricEntry>.Fail(new Error(
                "Improvement.DefinitionMismatch",
                $"Metric entry '{id}' has a family template that does not render to its definition."));
        }

        if (runIds.Count > MaxRunIds)
        {
            return Result<MetricEntry>.Fail(new Error(
                "Improvement.TooManyRunIds",
                $"Metric entry '{id}' carries {runIds.Count} run ids; at most {MaxRunIds} are kept."));
        }

        if (issues.Count > MaxIssueIds)
        {
            return Result<MetricEntry>.Fail(new Error(
                "Improvement.TooManyIssueIds",
                $"Metric entry '{id}' carries {issues.Count} issue ids; at most {MaxIssueIds} are kept."));
        }

        return Result<MetricEntry>.Ok(new MetricEntry(
            id,
            definition,
            entryFamily,
            value,
            denominator,
            [.. runIds.Distinct()],
            repositoryId,
            [.. issues.Distinct()],
            unknownCount,
            noData,
            items ?? [],
            isNew,
            direction,
            trend));
    }

    public MetricEntry MarkedNew() =>
        new(Id, Definition, Family, Value, Denominator, RunIds, RepositoryId, IssueIds, UnknownCount, NoData, Items,
            isNew: true, Direction, Trend);

    /// <summary>The entry with only its first, newest, <paramref name="maxIds"/> run ids and issue ids.</summary>
    public MetricEntry WithNewestIds(int maxIds) =>
        new(Id, Definition, Family, Value, Denominator, [.. RunIds.Take(maxIds)], RepositoryId,
            [.. IssueIds.Take(maxIds)], UnknownCount, NoData, Items, IsNew, Direction, Trend);

    public MetricEntry WithTrend(MetricTrend? trend) =>
        new(Id, Definition, Family, Value, Denominator, RunIds, RepositoryId, IssueIds, UnknownCount, NoData, Items, IsNew,
            Direction, trend);
}
