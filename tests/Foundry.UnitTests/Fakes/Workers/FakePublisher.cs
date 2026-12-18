using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.HostProbe;
using Foundry.Modules.Workers.Features.Publisher.Audit;
using Foundry.Modules.Workers.Features.Publisher.Prepare;
using Foundry.Modules.Workers.Features.Publisher.Publish;
using Foundry.Modules.Workers.Features.Publisher.Rebase;
using Foundry.Modules.Workers.Features.Publisher.Restore;
using Foundry.Shared;

namespace Foundry.UnitTests.Fakes.Workers;

/// <summary>
/// Records each Prepare request and answers with a scripted outcome (by default, a prepared base, carrying
/// <paramref name="reviewPacket"/> or an empty packet when the request names a review).
/// </summary>
internal sealed class FakePublisher(PrepareOutcome? outcome = null, ReviewPacketFacts? reviewPacket = null) : IPublisher
{
    public static readonly CommitSha DefaultBranchHead = CommitSha.From("1111111111111111111111111111111111111111");

    public static readonly CommitSha RunBranchHead = CommitSha.From("2222222222222222222222222222222222222222");

    private readonly List<PrepareRequest> _requests = [];

    public IReadOnlyList<PrepareRequest> Requests => _requests;

    private readonly List<AuditPrepareRequest> _auditRequests = [];

    public IReadOnlyList<AuditPrepareRequest> AuditRequests => _auditRequests;

    /// <summary>What audit mode returns; by default the input is written and no source was read.</summary>
    public AuditPrepareOutcome AuditOutcome { get; set; } = new AuditPrepareOutcome.Prepared(Source: null, CommitNotOnRemote: false, Target: null);

    public Task<AuditPrepareOutcome> PrepareAuditAsync(AuditPrepareRequest request, CancellationToken cancellationToken)
    {
        _auditRequests.Add(request);
        return Task.FromResult(AuditOutcome);
    }

    public Task<PrepareOutcome> PrepareAsync(PrepareRequest request, CancellationToken cancellationToken)
    {
        _requests.Add(request);

        PrepareOutcome prepared = new PrepareOutcome.Prepared(
            new RunBase(DefaultBranchHead, request.RunBranch is null ? null : RunBranchHead),
            request.Review is null ? null : reviewPacket ?? new ReviewPacketFacts([], patchId: null));

        return Task.FromResult(outcome ?? prepared);
    }

    private readonly List<PublishRequest> _publishRequests = [];

    private readonly Queue<PublishResult> _publishResults = new();

    public IReadOnlyList<PublishRequest> PublishRequests => _publishRequests;

    /// <summary>Scripts the next Publish results, in order; once they run out every publish has nothing to publish.</summary>
    public FakePublisher WithPublishResults(params PublishResult[] results)
    {
        foreach (PublishResult result in results)
        {
            _publishResults.Enqueue(result);
        }

        return this;
    }

    public Task<PublishResult> PublishAsync(PublishRequest request, CancellationToken cancellationToken)
    {
        _publishRequests.Add(request);
        return Task.FromResult(_publishResults.TryDequeue(out PublishResult? result) ? result : new PublishResult.NothingToPublish());
    }
    private readonly List<HostProbeRequest> _probeRequests = [];

    private readonly Queue<HostProbeOutcome> _probeOutcomes = new();

    public IReadOnlyList<HostProbeRequest> ProbeRequests => _probeRequests;

    /// <summary>Scripts the next probe outcomes, in order; once they run out every probe finds the host reachable.</summary>
    public FakePublisher WithProbeOutcomes(params HostProbeOutcome[] outcomes)
    {
        foreach (HostProbeOutcome outcome in outcomes)
        {
            _probeOutcomes.Enqueue(outcome);
        }

        return this;
    }

    public Task<HostProbeOutcome> ProbeAsync(HostProbeRequest request, CancellationToken cancellationToken)
    {
        _probeRequests.Add(request);
        return Task.FromResult(_probeOutcomes.TryDequeue(out HostProbeOutcome? next) ? next : new HostProbeOutcome.Reachable());
    }

    private readonly List<RebaseRequest> _rebaseRequests = [];

    private readonly Queue<RebaseOutcome> _rebaseOutcomes = new();

    private Func<RebaseRequest, CancellationToken, Task>? _beforeRebase;

    public IReadOnlyList<RebaseRequest> RebaseRequests
    {
        get
        {
            lock (_rebaseRequests)
            {
                return [.. _rebaseRequests];
            }
        }
    }

    /// <summary>Scripts the next rebase outcomes, in order; once they run out every rebase finds the branch up to date.</summary>
    public FakePublisher WithRebaseOutcomes(params RebaseOutcome[] outcomes)
    {
        foreach (RebaseOutcome outcome in outcomes)
        {
            _rebaseOutcomes.Enqueue(outcome);
        }

        return this;
    }

    /// <summary>Runs <paramref name="beforeRebase"/> inside each rebase, after it is recorded and before it answers.</summary>
    public FakePublisher WithRebaseHook(Func<RebaseRequest, CancellationToken, Task> beforeRebase)
    {
        _beforeRebase = beforeRebase;
        return this;
    }

    public async Task<RebaseOutcome> RebaseAsync(RebaseRequest request, CancellationToken cancellationToken)
    {
        RebaseOutcome? next;
        lock (_rebaseRequests)
        {
            _rebaseRequests.Add(request);
            _rebaseOutcomes.TryDequeue(out next);
        }

        if (_beforeRebase is { } hook)
        {
            await hook(request, cancellationToken);
        }

        return next ?? new RebaseOutcome.UpToDate();
    }

    private readonly List<RestoreRequest> _restoreRequests = [];

    private readonly Queue<RestoreOutcome> _restoreOutcomes = new();

    private Func<RestoreRequest, CancellationToken, Task>? _beforeRestore;

    public IReadOnlyList<RestoreRequest> RestoreRequests
    {
        get
        {
            lock (_restoreRequests)
            {
                return [.. _restoreRequests];
            }
        }
    }

    /// <summary>Scripts the next restore outcomes, in order; once they run out every restore fails.</summary>
    public FakePublisher WithRestoreOutcomes(params RestoreOutcome[] outcomes)
    {
        lock (_restoreRequests)
        {
            foreach (RestoreOutcome outcome in outcomes)
            {
                _restoreOutcomes.Enqueue(outcome);
            }
        }

        return this;
    }

    /// <summary>Runs <paramref name="beforeRestore"/> inside each restore, after it is recorded and before it answers.</summary>
    public FakePublisher WithRestoreHook(Func<RestoreRequest, CancellationToken, Task> beforeRestore)
    {
        _beforeRestore = beforeRestore;
        return this;
    }

    public async Task<RestoreOutcome> RestoreAsync(RestoreRequest request, CancellationToken cancellationToken)
    {
        RestoreOutcome? next;
        lock (_restoreRequests)
        {
            _restoreRequests.Add(request);
            _restoreOutcomes.TryDequeue(out next);
        }

        if (_beforeRestore is { } hook)
        {
            await hook(request, cancellationToken);
        }

        return next ?? new RestoreOutcome.Failed("No restore outcome was scripted.");
    }
}
