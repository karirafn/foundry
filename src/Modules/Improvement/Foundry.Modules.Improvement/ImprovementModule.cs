using Foundry.Modules.Improvement.Contracts;
using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Contracts.Queries;
using Foundry.Modules.Improvement.Features.Filing;
using Foundry.Modules.Improvement.Features.Measurements;
using Foundry.Modules.Improvement.Features.Intake;
using Foundry.Modules.Improvement.Features.Packet;
using Foundry.Modules.Improvement.Features.Postmortems;
using Foundry.Modules.Improvement.Features.Retrospectives;
using Foundry.Modules.Improvement.Features.Snapshots;
using Foundry.Modules.Improvement.Features.Statistics;
using Foundry.Modules.Improvement.Features.Suggestions;
using Foundry.Modules.Improvement.Features.Vetting;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared.Infrastructure;

using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Foundry.Modules.Improvement;

public static class ImprovementModule
{
    public static IServiceCollection AddImprovementModule(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<SuggestionSummaries>();
        services.AddScoped<SuggestionUpdates>();
        services.AddScoped<VerdictIntake>();
        services.AddScoped<MetricsPacketBuilder>();
        services.AddHostedService<PacketRetentionService>();
        services.AddScoped<MetricSnapshotFiller>();
        services.AddHostedService<MetricSnapshotService>();
        services.AddIntegrationEventHandler<IssueFinished, IssueFinishedHandler>();
        services.AddScoped<PostmortemRecords>();
        services.AddScoped<IPostmortemStatusQueries, PostmortemStatusQueries>();
        services.AddScoped<IPostmortemSuggestionQueries, PostmortemSuggestionQueries>();
        services.AddIntegrationEventHandler<PostmortemRunCompleted, PostmortemRunCompletedHandler>();
        services.AddIntegrationEventHandler<PostmortemRunClaimed, PostmortemRunClaimedHandler>();
        services.AddIntegrationEventHandler<PostmortemRunStarted, PostmortemRunStartedHandler>();
        services.AddIntegrationEventHandler<PostmortemRunFailed, PostmortemRunFailedHandler>();
        services.AddIntegrationEventHandler<PostmortemRequestDropped, PostmortemRequestDroppedHandler>();

        services.AddScoped<AuditInputBuilder>();
        services.AddScoped<AuditSnapshots>();
        services.AddScoped<AuditUpdates>();
        services.AddScoped<IRetrospectiveInputQueries, RetrospectiveInputQueries>();
        services.AddCommandHandler<RunRetrospective.Command, RunRetrospective.Response, RunRetrospective.Handler>();
        services.AddIntegrationEventHandler<RetrospectiveRunClaimed, RetrospectiveRunClaimedHandler>();
        services.AddIntegrationEventHandler<RetrospectiveRunStarted, RetrospectiveRunStartedHandler>();
        services.AddIntegrationEventHandler<RetrospectiveRunCompleted, RetrospectiveRunCompletedHandler>();
        services.AddIntegrationEventHandler<RetrospectiveRunFailed, RetrospectiveRunFailedHandler>();
        services.AddSingleton<RetrospectiveScheduler>();
        services.AddHostedService(provider => provider.GetRequiredService<RetrospectiveScheduler>());

        services.AddScoped<FilingTargetResolver>();
        services.AddQueryHandler<GetIssuePreview.Query, GetIssuePreview.Response, GetIssuePreview.Handler>();
        services.AddCommandHandler<FileSuggestionIssue.Command, FileSuggestionIssue.Response, FileSuggestionIssue.Handler>();
        services.AddIntegrationEventHandler<SuggestionIssueFiled, SuggestionIssueFiledHandler>();
        services.AddIntegrationEventHandler<SuggestionIssueFilingFailed, SuggestionIssueFilingFailedHandler>();
        services.AddIntegrationEventHandler<IssueFinished, FiledIssueFinishedHandler>();
        services.AddIntegrationEventHandler<ProviderIssueUntracked, FiledIssueUntrackedHandler>();

        services.AddScoped<SuggestionMeasurement>();
        services.AddHostedService<MeasurementScheduler>();

        services.AddCommandHandler<DismissSuggestion.Command, SuggestionSummary, DismissSuggestion.Handler>();

        services.AddScoped<IVettingInputQueries, VettingInputQueries>();
        services.AddIntegrationEventHandler<SuggestionVettingCompleted, SuggestionVettingCompletedHandler>();
        services.AddIntegrationEventHandler<SuggestionVettingFailed, SuggestionVettingFailedHandler>();
        services.AddCommandHandler<RetryVetting.Command, SuggestionSummary, RetryVetting.Handler>();
        services.AddHostedService<UnvettedSuggestionRouter>();

        return services;
    }

    public static IEndpointRouteBuilder MapImprovementEndpoints(this IEndpointRouteBuilder routes)
    {
        GetIssueDiagnosis.Map(routes);
        RunRetrospective.Endpoint.Map(routes);
        GetRetrospectiveSchedule.Map(routes);
        GetIssuePreview.Map(routes);
        FileSuggestionIssue.Map(routes);
        GetIssueFiling.Map(routes);
        ListSuggestions.Map(routes);
        GetSuggestion.Map(routes);
        DismissSuggestion.Map(routes);
        RetryVetting.Map(routes);
        GetMetricSeries.Map(routes);

        return routes;
    }
}
