namespace Foundry.Modules.Improvement.Domain.Audits;

/// <summary>
/// One thing that slowed an audit, as its verdict reported it: the friction <see cref="Category"/> token and a
/// model-written <see cref="Note"/>.
/// </summary>
internal sealed record AuditFriction
{
    public AuditFriction(string category, string note)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        ArgumentException.ThrowIfNullOrWhiteSpace(note);

        Category = category;
        Note = note;
    }

    public string Category { get; }

    public string Note { get; }
}
