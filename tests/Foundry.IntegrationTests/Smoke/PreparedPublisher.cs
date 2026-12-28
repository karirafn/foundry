using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.HostProbe;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Modules.Workers.Features.Publisher.Publish;
using Foundry.Modules.Workers.Features.Publisher.Rebase;
using Foundry.Shared;

namespace Foundry.IntegrationTests.Smoke;

/// <summary>A Publisher with no Docker behind it: every Prepare succeeds with a fixed base, and every Publish pushes one commit, and every rebase finds the branch up to date.</summary>
internal sealed class PreparedPublisher : IPublisher
{
    private static readonly CommitSha Head = CommitSha.From("0123456789abcdef0123456789abcdef01234567");

    public Task<AuditPrepareOutcome> PrepareAuditAsync(AuditPrepareRequest request, CancellationToken cancellationToken) =>
        throw new NotSupportedException();

    public Task<PrepareOutcome> PrepareAsync(PrepareRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return Task.FromResult<PrepareOutcome>(
            new PrepareOutcome.Prepared(new RunBase(Head, request.RunBranch is null ? null : Head)));
    }

    public Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        return Task.FromResult<PublishResult>(new PublishResult.Published(Head, 1, ["feat: smoke-tested feature"], [], []));
    }

    public Task<HostProbeOutcome> ProbeAsync(HostProbeRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<HostProbeOutcome>(new HostProbeOutcome.Reachable());

    public Task<RebaseOutcome> RebaseAsync(RebaseRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<RebaseOutcome>(new RebaseOutcome.UpToDate());

    public Task<Foundry.Modules.Workers.Features.Publisher.Restore.RestoreOutcome> RestoreAsync(
        Foundry.Modules.Workers.Features.Publisher.Restore.RestoreRequest request,
        CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
