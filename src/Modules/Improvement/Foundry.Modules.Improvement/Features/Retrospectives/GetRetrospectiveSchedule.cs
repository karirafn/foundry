using Foundry.Modules.Improvement.Domain.Schedule;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

/// <summary>
/// The scheduled retrospective's state. <see cref="NextDueAt"/> is when the age check next passes, <see langword="null"/>
/// before the first audit; <see cref="WaitingForQuietQueue"/> holds while an audit is due, none runs and Self-improvement
/// is on.
/// </summary>
internal sealed record RetrospectiveScheduleResponse(
    DateTimeOffset? LastAuditAt,
    bool Running,
    DateTimeOffset? NextDueAt,
    int IssuesFinishedSince,
    bool WaitingForQuietQueue);

internal static class GetRetrospectiveSchedule
{
    public static void Map(IEndpointRouteBuilder routes)
    {
        routes.MapGet("/api/retrospective/schedule", static async Task<Ok<RetrospectiveScheduleResponse>> (
                DbContext dbContext,
                IIssueMetricsQueries issueMetricsQueries,
                IGlobalSettingsQueries settingsQueries,
                TimeProvider timeProvider,
                CancellationToken cancellationToken) =>
            {
                bool running = await dbContext.IsAuditRunningAsync(cancellationToken);
                DateTimeOffset? lastAuditAt = await dbContext.LatestStartedAtAsync(cancellationToken);
                int finishedSince = await issueMetricsQueries.CountFinishedIssuesAsync(lastAuditAt, cancellationToken);
                bool waiting = !running
                    && RetrospectiveScheduleRules.IsDue(lastAuditAt, finishedSince, timeProvider.GetUtcNow())
                    && await settingsQueries.GetSelfImprovementEnabledAsync(cancellationToken);

                return TypedResults.Ok(new RetrospectiveScheduleResponse(
                    lastAuditAt,
                    running,
                    RetrospectiveScheduleRules.NextDueAt(lastAuditAt),
                    finishedSince,
                    waiting));
            })
            .WithTags("Retrospective")
            .WithName("GetRetrospectiveSchedule")
            .WithSummary("Returns the last audit's start, whether one runs, when the next is due, the issues finished since, and whether a due audit waits for a quiet queue")
            .Produces<RetrospectiveScheduleResponse>(StatusCodes.Status200OK);
    }
}
