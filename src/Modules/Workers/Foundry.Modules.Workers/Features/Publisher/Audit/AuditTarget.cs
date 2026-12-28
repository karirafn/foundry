namespace Foundry.Modules.Workers.Features.Publisher.Audit;

/// <summary>What the Publisher's audit mode made of a requested target repository's default branch.</summary>
internal abstract record AuditTarget
{
    private AuditTarget()
    {
    }

    /// <summary>The default branch is in <c>in/target.bundle</c>; <see cref="Paths"/> are its blob paths.</summary>
    public sealed record Bundled(IReadOnlyList<string> Paths) : AuditTarget;

    /// <summary>The repository has no default branch to bundle (e.g. <c>no_default_branch</c>), so no bundle was written.</summary>
    public sealed record Unavailable(string Reason) : AuditTarget;
}
