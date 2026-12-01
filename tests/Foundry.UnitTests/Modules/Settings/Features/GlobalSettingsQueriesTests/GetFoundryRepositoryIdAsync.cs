using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Domain.Entities;
using Foundry.Modules.Settings.Features;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Settings.Features.GlobalSettingsQueriesTests;

public sealed class GetFoundryRepositoryIdAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    public GetFoundryRepositoryIdAsync()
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

    private async Task<FoundryRepositorySetting> QueryAsync()
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        GlobalSettingsQueries sut = new(
            dbContext,
            new StubWebhookIngressProbe(),
            new NullDispatchPauseQueries(),
            MonitoredRepositoryChecks.Over(dbContext));
        return await sut.GetFoundryRepositoryIdAsync(TestContext.Current.CancellationToken);
    }

    private async Task<MonitoredRepository> SeedRepositoryAsync(bool removed = false)
    {
        await using FoundryDbContext seedDb = CreateDbContext();
        MonitoredRepository repository = new MonitoredRepositoryBuilder().Build();
        if (removed)
        {
            repository.Remove(DateTimeOffset.UtcNow);
        }

        seedDb.Set<MonitoredRepository>().Add(repository);
        await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
        return repository;
    }

    private async Task SeedSettingsAsync(Guid? foundryRepositoryId)
    {
        await using FoundryDbContext seedDb = CreateDbContext();
        GlobalSettings settings = GlobalSettings.Create();
        settings.UpdateFoundryRepository(foundryRepositoryId);
        seedDb.Set<GlobalSettings>().Add(settings);
        await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenNoSettingsExist_ReturnsUnset()
    {
        // Act
        FoundryRepositorySetting result = await QueryAsync();

        // Assert
        result.ShouldBeOfType<FoundryRepositorySetting.Unset>();
    }

    [Fact]
    public async Task WhenNotSet_ReturnsUnset()
    {
        // Arrange
        await SeedSettingsAsync(foundryRepositoryId: null);

        // Act
        FoundryRepositorySetting result = await QueryAsync();

        // Assert
        result.ShouldBeOfType<FoundryRepositorySetting.Unset>();
    }

    [Fact]
    public async Task WhenSetToAMonitoredRepository_ReturnsItsId()
    {
        // Arrange
        MonitoredRepository repository = await SeedRepositoryAsync();
        await SeedSettingsAsync(repository.Id.Value);

        // Act
        FoundryRepositorySetting result = await QueryAsync();

        // Assert
        result.ShouldBe(new FoundryRepositorySetting.Monitored(repository.Id.Value));
    }

    [Fact]
    public async Task WhenTheRepositoryWasRemoved_ReturnsRepositoryRemoved()
    {
        // Arrange
        MonitoredRepository repository = await SeedRepositoryAsync(removed: true);
        await SeedSettingsAsync(repository.Id.Value);

        // Act
        FoundryRepositorySetting result = await QueryAsync();

        // Assert
        result.ShouldBe(new FoundryRepositorySetting.RepositoryRemoved(repository.Id.Value));
    }

    [Fact]
    public async Task WhenTheRepositoryNoLongerExists_ReturnsRepositoryRemoved()
    {
        // Arrange
        Guid missingRepositoryId = Guid.Parse("0b7e9a4c-51d2-4f3e-8c6a-9e2d1f7b5a40");
        await SeedSettingsAsync(missingRepositoryId);

        // Act
        FoundryRepositorySetting result = await QueryAsync();

        // Assert
        result.ShouldBe(new FoundryRepositorySetting.RepositoryRemoved(missingRepositoryId));
    }

    [Fact]
    public void RepositoryRemovedReason_IsTheStableCode()
    {
        // Assert
        FoundryRepositorySetting.RepositoryRemoved.Reason.ShouldBe("repository_removed");
    }
}
