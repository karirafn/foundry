using Foundry.Modules.Credentials.Contracts;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Modules.Workers.Domain.Events;
using Foundry.Modules.Workers.Features.CredentialsReactions;
using Foundry.Modules.Workers.Features.Activity;
using Foundry.Modules.Workers.Features.Checks;
using Foundry.Modules.Workers.Features.ContainerSpec;
using Foundry.Modules.Workers.Features.Dispatch;
using Foundry.Modules.Workers.Features.DependencyScan;
using Foundry.Modules.Workers.Features.DispatchPauses;
using Foundry.Modules.Workers.Features.HostPauses;
using Foundry.Modules.Workers.Features.HostSessions;
using Foundry.Modules.Workers.Features.PackageProxyPauses;
using Foundry.Modules.Workers.Features.DockerAvailability;
using Foundry.Modules.Workers.Features.Health;
using Foundry.Modules.Workers.Features.ImageBuild;
using Foundry.Modules.Workers.Features.Metrics;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Modules.Workers.Features.Publisher;
using Foundry.Modules.Workers.Features.Publisher.PackageProxyProbe;
using Foundry.Modules.Workers.Features.Publishing;
using Foundry.Modules.Workers.Features.Rebasing;
using Foundry.Modules.Workers.Features.Restores;
using Foundry.Modules.Workers.Features.Reviews;
using Foundry.Modules.Workers.Features.Roles;
using Foundry.Modules.Workers.Features.Roles.Models;
using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Workers.Features.Postmortems;
using Foundry.Modules.Workers.Features.Retrospectives;
using Foundry.Modules.Workers.Features.Vetting;
using Foundry.Modules.Workers.Features.Runs;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.Modules.Workers.Infrastructure;
using Foundry.Shared.Infrastructure;
using Foundry.Shared.Infrastructure.Docker;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Foundry.Modules.Workers;

public static class WorkersModule
{
    // This period is process-global — all health-check publishers ride this cadence.
    private const int HealthCheckPublisherPeriodSeconds = 15;
    private const int ModelsApiTimeoutSeconds = 30;
    private const int ModelsApiMaxResponseBytes = 4 * 1024 * 1024;

