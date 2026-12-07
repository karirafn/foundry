using Foundry.Shared;

namespace Foundry.Modules.Workers.Contracts;

/// <summary>
/// A figure's stable dotted id, the family it belongs to with its key and the family's definition template
/// (<see cref="MetricTemplate"/>), and which way it improves. The definition stored beside the value is the template
/// rendered with the key.
/// </summary>
public sealed record WorkerMetricDefinition
{
    /// <summary>A single figure: its own family, with an empty key and the whole definition as template.</summary>
    public WorkerMetricDefinition(string id, string definition, MetricDirection direction = MetricDirection.None)
        : this(id, id, string.Empty, definition, direction)
    {
    }

    private WorkerMetricDefinition(string id, string family, string key, string template, MetricDirection direction)
    {
        Id = id;
        Family = family;
        Key = key;
        Template = template;
        Direction = direction;
    }

    public string Id { get; }

    public string Family { get; }

    public string Key { get; }

    public string Template { get; }

    public MetricDirection Direction { get; }

    public string Definition => MetricTemplate.Render(Template, Key);

    /// <summary>A figure of the family <c>&lt;familyPrefix&gt;.*</c> whose id ends in <paramref name="key"/>.</summary>
    public static WorkerMetricDefinition Keyed(
        string familyPrefix,
        string key,
        string template,
        MetricDirection direction = MetricDirection.None) =>
        new(MetricTemplate.IdOf(familyPrefix, key), MetricTemplate.FamilyOf(familyPrefix), key, template, direction);
}
