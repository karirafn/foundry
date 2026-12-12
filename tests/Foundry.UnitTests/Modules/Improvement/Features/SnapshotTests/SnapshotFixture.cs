using Foundry.Modules.Improvement.Domain.Snapshots;
using Foundry.Modules.Improvement.Features.Packet;
using Foundry.Modules.Improvement.Features.Snapshots;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Foundry.UnitTests.Modules.Improvement.Features.SnapshotTests;

/// <summary>
/// Runs the snapshot service and filler over an in-memory database with the packet builder's source stubs, at a clock
/// each test moves.
/// </summary>
public abstract class SnapshotFixture : MetricsPacketBuilderFixture
{
    /// <summary>Wednesday 2026-12-02 10:00 UTC.</summary>
    protected static readonly DateTimeOffset Wednesday = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);

    /// <summary>Monday 2026-11-23 00:00 UTC, the start of the ISO week before <see cref="Wednesday"/>'s.</summary>
    protected static readonly DateTimeOffset LastWeek = new(2026, 11, 23, 0, 0, 0, TimeSpan.Zero);

    protected MovableTime Clock { get; } = new(Wednesday);

    private protected async Task<List<MetricSnapshot>> SnapshotsAsync()
    {
        await using FoundryDbContext db = CreateDbContext();
        return await db.Set<MetricSnapshot>().AsNoTracking().ToListAsync(Ct);
    }

    private protected async Task<List<MetricObservation>> ObservationsAsync()
    {
        await using FoundryDbContext db = CreateDbContext();
        return await db.Set<MetricObservation>().AsNoTracking().ToListAsync(Ct);
    }

    private protected MetricSnapshotService Service()
    {
        ServiceCollection services = new();
        services.AddScoped<DbContext>(_ => CreateDbContext());
        services.AddScoped<IWorkerMetricsQueries>(_ => Workers);
        services.AddScoped<IIssueMetricsQueries>(_ => Issues);
        services.AddScoped(provider => Builder((FoundryDbContext)provider.GetRequiredService<DbContext>()));
        services.AddScoped<MetricSnapshotFiller>();
        services.AddLogging();
        ServiceProvider provider = services.BuildServiceProvider();

        return new MetricSnapshotService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Clock,
            NullLogger<MetricSnapshotService>.Instance);
    }

    protected sealed class MovableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
