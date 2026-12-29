using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace Foundry.Modules.Workers.Features.DockerAvailability;

/// <param name="AccountTokenMessage">
/// The account-token banner copy, built by the server; <see langword="null"/> when no account has an
/// invalid token.
/// </param>
/// <param name="ExpiringTokenAccountCount">Valid accounts whose token expires within the warning window.</param>
/// <param name="ExpiredTokenAccountCount">Valid accounts whose token's expiry has passed.</param>
/// <param name="AccountTokenExpiryMessage">
/// The account-token-expiry banner copy, built by the server; <see langword="null"/> when no Valid account's
/// token is expiring soon or expired.
/// </param>
/// <param name="DatabaseBackupMessage">
/// The database backup banner copy, built by the server; <see langword="null"/> when the last backup did not fail
/// and backups are not on the database's own disk.
/// </param>
/// <param name="DeadLetterCount">Undelivered internal events at the time of the request; 0 when none.</param>
/// <param name="DeadLetterMessage">
/// The undelivered-events banner copy, built by the server; <see langword="null"/> when no dead letter exists.
/// </param>
internal sealed record SystemStatus(
    bool DockerAvailable,
    int InvalidTokenAccountCount,
    string? AccountTokenMessage,
    int ExpiringTokenAccountCount,
    int ExpiredTokenAccountCount,
    string? AccountTokenExpiryMessage,
    string? DatabaseBackupMessage,
    int DeadLetterCount,
    string? DeadLetterMessage);

internal static class GetSystemStatus
{
    internal static class Endpoint
    {
        public static void Map(RouteGroupBuilder group)
        {
            group.MapGet("/status", static async (
                    IDockerAvailabilityState state,
                    IAccountTokenHealthQueries accountTokenHealth,
                    IDatabaseBackupStatus databaseBackup,
                    IOutboxDeadLetterQueries deadLetters,
                    TimeProvider timeProvider,
                    CancellationToken cancellationToken) =>
                {
                    int invalidTokenAccounts = await accountTokenHealth.CountInvalidAsync(cancellationToken);
                    AccountTokenExpiryCounts expiry =
                        await accountTokenHealth.CountExpiryAsync(timeProvider.GetUtcNow(), cancellationToken);
                    IReadOnlyList<OutboxDeadLetterCount> deadLetterCounts =
                        await deadLetters.GetDeadLetterCountsAsync(cancellationToken);

                    return TypedResults.Ok(new SystemStatus(
                        state.IsAvailable,
                        invalidTokenAccounts,
                        invalidTokenAccounts > 0 ? AccountTokenNotification.Message(invalidTokenAccounts) : null,
                        expiry.ExpiringSoon,
                        expiry.Expired,
                        expiry.Any ? AccountTokenExpiryNotification.Message(expiry.ExpiringSoon, expiry.Expired) : null,
                        databaseBackup.Message,
                        deadLetterCounts.Sum(c => c.Count),
                        OutboxDeadLetterNotification.Message(deadLetterCounts)));
                })
                .WithName("GetSystemStatus")
                .WithSummary("Returns system availability state: whether the Docker daemon is reachable and how many accounts have an invalid, expiring or expired token, the database backup banner, and the undelivered internal events")
                .Produces<SystemStatus>();
        }
    }
}
