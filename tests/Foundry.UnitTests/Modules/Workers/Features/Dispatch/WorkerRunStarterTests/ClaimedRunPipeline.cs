using Foundry.Modules.Credentials.Contracts.Queries;
using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Features.Runs;
using Foundry.Modules.Workers.Features.Activity;
using Foundry.Modules.Workers.Features.Checks;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.DependencyScan;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Improvement;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

/// <summary>
/// Takes a claim the way production does: <see cref="IssueClaimedHandler"/> commits the starting run, then one
/// <see cref="WorkerRunStarter"/> tick starts it with the given collaborators. Every scope shares one
/// <see cref="DbContext"/>, so a test reads what the start committed through the context it seeded.
/// </summary>
internal sealed class ClaimedRunPipeline
{
    private readonly DbContext _dbContext;
    private readonly IGlobalSettingsQueries _settingsQueries;
    private readonly IWorkerRoleCatalogStore _roleCatalog;
    private readonly IIntegrationEventDispatcher _integrationEventDispatcher;
    private readonly ServiceProvider _services;

    public ClaimedRunPipeline(
        DbContext dbContext,
        IWorkerOrchestrator orchestrator,
        IPublisher publisher,
        IDomainEventDispatcher domainEventDispatcher,
        IIntegrationEventDispatcher integrationEventDispatcher,
        IGlobalSettingsQueries settingsQueries,
        ICredentialQueries credentialQueries,
        IPostExitProviderQueries postExitProviderQueries,
        IFailingJobLogQueries failingJobLogQueries,
        IWorkerRoleCatalogStore roleCatalog,
        IRepositoryDispatchQueries repositoryDispatchQueries,
        IIssueContentQueries issueContentQueries,
        ITrackerContextQueries trackerContextQueries,
        ISystemNotificationBroadcaster broadcaster,
        IWorkerHostEntryResolver hostEntryResolver,
        ILogger<WorkerRunStart> logger,
        IDependencyScanner? dependencyScanner = null,
        IRetrospectiveInputQueries? retrospectiveInputQueries = null,
        IPostmortemSuggestionQueries? postmortemSuggestionQueries = null,
        IIssueImageQueries? reviewImageQueries = null,
        IPipelineResultQueries? pipelineResultQueries = null,
        IVettingInputQueries? vettingInputQueries = null,
        ILogger<RunEvidenceReader>? evidenceLogger = null)
    {
        _dbContext = dbContext;
        _settingsQueries = settingsQueries;
        _roleCatalog = roleCatalog;
        _integrationEventDispatcher = integrationEventDispatcher;

        ServiceCollection services = new();
        services.AddSingleton(dbContext);
        services.AddSingleton(orchestrator);
        services.AddSingleton(publisher);
        services.AddSingleton(domainEventDispatcher);
        services.AddSingleton(integrationEventDispatcher);
        services.AddSingleton(settingsQueries);
        services.AddSingleton(credentialQueries);
        services.AddSingleton(postExitProviderQueries);
        services.AddSingleton(failingJobLogQueries);
        services.AddSingleton(reviewImageQueries ?? new StubIssueImageQueries());
        services.AddSingleton(roleCatalog);
        services.AddSingleton(repositoryDispatchQueries);
        services.AddSingleton(issueContentQueries);
        services.AddSingleton(trackerContextQueries);
        services.AddSingleton(broadcaster);
        services.AddSingleton(hostEntryResolver);
        services.AddSingleton(dependencyScanner ?? new FakeDependencyScanner());
        services.AddSingleton(pipelineResultQueries ?? new StubPipelineResultQueries());
        services.AddSingleton(logger);
        services.AddSingleton(evidenceLogger ?? NullLogger<RunEvidenceReader>.Instance);
        services.AddScoped<IIssueRunFactQueries, IssueRunFactQueries>();
        services.AddSingleton(retrospectiveInputQueries ?? new NullRetrospectiveInputQueries());
        services.AddSingleton(vettingInputQueries ?? new StubVettingInputQueries());
        services.AddSingleton(postmortemSuggestionQueries ?? new StubPostmortemSuggestionQueries());
        services.AddScoped<IChecksRunQueries, ChecksRunQueries>();
        services.AddScoped<WorkerRunStart>();
        services.AddScoped<RunEvidenceReader>();
        _services = services.BuildServiceProvider();
    }

    public async Task HandleAsync(IssueClaimed @event, CancellationToken cancellationToken)
    {
        WorkerRunStartSignal signal = new();
        IssueClaimedHandler handler = new(
            _dbContext,
            _settingsQueries,
            _roleCatalog,
            signal,
            new AgentActivityReconcileSignal(),
            NullLogger<IssueClaimedHandler>.Instance);
        await handler.HandleAsync(@event, cancellationToken);

        WorkerRunStarter starter = new(
            _services.GetRequiredService<IServiceScopeFactory>(),
            signal,
            new StartingRunOwnership(),
            TimeProvider.System,
            NullLogger<WorkerRunStarter>.Instance);
        await starter.TickForTest(cancellationToken);
    }

