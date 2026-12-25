using Foundry.Modules.Workers.Features.Publisher.HostProbe;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Modules.Workers.Features.Publisher.Publish;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher.Rebase;
using Foundry.Modules.Workers.Features.Publisher.Restore;

namespace Foundry.Modules.Workers.Features.Publisher;

/// <summary>
/// The Publisher (ADR 0100): a short-lived, model-free container that holds the provider token for one worker run, so
/// no worker container spec carries a provider credential.
/// </summary>
internal interface IPublisher
{
    /// <summary>
    /// Prepare mode: creates the run's Hand-off volume and writes the run's base bundle to it, ready for the worker
    /// to clone. Never throws for a Docker or provider failure; it returns <see cref="PrepareOutcome.Failed"/>.
    /// </summary>
    Task<PrepareOutcome> PrepareAsync(PrepareRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Audit mode: creates a retrospective's Hand-off volume, writes its input there and, when asked, bundles the Foundry
    /// source at one commit. Never throws for a Docker or provider failure; it returns <see cref="AuditPrepareOutcome.Failed"/>.
    /// </summary>
    Task<AuditPrepareOutcome> PrepareAuditAsync(AuditPrepareRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Publish mode: pushes the run's Run bundle from the Hand-off volume to the run's branch. Never throws for a Docker or
    /// provider failure; it returns <see cref="PublishResult.Failed"/>.
    /// </summary>
    Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Probe mode: one <c>ls-remote HEAD</c> against the request's repository, to tell whether its provider host can be
    /// reached again. Never throws for a Docker or provider failure; it returns <see cref="HostProbeOutcome.Inconclusive"/>.
    /// </summary>
    Task<HostProbeOutcome> ProbeAsync(HostProbeRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Rebase mode: rebases a pull request's branch onto the default-branch head and pushes it with a lease, with no
    /// worker run. Never throws for a Docker or provider failure; it returns <see cref="RebaseOutcome.Failed"/>.
    /// </summary>
    Task<RebaseOutcome> RebaseAsync(RebaseRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Restore mode: restores files the Diff gate reverted from the branch's history, in one commit pushed with a lease
    /// on the head a person allowed them against, with no worker run. Never throws for a Docker or provider failure; it
    /// returns <see cref="RestoreOutcome.Failed"/>.
    /// </summary>
    Task<RestoreOutcome> RestoreAsync(RestoreRequest request, CancellationToken cancellationToken);
}
