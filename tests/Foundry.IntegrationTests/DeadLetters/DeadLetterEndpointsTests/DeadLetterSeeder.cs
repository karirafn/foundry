using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Foundry.IntegrationTests.DeadLetters.DeadLetterEndpointsTests;

internal static class DeadLetterSeeder
{
    private static readonly OutboxOptions Options = new();

    /// <summary>Writes an outbox row that failed every attempt, as the relay leaves one.</summary>
    public static async Task<Guid> SeedDeadLetterAsync(FoundryWebAppFactory factory, string name, CancellationToken cancellationToken)
    {
        OutboxMessage message = OutboxMessage.Create(new DeadLetterEndpointProbeEvent(name), DateTimeOffset.UtcNow);
        for (int attempt = 0; attempt < Options.MaxAttempts; attempt++)
        {
            message.RecordFailure("InvalidOperationException: the handler failed.", DateTimeOffset.UtcNow, Options);
        }

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        dbContext.Set<OutboxMessage>().Add(message);
        await dbContext.SaveChangesAsync(cancellationToken);
        return message.Id;
    }

    public static async Task<OutboxMessage?> FindAsync(FoundryWebAppFactory factory, Guid id, CancellationToken cancellationToken)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        return await dbContext.Set<OutboxMessage>().AsNoTracking().SingleOrDefaultAsync(m => m.Id == id, cancellationToken);
    }
}

internal sealed record DeadLetterEndpointProbeEvent(string Name) : IIntegrationEvent;