    /// <summary>
    /// Starts a postmortem the way production does: a pending request waits, <see cref="PostmortemSlotGrantedHandler"/> gives it the
    /// granted slot, then one <see cref="WorkerRunStarter"/> tick starts it.
    /// </summary>
    public async Task StartPostmortemAsync(FinishedIssueDispatch finished, CancellationToken cancellationToken)
    {
        WorkerRunId workerRunId = WorkerRunId.New();
        _dbContext.Set<DispatchReservation>().Add(new DispatchReservationBuilder().WithWorkerRunId(workerRunId).Build());
        _dbContext.Set<PendingPostmortem>().Add(PendingPostmortem.Request(Guid.NewGuid(), finished.IssueId, DateTimeOffset.UtcNow));
        await _dbContext.SaveChangesAsync(cancellationToken);
        _dbContext.ChangeTracker.Clear();

        WorkerRunStartSignal signal = new();
        PostmortemSlotGrantedHandler handler = new(
            _dbContext,
            new StubFinishedIssueQueries(finished),
            _settingsQueries,
            new NullDispatchPauseQueries(),
            new EveryRepositoryEligibleQuery(),
            _roleCatalog,
            signal,
            new AgentActivityReconcileSignal(),
            _integrationEventDispatcher,
            TimeProvider.System,
            NullLogger<PostmortemSlotGrantedHandler>.Instance);
        await handler.HandleAsync(new PostmortemSlotGranted(workerRunId, finished.IssueId.Value), cancellationToken);

        WorkerRunStarter starter = new(
            _services.GetRequiredService<IServiceScopeFactory>(),
            signal,
            new StartingRunOwnership(),
            TimeProvider.System,
            NullLogger<WorkerRunStarter>.Instance);
        await starter.TickForTest(cancellationToken);
    }

    private sealed class StubFinishedIssueQueries(FinishedIssueDispatch finished) : IFinishedIssueQueries
    {
        public Task<FinishedIssueDispatch?> GetFinishedIssueAsync(IssueId issueId, CancellationToken cancellationToken) =>
            Task.FromResult<FinishedIssueDispatch?>(finished);
    }

    /// <summary>
    /// Starts a retrospective the way production does once <see cref="ClaimSkippedHandler"/> has begun it: the starting
    /// run with no issue is committed, then one <see cref="WorkerRunStarter"/> tick starts it. The run is begun here so a
    /// test chooses the Foundry commit it records.
    /// </summary>
    /// <summary>
    /// Starts a vetting run the way production does once <see cref="ClaimSkippedHandler"/> has begun it: the starting run
    /// is committed, then one <see cref="WorkerRunStarter"/> tick starts it.
    /// </summary>
    public async Task StartVettingAsync(Guid suggestionId, Guid vettingId, string? foundryCommit, CancellationToken cancellationToken)
    {
        _dbContext.Set<WorkerRun>().Add(StartingRun.BeginVetting(
            suggestionId,
            vettingId,
            WorkerRunId.New(),
            WorkerRole.Vetting,
            "foundry-worker:latest",
            new RunModel(demand: null, string.Empty, string.Empty),
            foundryCommit));
        await _dbContext.SaveChangesAsync(cancellationToken);
        _dbContext.ChangeTracker.Clear();

        WorkerRunStarter starter = new(
            _services.GetRequiredService<IServiceScopeFactory>(),
            new WorkerRunStartSignal(),
            new StartingRunOwnership(),
            TimeProvider.System,
            NullLogger<WorkerRunStarter>.Instance);
        await starter.TickForTest(cancellationToken);
    }

    public async Task StartRetrospectiveAsync(Guid auditId, string? foundryCommit, CancellationToken cancellationToken)
    {
        _dbContext.Set<WorkerRun>().Add(StartingRun.BeginWithoutIssue(
            auditId,
            WorkerRunId.New(),
            WorkerRole.Retrospective,
            "foundry-worker:latest",
            new RunModel(demand: null, string.Empty, string.Empty),
            foundryCommit));
        await _dbContext.SaveChangesAsync(cancellationToken);
        _dbContext.ChangeTracker.Clear();

        WorkerRunStarter starter = new(
            _services.GetRequiredService<IServiceScopeFactory>(),
            new WorkerRunStartSignal(),
            new StartingRunOwnership(),
            TimeProvider.System,
            NullLogger<WorkerRunStarter>.Instance);
        await starter.TickForTest(cancellationToken);
    }
}
