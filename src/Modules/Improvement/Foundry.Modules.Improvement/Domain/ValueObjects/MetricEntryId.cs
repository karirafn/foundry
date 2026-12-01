using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>The stable id of a code-computed metric entry, which a verdict cites as evidence.</summary>
internal sealed record MetricEntryId
{
    private MetricEntryId(string value)
    {
        Value = value;
    }

    public string Value { get; }

    public static Result<MetricEntryId> Create(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? Result<MetricEntryId>.Fail(new Error("Improvement.BlankEntryId", "A metric entry id must not be blank."))
            : Result<MetricEntryId>.Ok(new MetricEntryId(value.Trim()));

    public override string ToString() => Value;
}