    public static IServiceCollection AddWorkersModule(this IServiceCollection services)
    {
        services.AddScoped<IWorkerRunQueries, WorkerRunQueries>();
        services.AddScoped<IRunCommitQueries, RunCommitQueries>();
        services.AddScoped<IPendingPostmortemQueries, PendingPostmortemQueries>();
        services.AddScoped<IWorkerMetricsQueries, WorkerMetricsQueries>();
        services.AddScoped<IIssueRunFactQueries, IssueRunFactQueries>();
        services.AddScoped<IRunSourceTokenQueries, RunSourceTokenQueries>();
        services.AddScoped<IDispatchPauseQueries, DispatchPauseQueries>();
        services.AddHostedService<DispatchPauseSeeder>();
        services.AddCommandHandler<PauseDispatch.Command, GlobalSettingsSummary, PauseDispatch.Handler>();
        services.AddCommandHandler<ResumeDispatch.Command, GlobalSettingsSummary, ResumeDispatch.Handler>();
        services.AddScoped<IWorkerLogStream, WorkerLogStream>();
        services.AddCommandHandler<RequestRunCancellation.Command, RequestRunCancellation.Response, RequestRunCancellation.Handler>();
        services.AddCommandHandler<RequestPublishRetry.Command, RequestPublishRetry.Response, RequestPublishRetry.Handler>();
        services.AddCommandHandler<RequestFalsePositiveConfirmation.Command, RequestFalsePositiveConfirmation.Response, RequestFalsePositiveConfirmation.Handler>();
        services.AddCommandHandler<RequestRunDiscard.Command, RequestRunDiscard.Response, RequestRunDiscard.Handler>();
        services.AddSingleton<AgentActivityStore>();
        services.AddSingleton<IAgentActivityQueries>(sp => sp.GetRequiredService<AgentActivityStore>());

        services.AddSharedDockerInfrastructure();

        services.AddSingleton<DockerAvailabilityState>();
        services.AddSingleton<IDockerAvailabilityState>(sp => sp.GetRequiredService<DockerAvailabilityState>());
        services.AddSingleton<IDockerAvailabilityStateMutator>(sp => sp.GetRequiredService<DockerAvailabilityState>());

        services.AddHealthChecks()
            .AddCheck<DockerDaemonHealthCheck>(DockerDaemonHealthCheck.CheckName, tags: ["ready"]);
        services.AddSingleton<IHealthCheckPublisher, DockerAvailabilityHealthCheckPublisher>();
        services.Configure<HealthCheckPublisherOptions>(options =>
            options.Period = TimeSpan.FromSeconds(HealthCheckPublisherPeriodSeconds));
        services.AddIntegrationEventHandler<DockerAvailabilityChanged, DockerAvailabilityChangedBroadcastHandler>();
        services.AddSingleton<IWorkerOrchestrator, DockerWorkerOrchestrator>();
        services.AddSingleton<DockerPublisher>();
        services.AddSingleton<IPublisher>(sp => sp.GetRequiredService<DockerPublisher>());
        services.AddSingleton<IPackageProxyProbe>(sp => sp.GetRequiredService<DockerPublisher>());
        services.AddSingleton<IDependencyScanner, DockerDependencyScanner>();
        services.AddSingleton<IFoundryHostSystem, FoundryHostSystem>();
        services.AddSingleton<IWorkerHostEntryResolver, WorkerHostEntryResolver>();
        services.AddSingleton<IContainerOutputParser, ContainerOutputParser>();
        services.AddWorkerVerdicts();
        services.AddSingleton<IProbeOutcomeClassifier, ProbeOutcomeClassifier>();
        services.AddSingleton<IWorkerImageRebuildQueue, WorkerImageRebuildQueue>();
        services.AddSingleton<IWorkerRoleCatalogStore, WorkerRoleCatalogStore>();
        services.AddSingleton<FoundryImageSweep>();
        services.AddSingleton<IWorkerImageToolchainProbe, DockerWorkerImageToolchainProbe>();
        services.AddSingleton<WorkerImageToolchainRecorder>();
        services.AddSingleton<IWorkerImageToolchainRecorder>(sp => sp.GetRequiredService<WorkerImageToolchainRecorder>());
        services.AddHttpClient<IClaudeModelsApi, AnthropicModelsClient>(client =>
        {
            client.BaseAddress = AnthropicModelsClient.BaseAddress;
            client.Timeout = TimeSpan.FromSeconds(ModelsApiTimeoutSeconds);
            client.MaxResponseContentBufferSize = ModelsApiMaxResponseBytes;
        });
        services.AddSingleton<IClaudeModelCatalog, ClaudeModelCatalog>();
        services.AddCommandHandler<UpdateWorkerRoleModel.Command, WorkerRoleModelResponse, UpdateWorkerRoleModel.Handler>();
        services.AddCommandHandler<UpdateImplementDemandModel.Command, ImplementDemandModel, UpdateImplementDemandModel.Handler>();

        services.AddIntegrationEventHandler<IssueClaimed, IssueClaimedHandler>();
        services.AddIntegrationEventHandler<ClaimSkipped, ClaimSkippedHandler>();
        services.AddIntegrationEventHandler<PostmortemSlotGranted, PostmortemSlotGrantedHandler>();
        services.AddIntegrationEventHandler<PostmortemRequested, PostmortemRequestedHandler>();
        services.AddIntegrationEventHandler<RetrospectiveRequested, RetrospectiveRequestedHandler>();
        services.AddIntegrationEventHandler<SuggestionVettingRequested, SuggestionVettingRequestedHandler>();
        services.AddIntegrationEventHandler<IssueClosedWithUnpublishedRun, IssueClosedWithUnpublishedRunHandler>();
        services.AddIntegrationEventHandler<AllowRevertedFilesRequested, AllowRevertedFilesRequestedHandler>();
        services.AddIntegrationEventHandler<IssueFinished, IssueFinishedScreenshotsHandler>();
        services.AddIntegrationEventHandler<MonitoredRepositoryRemoved, MonitoredRepositoryRemovedHandler>();
        services.AddIntegrationEventHandler<ReviewRunCompleted, ReviewCommentPoster>();
        services.AddIntegrationEventHandler<WorkerImageSettingsChanged, WorkerImageSettingsChangedHandler>();
        services.AddIntegrationEventHandler<DispatchPaused, DispatchPausedBroadcastHandler>();
        services.AddIntegrationEventHandler<DispatchResumed, DispatchResumedBroadcastHandler>();
        services.AddIntegrationEventHandler<UsageLimitReached, UsageLimitReachedHandler>();
        services.AddIntegrationEventHandler<ImageBuildStarted, ImageBuildStartedBroadcastHandler>();
        services.AddIntegrationEventHandler<ImageBuildCompleted, ImageBuildCompletedBroadcastHandler>();
        services.AddIntegrationEventHandler<ImageBuildFailed, ImageBuildFailedBroadcastHandler>();
        services.AddIntegrationEventHandler<ScheduledImageBuildFailed, ScheduledImageBuildFailedBroadcastHandler>();
        services.AddDomainEventHandler<WorkerActivityObserved, WorkerActivityObservedHandler>();
        services.AddDomainEventHandler<Domain.Events.WorkerRunFailed, WorkerRunFailedBridgeHandler>();
        services.AddDomainEventHandler<Domain.Events.WorkerRunStarted, AgentActivityRunTransitionHandler>();
        services.AddDomainEventHandler<Domain.Events.WorkerRunCompleted, AgentActivityRunTransitionHandler>();
        services.AddDomainEventHandler<Domain.Events.WorkerRunFailed, AgentActivityRunTransitionHandler>();

        services.AddSingleton(TimeProvider.System);
        services.AddScoped<WorkerOutcomeResolver>();
        services.AddScoped<WorkerOutcomeApplier>();
        services.AddScoped<WorkerRunMonitor>();
        services.AddScoped<WorkerRunStart>();
        services.AddScoped<RunEvidenceReader>();
        services.AddSingleton<WorkerRunStartSignal>();
        services.AddSingleton<StartingRunOwnership>();
        services.AddSingleton<AgentActivityReconcileSignal>();
        services.AddScoped<WorkerRunPublisher>();
        services.AddScoped<HostProber>();
        services.AddScoped<PackageProxyProber>();
        services.AddScoped<BranchRebase>();
        services.AddSingleton<BranchRebaser>();
        services.AddSingleton<IBranchRebaser>(sp => sp.GetRequiredService<BranchRebaser>());
        services.AddScoped<RevertedFileRestore>();
        services.AddSingleton<RevertedFileRestorer>();
        services.AddScoped<IRevertedFileRestorer, RevertedFileRestoreRequests>();
        services.AddScoped<IRevertedFileRestoreQueries, RevertedFileRestoreQueries>();
        services.AddSingleton<IChecksContainer, DockerChecksContainer>();
        services.AddScoped<ChecksRunExecution>();
        services.AddSingleton<ChecksRunDispatcher>();
        services.AddScoped<IChecksRunner, ChecksRunRequests>();
        services.AddScoped<IChecksRunQueries, ChecksRunQueries>();
        services.AddScoped<IChecksRunWaitQueries, ChecksRunWaitQueries>();
        services.AddHostedService<WorkerDispatchService>();
        services.AddHostedService<RunPublishingService>();
        services.AddHostedService<AgentActivityFollowerService>();
        services.AddHostedService<WorkerImageRebuildService>();
        services.AddHostedService<FoundryImageSweepService>();
        services.AddHostedService<WorkerImageRebuildScheduler>();
        services.AddHostedService(sp => sp.GetRequiredService<WorkerImageToolchainRecorder>());
        services.AddHostedService<StaleStartingRunService>();
        services.AddHostedService<WorkerRunStarter>();
        services.AddHostedService<StaleReservationService>();
        services.AddHostedService<RunTranscriptRetentionService>();
        services.AddHostedService<ContainerOutputRetentionService>();
        services.AddHostedService<DispatchPauseIntervalRetentionService>();
        services.AddHostedService<HostSessionHeartbeatService>();
        services.AddHostedService<HostProbeService>();
        services.AddHostedService<PackageProxyProbeService>();
        services.AddHostedService(sp => sp.GetRequiredService<BranchRebaser>());
        services.AddHostedService(sp => sp.GetRequiredService<RevertedFileRestorer>());
        services.AddHostedService(sp => sp.GetRequiredService<ChecksRunDispatcher>());

        return services;
    }

    public static IEndpointRouteBuilder MapWorkersEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapWorkerEndpoints();
        app.MapSystemEndpoints();
        app.MapWorkerRoleEndpoints();
        return app;
    }

    /// <summary>Maps the dispatch pause and resume routes into the <c>/api/settings</c> group they answer on.</summary>
    public static RouteGroupBuilder MapDispatchPauseEndpoints(this RouteGroupBuilder settingsGroup)
    {
        PauseDispatch.Endpoint.Map(settingsGroup);
        ResumeDispatch.Endpoint.Map(settingsGroup);
        return settingsGroup;
    }
}
