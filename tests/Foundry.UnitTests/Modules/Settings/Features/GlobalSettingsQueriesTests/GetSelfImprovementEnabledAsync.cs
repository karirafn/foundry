using Foundry.Modules.Settings.Domain.Entities;
using Foundry.Modules.Settings.Features;
using Foundry.WebApi.Persistence;
using Foundry.Testing;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

using Foundry.UnitTests.Modules.Settings.Features;

namespace Foundry.UnitTests.Modules.Settings.Features.GlobalSettingsQueriesTests;

public sealed class GetSelfImprovementEnabledAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    public GetSelfImprovementEnabledAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    private FoundryDbContext CreateDbContext()
    {
        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;
        return new FoundryDbContext(options);
    }

    private async Task<bool> QueryAsync()
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        GlobalSettingsQueries sut = new(dbContext, new StubWebhookIngressProbe(), new NullDispatchPauseQueries(), MonitoredRepositoryChecks.Over(dbContext));
        return await sut.GetSelfImprovementEnabledAsync(TestContext.Current.CancellationToken);
    }

    private async Task SeedAsync(GlobalSettings settings)
    {
        await using FoundryDbContext seedDb = CreateDbContext();
        seedDb.Set<GlobalSettings>().Add(settings);
        await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenSwitchIsAtItsDefault_ReturnsTrue()
    {
        // Arrange
        await SeedAsync(GlobalSettings.Create());

        // Act
        bool result = await QueryAsync();

        // Assert
        result.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenSwitchIsTurnedOff_ReturnsFalse()
    {
        // Arrange
        GlobalSettings settings = GlobalSettings.Create();
        settings.UpdateSelfImprovement(false);
        await SeedAsync(settings);

        // Act
        bool result = await QueryAsync();

        // Assert
        result.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenNoSettingsExist_ReturnsTrue()
    {
        // Act
        bool result = await QueryAsync();

        // Assert
        result.ShouldBeTrue();
    }
}
