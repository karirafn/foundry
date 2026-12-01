using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>
/// One code-computed figure a verdict may cite: a stable id, its definition, a value over a denominator, the newest runs
/// behind it and, for a repository-scoped source, that repository. A <see langword="null"/> value or denominator is
/// unknown, never zero.
/// </summary>
internal sealed record MetricEntry
{
    public const int MaxRunIds = 20;

    private MetricEntry(
        MetricEntryId id,
        string definition,
        decimal? value,
        decimal? denominator,
        IReadOnlyList<Guid> runIds,
        MonitoredRepositoryId? repositoryId)
    {
        Id = id;
        Definition = definition;
        Value = value;
        Denominator = denominator;
        RunIds = runIds;
        RepositoryId = repositoryId;
    }

    public MetricEntryId Id { get; }

    public string Definition { get; }

    public decimal? Value { get; }

    public decimal? Denominator { get; }

    public IReadOnlyList<Guid> RunIds { get; }

    public MonitoredRepositoryId? RepositoryId { get; }

    public static Result<MetricEntry> Create(
        MetricEntryId id,
        string definition,
        decimal? value,
        decimal? denominator,
        IReadOnlyList<Guid> runIds,
        MonitoredRepositoryId? repositoryId)
    {
        if (string.IsNullOrWhiteSpace(definition))
        {
            return Result<MetricEntry>.Fail(new Error("Improvement.BlankDefinition", $"Metric entry '{id}' has no definition."));
        }

        if (runIds.Count > MaxRunIds)
        {
            return Result<MetricEntry>.Fail(new Error(
                "Improvement.TooManyRunIds",
                $"Metric entry '{id}' carries {runIds.Count} run ids; at most {MaxRunIds} are kept."));
        }

        return Result<MetricEntry>.Ok(new MetricEntry(id, definition, value, denominator, [.. runIds.Distinct()], repositoryId));
    }
}
