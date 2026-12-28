using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Issues;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Issues.Features.CredentialReactions;
using Foundry.Modules.Issues.Features.DispatchReactions;
using Foundry.Modules.Issues.Features.Metrics;
using Foundry.Modules.Issues.Features.ProviderReactions;
using Foundry.Modules.Issues.Features.StateChanges;
using Foundry.Modules.Issues.Features.WorkerReactions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Monitoring.Features.Repositories;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

public sealed class AddIssuesModule : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _serviceProvider;

    public AddIssuesModule()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        ServiceCollection services = new();

        services.AddDbContext<FoundryDbContext>(opts =>
            opts.UseSqlite(_connection));
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<FoundryDbContext>());

        services.AddLogging();
        services.AddScoped<IDomainEventDispatcher, DomainEventDispatcher>();
        services.AddScoped<IIntegrationEventDispatcher, NullIntegrationEventDispatcher>();
        services.AddScoped<IRepositoryDispatchQueries, NullRepositoryDispatchQueries>();
        services.AddScoped<IDispatchPauseQueries, NullDispatchPauseQueries>();
        services.AddScoped<IIssueBlockerQueries, StubIssueBlockerQueries>();
        services.AddScoped<IPostExitProviderQueries, StubBranchWorkQueries>();
        services.AddScoped<IRepositorySlugQueries, NullRepositorySlugQueries>();
        services.AddScoped<IRepositoryRemovalQueries, RepositoryRemovalQueries>();
        services.AddScoped<IRepositoryEligibilityQuery, NullRepositoryEligibilityQuery>();
        services.AddScoped<IWorkerRunQueries, NullWorkerRunQueries>();
        services.AddScoped<IGlobalSettingsQueries, NullGlobalSettingsQueries>();
        services.AddScoped<IMergeQueueQueries, NullMergeQueueQueries>();
        services.AddScoped<IReviewConflictQueries, NullReviewConflictQueries>();
        services.AddScoped<IRepositoryLifecycleSettingsQueries, NullRepositoryLifecycleSettingsQueries>();
        services.AddScoped<IPostmortemStatusQueries, StubPostmortemStatusQueries>();
        services.AddScoped<IPendingPostmortemQueries, StubPendingPostmortemQueries>();
        services.AddScoped<IRevertedFileRestoreQueries, StubRevertedFileRestoreQueries>();
        services.AddScoped<IChecksRunQueries, NullChecksRunQueries>();
        services.AddScoped<IChecksRunWaitQueries, NullChecksRunQueries>();
        services.AddScoped<IIssueBroadcaster, NullIssueBroadcaster>();
        services.AddIssuesModule();

        _serviceProvider = services.BuildServiceProvider();

        using IServiceScope scope = _serviceProvider.CreateScope();
        scope.ServiceProvider.GetRequiredService<FoundryDbContext>().Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _serviceProvider.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public void WhenServicesRegistered_IIssueQueriesResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIssueQueries queries = scope.ServiceProvider.GetRequiredService<IIssueQueries>();
        queries.ShouldBeOfType<IssueQueries>();
    }

    [Fact]
    public void WhenServicesRegistered_IIssuePollQueriesResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIssuePollQueries queries = scope.ServiceProvider.GetRequiredService<IIssuePollQueries>();
        queries.ShouldBeOfType<IssuePollQueries>();
    }

    [Fact]
    public void WhenServicesRegistered_IIssueMetricsQueriesResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIssueMetricsQueries queries = scope.ServiceProvider.GetRequiredService<IIssueMetricsQueries>();
        queries.ShouldBeOfType<IssueMetricsQueries>();
    }

    [Fact]
    public void WhenServicesRegistered_IssueDetectedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIntegrationEventHandler<IssueDetected> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<IssueDetected>>();
        handler.ShouldBeOfType<CreateIssueHandler>();
    }

    [Fact]
    public void WhenServicesRegistered_ChecksInfrastructureRetriedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIntegrationEventHandler<ChecksInfrastructureRetried> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<ChecksInfrastructureRetried>>();
        handler.ShouldBeOfType<ChecksInfrastructureRetriedHandler>();
    }

    [Fact]
    public void WhenServicesRegistered_ChecksRetriedBeforeFixHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIntegrationEventHandler<ChecksRetriedBeforeFix> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<ChecksRetriedBeforeFix>>();
        handler.ShouldBeOfType<ChecksRetriedBeforeFixHandler>();
    }

    [Fact]
    public void WhenServicesRegistered_IssueDetailsChangedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIntegrationEventHandler<IssueDetailsChanged> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<IssueDetailsChanged>>();
        handler.ShouldBeOfType<UpdateIssueDetailsHandler>();
    }

    [Fact]
    public void WhenServicesRegistered_IssueDependenciesDetectedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIntegrationEventHandler<IssueDependenciesDetected> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<IssueDependenciesDetected>>();
        handler.ShouldBeOfType<ProcessIssueDependenciesHandler>();
    }

    [Fact]
    public void WhenServicesRegistered_BlockerLinkFailedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIntegrationEventHandler<BlockerLinkFailed> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<BlockerLinkFailed>>();
        handler.ShouldBeOfType<BlockerLinkFailedHandler>();
    }

    [Fact]
    public void WhenServicesRegistered_WorkerCapacityAvailableHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIntegrationEventHandler<WorkerCapacityAvailable> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<WorkerCapacityAvailable>>();
        handler.ShouldBeOfType<WorkerCapacityAvailableHandler>();
    }

    [Fact]
    public void WhenServicesRegistered_WorkerRunCompletedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIntegrationEventHandler<WorkerRunCompleted> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<WorkerRunCompleted>>();
        handler.ShouldBeOfType<WorkerRunCompletedHandler>();
    }

    [Fact]
    public void WhenServicesRegistered_WorkerRunFailedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIntegrationEventHandler<WorkerRunFailed> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<WorkerRunFailed>>();
        handler.ShouldBeOfType<WorkerRunFailedHandler>();
    }

    [Fact]
    public void WhenServicesRegistered_ProviderIssueClosedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIntegrationEventHandler<ProviderIssueClosed> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<ProviderIssueClosed>>();
        handler.ShouldBeOfType<ProviderIssueClosedHandler>();
    }

    [Fact]
    public void WhenServicesRegistered_ProviderPullRequestClosedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIntegrationEventHandler<ProviderPullRequestClosed> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<ProviderPullRequestClosed>>();
        handler.ShouldBeOfType<ProviderPullRequestClosedHandler>();
    }

    [Fact]
    public void WhenServicesRegistered_PullRequestMarkedReadyHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIntegrationEventHandler<PullRequestMarkedReady> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<PullRequestMarkedReady>>();
        handler.ShouldBeOfType<PullRequestMarkedReadyHandler>();
    }

    [Fact]
    public void WhenServicesRegistered_IssueQueuedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IDomainEventHandler<IssueQueued> handler =
            scope.ServiceProvider.GetRequiredService<IDomainEventHandler<IssueQueued>>();
        handler.ShouldBeOfType<IssueStateChangedAdapter<IssueQueued>>();
    }

    [Fact]
    public void WhenServicesRegistered_IssueBlockedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IDomainEventHandler<IssueBlocked> handler =
            scope.ServiceProvider.GetRequiredService<IDomainEventHandler<IssueBlocked>>();
        handler.ShouldBeOfType<IssueStateChangedAdapter<IssueBlocked>>();
    }

    [Fact]
    public void WhenServicesRegistered_IssueTriageBlockedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IDomainEventHandler<IssueTriageBlocked> handler =
            scope.ServiceProvider.GetRequiredService<IDomainEventHandler<IssueTriageBlocked>>();
        handler.ShouldBeOfType<IssueStateChangedAdapter<IssueTriageBlocked>>();
    }

    [Fact]
    public void WhenServicesRegistered_TriageBlockersNamedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IEnumerable<IDomainEventHandler<TriageBlockersNamed>> handlers =
            scope.ServiceProvider.GetServices<IDomainEventHandler<TriageBlockersNamed>>();
        handlers.ShouldContain(handler => handler is TriageBlockersFoundBridge);
    }

    [Fact]
    public void WhenServicesRegistered_TriageDetailsDecidedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IEnumerable<IDomainEventHandler<TriageDetailsDecided>> handlers =
            scope.ServiceProvider.GetServices<IDomainEventHandler<TriageDetailsDecided>>();
        handlers.ShouldContain(handler => handler is TriageDecisionsRecordedBridge);
    }

    [Fact]
    public void WhenServicesRegistered_IssueClosedWithUnpublishedRunHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IEnumerable<IDomainEventHandler<IssueClosedWithUnpublishedRun>> handlers =
            scope.ServiceProvider.GetServices<IDomainEventHandler<IssueClosedWithUnpublishedRun>>();
        handlers.ShouldContain(handler => handler is IssueClosedWithUnpublishedRunBridge);
    }

    [Fact]
    public void WhenServicesRegistered_IssueCompletedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IDomainEventHandler<IssueCompleted> handler =
            scope.ServiceProvider.GetRequiredService<IDomainEventHandler<IssueCompleted>>();
        handler.ShouldBeOfType<IssueStateChangedAdapter<IssueCompleted>>();
    }

    [Fact]
    public void WhenServicesRegistered_IssueFailedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IDomainEventHandler<IssueFailed> handler =
            scope.ServiceProvider.GetRequiredService<IDomainEventHandler<IssueFailed>>();
        handler.ShouldBeOfType<IssueStateChangedAdapter<IssueFailed>>();
    }

    [Fact]
    public void WhenServicesRegistered_IssueInReviewHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IEnumerable<IDomainEventHandler<IssueInReview>> handlers =
            scope.ServiceProvider.GetServices<IDomainEventHandler<IssueInReview>>();
        handlers.ShouldSatisfyAllConditions(
            () => handlers.ShouldContain(handler => handler is IssueStateChangedAdapter<IssueInReview>),
            () => handlers.ShouldContain(handler => handler is IssueReviewNudgeBridge));
    }

    [Fact]
    public void WhenServicesRegistered_IssueUnchangedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IDomainEventHandler<IssueUnchanged> handler =
            scope.ServiceProvider.GetRequiredService<IDomainEventHandler<IssueUnchanged>>();
        handler.ShouldBeOfType<IssueStateChangedAdapter<IssueUnchanged>>();
    }

    [Fact]
    public void WhenServicesRegistered_IssueRevisionQueuedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IDomainEventHandler<IssueRevisionQueued> handler =
            scope.ServiceProvider.GetRequiredService<IDomainEventHandler<IssueRevisionQueued>>();
        handler.ShouldBeOfType<IssueStateChangedAdapter<IssueRevisionQueued>>();
    }

    [Fact]
    public void WhenServicesRegistered_IssueRevisionFailedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IDomainEventHandler<IssueRevisionFailed> handler =
            scope.ServiceProvider.GetRequiredService<IDomainEventHandler<IssueRevisionFailed>>();
        handler.ShouldBeOfType<IssueStateChangedAdapter<IssueRevisionFailed>>();
    }

    [Fact]
    public void WhenServicesRegistered_IssueInProgressHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IDomainEventHandler<IssueInProgress> handler =
            scope.ServiceProvider.GetRequiredService<IDomainEventHandler<IssueInProgress>>();
        handler.ShouldBeOfType<IssueStateChangedAdapter<IssueInProgress>>();
    }

    [Fact]
    public void WhenServicesRegistered_IssueRevisionInProgressHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IDomainEventHandler<IssueRevisionInProgress> handler =
            scope.ServiceProvider.GetRequiredService<IDomainEventHandler<IssueRevisionInProgress>>();
        handler.ShouldBeOfType<IssueStateChangedAdapter<IssueRevisionInProgress>>();
    }

    [Fact]
    public void WhenServicesRegistered_ProviderIssueUntrackedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIntegrationEventHandler<ProviderIssueUntracked> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<ProviderIssueUntracked>>();
        handler.ShouldBeOfType<ProviderIssueUntrackedHandler>();
    }

    [Fact]
    public void WhenServicesRegistered_DispatchResumedHandlerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IIntegrationEventHandler<DispatchResumed> handler =
            scope.ServiceProvider.GetRequiredService<IIntegrationEventHandler<DispatchResumed>>();
        handler.ShouldBeOfType<DispatchResumedHandler>();
    }

    [Fact]
    public void WhenServicesRegistered_DispatchCandidateSelectorResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        DispatchCandidateSelector selector = scope.ServiceProvider.GetRequiredService<DispatchCandidateSelector>();
        selector.ShouldNotBeNull();
    }

    [Fact]
    public void WhenServicesRegistered_IssueClaimerResolvable()
    {
        // Arrange & Act
        using IServiceScope scope = _serviceProvider.CreateScope();

        // Assert
        IssueClaimer claimer = scope.ServiceProvider.GetRequiredService<IssueClaimer>();
        claimer.ShouldNotBeNull();
    }

    private sealed class NullIssueBroadcaster : IIssueBroadcaster
    {
        public Task BroadcastAsync(IssueSummary summary, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class NullIntegrationEventDispatcher : IIntegrationEventDispatcher
    {
        public Task DispatchAsync(IEnumerable<IIntegrationEvent> events, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class NullRepositoryDispatchQueries : IRepositoryDispatchQueries
    {
        public Task<WorkerNuGetConfig?> GetWorkerNuGetConfigAsync(
            MonitoredRepositoryId repositoryId,
            string runSourceToken,
            CancellationToken cancellationToken) =>
            Task.FromResult<WorkerNuGetConfig?>(null);

        public async Task<RepositoryPublishReadiness?> GetPublishReadinessAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken) =>
            await GetDispatchInfoAsync(repositoryId, cancellationToken) is { } info
                ? new RepositoryPublishReadiness(info.Host, PublishHold.None)
                : null;

        public Task<RepositoryDispatchInfo?> GetDispatchInfoAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<RepositoryDispatchInfo?>(null);

        public Task<IReadOnlyList<RepositoryWaitFacts>> GetDispatchFactsAsync(
            IReadOnlyCollection<MonitoredRepositoryId> repositoryIds,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException("Dispatch wait facts are not asked here.");
    }

    private sealed class NullRepositoryEligibilityQuery : IRepositoryEligibilityQuery
    {
        public Task<RepositoryEligibilityInfo?> GetEligibilityAsync(
            Guid repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<RepositoryEligibilityInfo?>(null);

        public Task<IReadOnlyList<EligibleRepository>> GetEligibleRepositoriesAsync(
            IReadOnlyCollection<Guid> repositoryIds,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<EligibleRepository>>([]);

        public Task<IReadOnlyDictionary<Guid, string>> GetEligibilityStatusesAsync(
            IReadOnlyCollection<Guid> repositoryIds,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }

}
