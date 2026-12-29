using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace Foundry.WebApi.DeadLetters;

/// <summary>
/// Acts on every dead letter at once. The outbox belongs to no module, so these endpoints live in the host. Neither
/// opts out of the operator-session fallback policy.
/// </summary>
internal static class DeadLetterEndpoints
{
    public static IEndpointRouteBuilder MapDeadLetterEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/system/dead-letters/replay", static async Task<Ok<int>> (
                IOutboxDeadLetterCommands commands,
                IOutboxDeadLetterQueries queries,
                ISystemNotificationBroadcaster broadcaster,
                ILoggerFactory loggerFactory,
                CancellationToken cancellationToken) =>
            {
                int replayed = await commands.ReplayAsync(cancellationToken);
                await BroadcastIfChangedAsync(replayed, queries, broadcaster, loggerFactory, cancellationToken);
                return TypedResults.Ok(replayed);
            })
            .WithName("ReplayDeadLetters")
            .WithTags("System")
            .WithSummary("Makes every undelivered internal event due again, so the outbox relay delivers it on its next tick, and returns how many");

        app.MapDelete("/api/system/dead-letters", static async Task<Ok<int>> (
                IOutboxDeadLetterCommands commands,
                IOutboxDeadLetterQueries queries,
                ISystemNotificationBroadcaster broadcaster,
                ILoggerFactory loggerFactory,
                CancellationToken cancellationToken) =>
            {
                int discarded = await commands.DiscardAsync(cancellationToken);
                await BroadcastIfChangedAsync(discarded, queries, broadcaster, loggerFactory, cancellationToken);
                return TypedResults.Ok(discarded);
            })
            .WithName("DiscardDeadLetters")
            .WithTags("System")
            .WithSummary("Deletes every undelivered internal event, logging each without its payload, and returns how many");

        return app;
    }

    private static async Task BroadcastIfChangedAsync(
        int changed,
        IOutboxDeadLetterQueries queries,
        ISystemNotificationBroadcaster broadcaster,
        ILoggerFactory loggerFactory,
        CancellationToken cancellationToken)
    {
        if (changed == 0)
        {
            return;
        }

        try
        {
            IReadOnlyList<OutboxDeadLetterCount> counts = await queries.GetDeadLetterCountsAsync(cancellationToken);
            await broadcaster.SendAsync(OutboxDeadLetterNotification.Notification(counts), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The rows are already changed, so the request succeeded; other open dashboards catch up on their next load.
            loggerFactory.CreateLogger(typeof(DeadLetterEndpoints)).LogWarning(ex, "Could not broadcast the dead-letter banner.");
        }
    }
}
