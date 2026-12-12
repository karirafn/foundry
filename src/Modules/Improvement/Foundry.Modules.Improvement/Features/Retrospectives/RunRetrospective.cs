using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.Schedule;
using Foundry.Modules.Improvement.Features.Packet;
using Foundry.Modules.Improvement.Infrastructure.Configurations;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Http;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Foundry.Modules.Improvement.Features.Retrospectives;

/// <summary>
/// Opens an audit on the operator's request: builds and stores its Metrics Packet, fixes its input and requests its
/// retrospective, all in one transaction. Refused while Self-improvement is off or another audit is running.
/// </summary>
internal static class RunRetrospective
{
    internal sealed record Command : ICommand<Response>;

    internal sealed record Response(Guid AuditId);

    internal sealed class Handler(
        DbContext dbContext,
        IGlobalSettingsQueries settingsQueries,
        MetricsPacketBuilder packetBuilder,
        AuditInputBuilder inputBuilder,
        IIntegrationEventDispatcher integrationEventDispatcher,
        AuditUpdates updates,
        TimeProvider timeProvider) : ICommandHandler<Command, Response>
    {
        public async Task<Result<Response>> HandleAsync(Command command, CancellationToken cancellationToken)
        {
            await using IDbContextTransaction transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

            if (!await settingsQueries.GetSelfImprovementEnabledAsync(cancellationToken))
            {
                return Result<Response>.Fail(RetrospectiveErrors.SelfImprovementOff);
            }

            if (await dbContext.IsAuditRunningAsync(cancellationToken))
            {
                return Result<Response>.Fail(RetrospectiveErrors.AuditRunning);
            }

            DateTimeOffset? previousStartedAt = await dbContext.LatestStartedAtAsync(cancellationToken);

            DateTimeOffset now = timeProvider.GetUtcNow();
            AuditId auditId = AuditId.New();
            MetricsPacket packet = await packetBuilder.BuildAsync(auditId.Value, previousStartedAt, now, cancellationToken);
            AuditInput input = await inputBuilder.BuildAsync(now, cancellationToken);

            Audit audit = Audit.Open(auditId, packet.Id, input, now);
            dbContext.Set<Audit>().Add(audit);
            await integrationEventDispatcher.DispatchAsync([new RetrospectiveRequested(auditId.Value)], cancellationToken);

            // Any opened audit, scheduled or run now, ends the wait of a due one.
            RetrospectiveSchedule? schedule = await dbContext.Set<RetrospectiveSchedule>()
                .SingleOrDefaultAsync(s => s.Id == RetrospectiveSchedule.SingletonId, cancellationToken);
            schedule?.Reset();

            try
            {
                await dbContext.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
            catch (DbUpdateException ex) when (IsRunningAuditViolation(ex))
            {
                return Result<Response>.Fail(RetrospectiveErrors.AuditRunning);
            }

            await updates.BroadcastAsync(audit, cancellationToken);
            return new Response(auditId.Value);
        }

        // The module does not reference the SQLite provider, so the violation is read from the message, which names the
        // index's column ("UNIQUE constraint failed: audits.running") or the index.
        private static bool IsRunningAuditViolation(DbUpdateException ex) =>
            ex.InnerException?.Message is { } message
            && (message.Contains("audits.running", StringComparison.OrdinalIgnoreCase)
                || message.Contains(AuditConfiguration.RunningIndexName, StringComparison.OrdinalIgnoreCase));
    }

    internal static class Endpoint
    {
        public static void Map(IEndpointRouteBuilder routes)
        {
            routes.MapPost("/api/retrospective/run", static async (
                    ICommandHandler<Command, Response> handler,
                    CancellationToken cancellationToken) =>
                {
                    Result<Response> result = await handler.HandleAsync(new Command(), cancellationToken);

                    return result.Match<Results<Accepted<Response>, ProblemHttpResult>>(
                        response => TypedResults.Accepted((string?)null, response),
                        error => error.Code switch
                        {
                            RetrospectiveErrors.AuditRunningCode or RetrospectiveErrors.SelfImprovementOffCode =>
                                error.ToProblem(StatusCodes.Status409Conflict),
                            _ => TypedResults.Problem(
                                title: "An unexpected error occurred.",
                                statusCode: StatusCodes.Status500InternalServerError),
                        });
                })
                .WithTags("Retrospective")
                .WithName("RunRetrospective")
                .WithSummary("Opens an audit and requests its retrospective; 409 while one runs or Self-improvement is off")
                .Produces<Response>(StatusCodes.Status202Accepted)
                .ProducesProblem(StatusCodes.Status409Conflict)
                .ProducesProblem(StatusCodes.Status500InternalServerError);
        }
    }
}
