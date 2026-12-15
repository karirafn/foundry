using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.Publisher.Audit;

internal abstract record AuditPrepareOutcome
{
    private AuditPrepareOutcome()
    {
    }

    /// <summary>
    /// The input is on the Hand-off volume. <see cref="Source"/> is the bundled commit and its tree, or
    /// <see langword="null"/> when no source was asked for or the commit is not on the remote
    /// (<see cref="CommitNotOnRemote"/>). <see cref="Target"/> is <see langword="null"/> when no target was asked for.
    /// </summary>
    public sealed record Prepared(RetrospectiveSourceFacts? Source, bool CommitNotOnRemote, AuditTarget? Target)
        : AuditPrepareOutcome;

    /// <summary>The input could not be written, or the source could not be fetched, so no worker may start.</summary>
    public sealed record Failed(FailureReason Reason) : AuditPrepareOutcome;
}
