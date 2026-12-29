using Foundry.Modules.Credentials.Contracts;
using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.AwaitingInput;
using Foundry.Modules.Issues.Features.BranchDivergence;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Issues.Features.CredentialReactions;
using Foundry.Modules.Issues.Features.Dependencies;
using Foundry.Modules.Issues.Features.DispatchReactions;
using Foundry.Modules.Issues.Features.Metrics;
using Foundry.Modules.Issues.Features.ProviderReactions;
using Foundry.Modules.Issues.Features.RepositoryReactions;
using Foundry.Modules.Issues.Features.RevertedFiles;
using Foundry.Modules.Issues.Features.StateChanges;
using Foundry.Modules.Issues.Features.Timeline;
using Foundry.Modules.Issues.Features.TransientRetry;
using Foundry.Modules.Issues.Features.WorkerReactions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;

using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Foundry.Modules.Issues;

public static class IssuesModule
{
    public static IServiceCollection AddIssuesModule(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IIssueQueries, IssueQueries>();
        services.AddScoped<IIssuePollQueries, IssuePollQueries>();
        services.AddScoped<IFinishedIssueQueries, FinishedIssueQueries>();
        services.AddScoped<IIssueIdQueries, IssueIdQueries>();
        services.AddScoped<IssueStepTransitionQueries>();
        services.AddScoped<IssueTimelineQueries>();
        services.AddScoped<ITriageFailedIssueQueries, TriageFailedIssueQueries>();
        services.AddScoped<IIssueMetricsQueries, IssueMetricsQueries>();
        services.AddScoped<ISpecWatchedIssueQueries, SpecWatchedIssueQueries>();
        services.AddScoped<IReviewCycleQueries, ReviewCycleQueries>();
        services.AddScoped<IRepositoryRemovalBlockers, RepositoryRemovalBlockers>();
        services.AddScoped<InFlightWorkerCountQuery>();
        services.AddScoped<FreshBranchAdopter>();
        services.AddScoped<ClaimTimeRecheck>();
        services.AddScoped<DispatchCandidateSelector>();
        services.AddScoped<DispatchableRepositories>();
        services.AddScoped<IDispatchQueueQueries, DispatchQueueQueries>();
        services.AddScoped<IssueClaimer>();
        services.AddScoped<IAwaitingInputCommands, AwaitingInputCommands>();
        services.AddScoped<IssueDependencyApplier>();
        services.AddHostedService<TransientRetryService>();
        services.AddHostedService<BranchDivergedResumeService>();

        services.AddCommandHandler<RetryIssue.Command, IssueDetail, RetryIssue.Handler>();
        services.AddCommandHandler<RetryIssueFresh.Command, IssueDetail, RetryIssueFresh.Handler>();
        services.AddCommandHandler<RetryTriage.Command, IssueDetail, RetryTriage.Handler>();
        services.AddCommandHandler<RetryReview.Command, IssueDetail, RetryReview.Handler>();
        services.AddCommandHandler<FixChecks.Command, IssueDetail, FixChecks.Handler>();
        services.AddCommandHandler<RunChecksAgain.Command, IssueDetail, RunChecksAgain.Handler>();
        services.AddCommandHandler<AllowRevertedFiles.Command, bool, AllowRevertedFiles.Handler, AllowRevertedFiles.Validator>();
        services.AddCommandHandler<SkipTriage.Command, IssueDetail, SkipTriage.Handler>();
        services.AddCommandHandler<ContinueWithoutAnswer.Command, IssueDetail, ContinueWithoutAnswer.Handler>();
        services.AddCommandHandler<RetryQuestionPost.Command, IssueDetail, RetryQuestionPost.Handler>();
        services.AddCommandHandler<Retriage.Command, IssueDetail, Retriage.Handler>();

        services.AddIntegrationEventHandler<IssueDetected, CreateIssueHandler>();
        services.AddIntegrationEventHandler<IssueDetailsChanged, UpdateIssueDetailsHandler>();
        services.AddIntegrationEventHandler<IssueDependenciesDetected, ProcessIssueDependenciesHandler>();
        services.AddIntegrationEventHandler<BlockerLinkFailed, BlockerLinkFailedHandler>();
        services.AddIntegrationEventHandler<WorkerCapacityAvailable, WorkerCapacityAvailableHandler>();
        services.AddIntegrationEventHandler<WorkerRunCompleted, WorkerRunCompletedHandler>();
        services.AddIntegrationEventHandler<WorkerRunFailed, WorkerRunFailedHandler>();
        services.AddIntegrationEventHandler<WorkerRunPublishRetryRequested, WorkerRunPublishRetryRequestedHandler>();
        services.AddIntegrationEventHandler<WorkerRunPublishBlocked, WorkerRunPublishBlockedHandler>();
        services.AddIntegrationEventHandler<WorkerRunFalsePositivesConfirmed, WorkerRunFalsePositivesConfirmedHandler>();
        services.AddIntegrationEventHandler<WorkerRunPublishPhaseChanged, WorkerRunPublishPhaseChangedHandler>();
        services.AddIntegrationEventHandler<TriageRunCompleted, TriageRunCompletedHandler>();
        services.AddIntegrationEventHandler<ReviewRunCompleted, ReviewRunCompletedHandler>();
        services.AddIntegrationEventHandler<ProviderIssueClosed, ProviderIssueClosedHandler>();
        services.AddIntegrationEventHandler<ProviderIssueUntracked, ProviderIssueUntrackedHandler>();
        services.AddIntegrationEventHandler<MonitoredRepositoryRemoved, MonitoredRepositoryRemovedHandler>();
        services.AddIntegrationEventHandler<ProviderPullRequestClosed, ProviderPullRequestClosedHandler>();
        services.AddIntegrationEventHandler<PullRequestMarkedReady, PullRequestMarkedReadyHandler>();
        services.AddIntegrationEventHandler<PullRequestChangesRequested, PullRequestChangesRequestedHandler>();
        services.AddIntegrationEventHandler<ProviderPullRequestHeadMoved, ProviderPullRequestHeadMovedHandler>();
        services.AddIntegrationEventHandler<ReviewPullRequestConflicted, ReviewPullRequestConflictedHandler>();
        services.AddIntegrationEventHandler<ProviderPullRequestChecksPassed, ProviderPullRequestChecksPassedHandler>();
        services.AddIntegrationEventHandler<ChecksVerdictResolved, ChecksVerdictResolvedHandler>();
        services.AddIntegrationEventHandler<ChecksRetried, ChecksRetriedHandler>();
        services.AddIntegrationEventHandler<ChecksInfrastructureRetried, ChecksInfrastructureRetriedHandler>();
        services.AddIntegrationEventHandler<ChecksRetriedBeforeFix, ChecksRetriedBeforeFixHandler>();
        services.AddIntegrationEventHandler<ChecksRetryRestarted, ChecksRetryRestartedHandler>();
        services.AddIntegrationEventHandler<RebaseResolved, RebaseResolvedHandler>();
        services.AddIntegrationEventHandler<MarkReadyResolved, MarkReadyResolvedHandler>();
        services.AddIntegrationEventHandler<MergeResolved, MergeResolvedHandler>();
        services.AddIntegrationEventHandler<MergeQueueChanged, MergeQueueChangedHandler>();
        services.AddIntegrationEventHandler<ReviewConflictQueueChanged, ReviewConflictQueueChangedHandler>();
        services.AddIntegrationEventHandler<PostmortemStatusChanged, PostmortemStatusChangedHandler>();
        services.AddIntegrationEventHandler<AwaitingInputArrived, AwaitingInputArrivedHandler>();
        services.AddIntegrationEventHandler<TriageFailedIssueEdited, TriageFailedIssueEditedHandler>();
        services.AddIntegrationEventHandler<IssueSpecRewritten, IssueSpecRewrittenHandler>();
        services.AddIntegrationEventHandler<DispatchResumed, DispatchResumedHandler>();
        services.AddIntegrationEventHandler<CredentialsValidated, CredentialsValidatedHandler>();
        services.AddIntegrationEventHandler<CreditsRestored, CreditsRestoredHandler>();

        services.AddScoped<IssueStateChangedHandler>();
        AddIssueStateChangedHandler<IssueQueued>(services);
        AddIssueStateChangedHandler<IssueBlocked>(services);
        AddIssueStateChangedHandler<IssueTriageBlocked>(services);
        AddIssueStateChangedHandler<IssueRevisionBlocked>(services);
        AddIssueStateChangedHandler<IssueContinuationBlocked>(services);
        AddIssueStateChangedHandler<IssueCompleted>(services);
        AddIssueStateChangedHandler<IssueFailed>(services);
        AddIssueStateChangedHandler<IssueInReview>(services);
        AddIssueStateChangedHandler<IssueUnchanged>(services);
        AddIssueStateChangedHandler<IssueRevisionQueued>(services);
        AddIssueStateChangedHandler<IssueRevisionFailed>(services);
        AddIssueStateChangedHandler<IssueInProgress>(services);
        AddIssueStateChangedHandler<IssueRevisionInProgress>(services);
        AddIssueStateChangedHandler<IssueContinuableFailed>(services);
        AddIssueStateChangedHandler<IssueContinuationQueued>(services);
        AddIssueStateChangedHandler<IssueChecksPending>(services);
        services.AddScoped<IDomainEventHandler<IssueChecksPending>, IssueChecksPendingNudgeBridge>();
        AddIssueStateChangedHandler<IssueRebasePending>(services);
        AddIssueStateChangedHandler<IssueMergePending>(services);
        AddIssueStateChangedHandler<IssueMarkReadyPending>(services);
        AddIssueStateChangedHandler<IssueAwaitingInput>(services);
        AddIssueStateChangedHandler<IssueTriageQueued>(services);
        AddIssueStateChangedHandler<IssueTriageInProgress>(services);
        AddIssueStateChangedHandler<IssueTriageFailed>(services);
        AddIssueStateChangedHandler<IssueReviewQueued>(services);
        AddIssueStateChangedHandler<IssueReviewInProgress>(services);
        AddIssueStateChangedHandler<IssueReviewFailed>(services);
        AddIssueStateChangedHandler<IssuePublishFailed>(services);
        AddIssueStateChangedHandler<IssuePublishBlocked>(services);
        AddIssueStateChangedHandler<IssueBranchDiverged>(services);
        services.AddScoped<IDomainEventHandler<IssueAwaitingInput>, IssueAwaitingInputNudgeBridge>();
        services.AddScoped<IDomainEventHandler<IssueRebasePending>, IssueRebasePendingNudgeBridge>();
        services.AddScoped<IDomainEventHandler<IssueMergePending>, IssueMergePendingNudgeBridge>();
        services.AddScoped<IDomainEventHandler<IssueMarkReadyPending>, IssueMarkReadyPendingNudgeBridge>();
        services.AddScoped<IDomainEventHandler<IssueInReview>, IssueReviewNudgeBridge>();
        services.AddScoped<IDomainEventHandler<IssueTriageQueued>, IssueTriageQueuedNudgeBridge>();
        services.AddScoped<IDomainEventHandler<TriageBlockersNamed>, TriageBlockersFoundBridge>();
        services.AddScoped<IDomainEventHandler<TriageDetailsDecided>, TriageDecisionsRecordedBridge>();
        services.AddScoped<IDomainEventHandler<IssueClosedWithUnpublishedRun>, IssueClosedWithUnpublishedRunBridge>();

        return services;
    }

    private static void AddIssueStateChangedHandler<TEvent>(IServiceCollection services)
        where TEvent : IDomainEvent, IIssueStateChanged
    {
        services.AddScoped<IDomainEventHandler<TEvent>>(sp =>
            new IssueStateChangedAdapter<TEvent>(sp.GetRequiredService<IssueStateChangedHandler>()));
    }

    public static IEndpointRouteBuilder MapIssuesEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapIssueEndpoints();
        return app;
    }
}
