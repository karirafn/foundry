using Foundry.Modules.Improvement.Domain.Audits;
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
/// is on. <see cref="LastAudit"/> is the latest audit by start, <see langword="null"/> before the first.
/// </summary>
internal sealed record RetrospectiveScheduleResponse(
    DateTimeOffset? LastAuditAt,
    bool Running,
    DateTimeOffset? NextDueAt,
    int IssuesFinishedSince,
    bool WaitingForQuietQueue,
    LastAuditResponse? LastAudit);

/// <summary>
/// An audit's run and outcome. <see cref="Result"/> is <c>running</c>, <c>completed</c> or <c>failed</c>;
/// <see cref="Counts"/> is set only once it completed.
/// </summary>
internal sealed record LastAuditResponse(
    Guid? WorkerRunId,
    DateTimeOffset StartedAt,
    DateTimeOffset? EndedAt,
    string Result,
    string? FailureCategory,
    AuditCountsResponse? Counts)
{
    public static LastAuditResponse From(Audit audit) => new(
        audit.WorkerRunId,
        audit.StartedAt,
        audit.EndedAt,
        audit.Result is { } result ? AuditResultTokens.Table.ToToken(result) : "running",
        audit.FailureCategory,
        audit.Counts is { } counts
            ? new AuditCountsResponse(counts.New, counts.Resighted, counts.Withdrawn, counts.Reverts, counts.Dropped)
            : null);
}

internal sealed record AuditCountsResponse(int New, int Resighted, int Withdrawn, int Reverts, int Dropped);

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
                Audit? lastAudit = await dbContext.LatestAuditAsync(cancellationToken);
                DateTimeOffset? lastAuditAt = lastAudit?.StartedAt;
                int finishedSince = await issueMetricsQueries.CountFinishedIssuesAsync(lastAuditAt, cancellationToken);
                bool waiting = !running
                    && RetrospectiveScheduleRules.IsDue(lastAuditAt, finishedSince, timeProvider.GetUtcNow())
                    && await settingsQueries.GetSelfImprovementEnabledAsync(cancellationToken);

                return TypedResults.Ok(new RetrospectiveScheduleResponse(
                    lastAuditAt,
                    running,
                    RetrospectiveScheduleRules.NextDueAt(lastAuditAt),
                    finishedSince,
                    waiting,
                    lastAudit is null ? null : LastAuditResponse.From(lastAudit)));
            })
            .WithTags("Retrospective")
            .WithName("GetRetrospectiveSchedule")
            .WithSummary("Returns the last audit's start and outcome, whether one runs, when the next is due, the issues finished since, and whether a due audit waits for a quiet queue")
            .Produces<RetrospectiveScheduleResponse>(StatusCodes.Status200OK);
    }
}
