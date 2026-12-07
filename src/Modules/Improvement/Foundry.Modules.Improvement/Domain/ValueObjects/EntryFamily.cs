using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>
/// The family a metric entry belongs to, its key within it and the family's definition template
/// (<see cref="MetricTemplate"/>). The role reads each family's template once and an entry's definition as that template
/// rendered with the entry's key.
/// </summary>
internal sealed record EntryFamily(string Name, string Key, string Template)
{
    /// <summary>A single entry: its own family, with an empty key and its whole definition as template.</summary>
    public static EntryFamily Single(string id, string definition) => new(id, string.Empty, definition);

    public string Render() => MetricTemplate.Render(Template, Key);
}
