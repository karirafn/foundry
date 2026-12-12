using Foundry.Modules.Workers.Domain.Entities;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class FirstRun : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task WithNoRunTheFirstRunIsUnknown()
    {
        // Act
        DateTimeOffset? first = await Sut.GetFirstRunCreatedAtAsync(Ct);

        // Assert
        first.ShouldBeNull();
    }

    [Fact]
    public async Task TheFirstRunIsTheEarliestCreatedAtOfAnyRun()
    {
        // Arrange
        WorkerRun older = Starting();
        WorkerRun newer = Active();
        await SeedInFlightAsync(newer);
        await SeedInFlightAsync(older);
        Db.Attach(older);
        Db.Entry(older).Property(nameof(WorkerRun.CreatedAt)).CurrentValue = T0.AddDays(-3);
        await Db.SaveChangesAsync(Ct);
        Db.ChangeTracker.Clear();

        // Act
        DateTimeOffset? first = await Sut.GetFirstRunCreatedAtAsync(Ct);

        // Assert
        first.ShouldBe(T0.AddDays(-3));
    }
}
