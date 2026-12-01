using System.Diagnostics;

using Foundry.Modules.Issues.Contracts;

namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// Which <see cref="DispatchContext"/> variant a run was claimed with, named by that variant's JSON discriminator. It is
/// coarser than the issue's Run Kind: every revision trigger is one <see cref="Revision"/>.
/// </summary>
public sealed record DispatchContextKind
{
    public static readonly DispatchContextKind Fresh = new("fresh");

    public static readonly DispatchContextKind Revision = new("revision");

    public static readonly DispatchContextKind Continuation = new("continuation");

    public static readonly DispatchContextKind Triage = new("triage");

    public static readonly DispatchContextKind Review = new("review");

    public static readonly IReadOnlyList<DispatchContextKind> All = [Fresh, Revision, Continuation, Triage, Review];

    private DispatchContextKind(string name)
    {
        Name = name;
    }

    public string Name { get; }

    public static DispatchContextKind Of(DispatchContext context) =>
        context switch
        {
            DispatchContext.Fresh => Fresh,
            DispatchContext.Revision => Revision,
            DispatchContext.Continuation => Continuation,
            DispatchContext.Triage => Triage,
            DispatchContext.Review => Review,
            _ => throw new UnreachableException($"Unknown {nameof(DispatchContext)} variant: {context.GetType().Name}"),
        };

    /// <summary>
    /// Rehydrates a recorded kind. An unknown name is kept as recorded, so history from a variant that was later removed
    /// still loads.
    /// </summary>
    public static DispatchContextKind FromStored(string name) =>
        All.FirstOrDefault(kind => string.Equals(kind.Name, name, StringComparison.Ordinal)) ?? new DispatchContextKind(name);

    public override string ToString() => Name;
}
