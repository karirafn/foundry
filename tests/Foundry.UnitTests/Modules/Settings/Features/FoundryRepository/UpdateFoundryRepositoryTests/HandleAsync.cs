using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Domain.Entities;
using Foundry.Modules.Settings.Features.FoundryRepository;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Settings.Features.FoundryRepository.UpdateFoundryRepositoryTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;

    public HandleAsync()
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

    private async Task SeedSettingsAsync(Guid? foundryRepositoryId = null)
    {
        await using FoundryDbContext seedDb = CreateDbContext();
        GlobalSettings settings = GlobalSettings.Create();
        settings.UpdateFoundryRepository(foundryRepositoryId);
        seedDb.Set<GlobalSettings>().Add(settings);
        await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<Guid> SeedRepositoryAsync(bool removed = false)
    {
        await using FoundryDbContext seedDb = CreateDbContext();
        MonitoredRepository repository = new MonitoredRepositoryBuilder().Build();
        if (removed)
        {
            repository.Remove(DateTimeOffset.UtcNow);
        }

        seedDb.Set<MonitoredRepository>().Add(repository);
        await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
        return repository.Id.Value;
    }

    private async Task<Result<GlobalSettingsSummary>> HandleAsyncInNewContext(Guid? repositoryId)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        UpdateFoundryRepository.Handler sut = new(
            dbContext,
            new StubWebhookIngressProbe(),
            new NullDispatchPauseQueries(),
            MonitoredRepositoryChecks.Over(dbContext));

        return await sut.HandleAsync(new UpdateFoundryRepository.Command(repositoryId), TestContext.Current.CancellationToken);
    }

    private async Task<GlobalSettings> ReadStoredSettingsAsync()
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        GlobalSettings? stored = await dbContext.Set<GlobalSettings>()
            .AsNoTracking()
            .FirstOrDefaultAsync(TestContext.Current.CancellationToken);
        return stored.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenSetToAMonitoredRepository_PersistsIt()
    {
        // Arrange
        await SeedSettingsAsync();
        Guid repositoryId = await SeedRepositoryAsync();

        // Act
        await HandleAsyncInNewContext(repositoryId);

        // Assert
        GlobalSettings stored = await ReadStoredSettingsAsync();
        stored.FoundryRepositoryId.ShouldBe(repositoryId);
    }

    [Fact]
    public async Task WhenSetToAMonitoredRepository_ReturnsSummaryWithIt()
    {
        // Arrange
        await SeedSettingsAsync();
        Guid repositoryId = await SeedRepositoryAsync();

        // Act
        Result<GlobalSettingsSummary> result = await HandleAsyncInNewContext(repositoryId);

        // Assert
        result.ShouldBeOfType<Result<GlobalSettingsSummary>.Success>().Value.FoundryRepositoryId.ShouldBe(repositoryId);
    }

    [Fact]
    public async Task WhenCleared_PersistsNoRepository()
    {
        // Arrange
        Guid repositoryId = await SeedRepositoryAsync();
        await SeedSettingsAsync(repositoryId);

        // Act
        Result<GlobalSettingsSummary> result = await HandleAsyncInNewContext(null);

        // Assert
        result.ShouldBeOfType<Result<GlobalSettingsSummary>.Success>().Value.FoundryRepositoryId.ShouldBeNull();
        GlobalSettings stored = await ReadStoredSettingsAsync();
        stored.FoundryRepositoryId.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheIdIsNotAMonitoredRepository_RejectsItAndKeepsTheSetting()
    {
        // Arrange
        Guid repositoryId = await SeedRepositoryAsync();
        await SeedSettingsAsync(repositoryId);
        Guid unknownRepositoryId = Guid.Parse("0b7e9a4c-51d2-4f3e-8c6a-9e2d1f7b5a40");

        // Act
        Result<GlobalSettingsSummary> result = await HandleAsyncInNewContext(unknownRepositoryId);

        // Assert
        result.ShouldBeOfType<Result<GlobalSettingsSummary>.Failure>().Error.Code
            .ShouldBe(SettingsErrors.UnknownFoundryRepositoryCode);
        GlobalSettings stored = await ReadStoredSettingsAsync();
        stored.FoundryRepositoryId.ShouldBe(repositoryId);
    }

    [Fact]
    public async Task WhenTheRepositoryWasRemoved_RejectsIt()
    {
        // Arrange
        await SeedSettingsAsync();
        Guid removedRepositoryId = await SeedRepositoryAsync(removed: true);

        // Act
        Result<GlobalSettingsSummary> result = await HandleAsyncInNewContext(removedRepositoryId);

        // Assert
        result.ShouldBeOfType<Result<GlobalSettingsSummary>.Failure>().Error.Code
            .ShouldBe(SettingsErrors.UnknownFoundryRepositoryCode);
    }

    [Fact]
    public async Task WhenSettingsNotFound_ReturnsNotFoundError()
    {
        // Act
        Result<GlobalSettingsSummary> result = await HandleAsyncInNewContext(null);

        // Assert
        result.ShouldBeOfType<Result<GlobalSettingsSummary>.Failure>().Error.Code.ShouldBe(SettingsErrors.NotFoundCode);
    }
}
