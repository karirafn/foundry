using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Domain.Entities;
using Foundry.Modules.Settings.Features.SelfImprovement;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.WebApi.Persistence;
using Foundry.Testing;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

using Foundry.UnitTests.Modules.Settings.Features;

namespace Foundry.UnitTests.Modules.Settings.Features.SelfImprovement.UpdateSelfImprovementTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly ServiceProvider _serviceProvider;

    public HandleAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        _serviceProvider = BuildServiceProvider(_connection);

        using IServiceScope scope = _serviceProvider.CreateScope();
        FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        dbContext.Database.EnsureCreated();
    }

    public async ValueTask DisposeAsync()
    {
        await _serviceProvider.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static ServiceProvider BuildServiceProvider(SqliteConnection connection)
    {
        ServiceCollection services = new();

        services.AddScoped<IntegrationEventCollector>();
        services.AddScoped<OutboxSaveChangesInterceptor>();
        services.AddScoped<IIntegrationEventDispatcher, OutboxIntegrationEventDispatcher>();

        services.AddDbContext<FoundryDbContext>((sp, options) =>
        {
            options.UseSqlite(connection);
            options.AddInterceptors(sp.GetRequiredService<OutboxSaveChangesInterceptor>());
        });

        return services.BuildServiceProvider();
    }

    private async Task SeedSettingsAsync()
    {
        using IServiceScope seedScope = _serviceProvider.CreateScope();
        FoundryDbContext seedDb = seedScope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        seedDb.Set<GlobalSettings>().Add(GlobalSettings.Create());
        await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<Result<GlobalSettingsSummary>> HandleAsyncInNewScope(bool enabled)
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        UpdateSelfImprovement.Handler sut = new(dbContext, new StubWebhookIngressProbe(), new NullDispatchPauseQueries());

        return await sut.HandleAsync(new UpdateSelfImprovement.Command(enabled), TestContext.Current.CancellationToken);
    }

    private async Task<GlobalSettings> ReadStoredSettingsAsync()
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        GlobalSettings? stored = await dbContext.Set<GlobalSettings>()
            .AsNoTracking()
            .FirstOrDefaultAsync(TestContext.Current.CancellationToken);
        return stored.ShouldNotBeNull();
    }

    private async Task<List<OutboxMessage>> ReadOutboxAsync()
    {
        await using AsyncServiceScope scope = _serviceProvider.CreateAsyncScope();
        FoundryDbContext dbContext = scope.ServiceProvider.GetRequiredService<FoundryDbContext>();
        return await dbContext.Set<OutboxMessage>().ToListAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenTurnedOff_PersistsTheSwitch()
    {
        // Arrange
        await SeedSettingsAsync();

        // Act
        await HandleAsyncInNewScope(enabled: false);

        // Assert
        GlobalSettings stored = await ReadStoredSettingsAsync();
        stored.SelfImprovementEnabled.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTurnedOff_ReturnsSummaryWithTheSwitchOff()
    {
        // Arrange
        await SeedSettingsAsync();

        // Act
        Result<GlobalSettingsSummary> result = await HandleAsyncInNewScope(enabled: false);

        // Assert
        result.ShouldBeOfType<Result<GlobalSettingsSummary>.Success>().Value.SelfImprovementEnabled.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTurnedBackOn_PersistsTheSwitch()
    {
        // Arrange
        await SeedSettingsAsync();
        await HandleAsyncInNewScope(enabled: false);

        // Act
        await HandleAsyncInNewScope(enabled: true);

        // Assert
        GlobalSettings stored = await ReadStoredSettingsAsync();
        stored.SelfImprovementEnabled.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTurnedOff_WritesNoOutboxRow()
    {
        // Arrange
        await SeedSettingsAsync();

        // Act
        await HandleAsyncInNewScope(enabled: false);

        // Assert
        List<OutboxMessage> messages = await ReadOutboxAsync();
        messages.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenSettingsNotFound_ReturnsNotFoundError()
    {
        // Act
        Result<GlobalSettingsSummary> result = await HandleAsyncInNewScope(enabled: false);

        // Assert
        result.ShouldBeOfType<Result<GlobalSettingsSummary>.Failure>().Error.Code.ShouldBe(SettingsErrors.NotFoundCode);
    }
}
