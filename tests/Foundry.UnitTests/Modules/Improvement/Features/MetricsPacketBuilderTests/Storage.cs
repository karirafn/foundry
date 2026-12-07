using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Packet;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class Storage : MetricsPacketBuilderFixture
{
    [Fact]
    public async Task WhenBuilt_StoresThePacketWithItsAuditIdWindowAndEntries()
    {
        // Arrange
        Guid auditId = Guid.NewGuid();
        WorkerRunId run = WorkerRunId.New();
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Failures("implement", "timeout"), null, 4, [run], unknownCount: 1));
        Issues.Metrics.Add(new IssueMetric(IssueMetricIds.FlakyChecks, 1m, 1, [IssueId.New()], repositoryId));

        // Act
        MetricsPacket built = await BuildAsync(auditId);

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        MetricsPacket stored = await db.Set<MetricsPacket>().AsNoTracking().SingleAsync(p => p.Id == built.Id, Ct);
        stored.AuditId.ShouldBe(auditId);
        (stored.WindowFrom, stored.WindowTo).ShouldBe((Now.AddDays(-30), Now));
        stored.Entries.Select(Describe).ShouldBe(built.Entries.Select(Describe));
    }

    [Fact]
    public async Task WhenAPacketIsOlderThan180Days_TheSweepDeletesIt()
    {
        // Arrange
        await BuildAsync(now: Now.AddDays(-181));
        MetricsPacket recent = await BuildAsync(now: Now.AddDays(-179));

        // Act
        await RetentionService().TickForTest(Ct);

        // Assert
        await using FoundryDbContext db = CreateDbContext();
        List<MetricsPacketId> left = await db.Set<MetricsPacket>().Select(p => p.Id).ToListAsync(Ct);
        left.ShouldBe([recent.Id]);
    }

    private static string Describe(MetricEntry entry) =>
        $"{entry.Id}|{entry.Definition}|{entry.Family}|{entry.Value}|{entry.Denominator}|{entry.NoData}|{entry.UnknownCount}|{entry.IsNew}|"
        + $"{string.Join(',', entry.RunIds)}|{string.Join(',', entry.IssueIds)}|{entry.RepositoryId}|{string.Join(',', entry.Items)}";

    private PacketRetentionService RetentionService()
    {
        ServiceCollection services = new();
        services.AddScoped<DbContext>(_ => CreateDbContext());
        ServiceProvider provider = services.BuildServiceProvider();

        return new PacketRetentionService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new FrozenTime(Now),
            NullLogger<PacketRetentionService>.Instance);
    }

    private sealed class FrozenTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
