using System.Net;
using System.Net.Http.Json;

using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Settings.Domain.Entities;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Settings.Endpoints.UpdateFoundryRepositoryTests;

public sealed class WhenRepositoryIsMonitored : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenRepositoryIsMonitored()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<Guid> SeedSettingsAndRepositoryAsync()
    {
        // SettingsSeeder is a hosted service and is removed in tests — seed directly via DbContext.
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        MonitoredRepository repository = new MonitoredRepositoryBuilder().Build();
        dbContext.Set<GlobalSettings>().Add(GlobalSettings.Create());
        dbContext.Set<MonitoredRepository>().Add(repository);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return repository.Id.Value;
    }

    private async Task<HttpResponseMessage> PutAsync(Guid? repositoryId)
        => await _client.PutAsJsonAsync(
            new Uri("/api/settings/foundry-repository", UriKind.Relative),
            new { repositoryId },
            TestContext.Current.CancellationToken);

    private async Task<FoundryRepositorySetting> QueryAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        IGlobalSettingsQueries queries = scope.ServiceProvider.GetRequiredService<IGlobalSettingsQueries>();
        return await queries.GetFoundryRepositoryIdAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ReturnsOkWithTheRepository()
    {
        // Arrange
        Guid repositoryId = await SeedSettingsAndRepositoryAsync();

        // Act
        HttpResponseMessage response = await PutAsync(repositoryId);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        GlobalSettingsSummary? summary = await response.Content
            .ReadFromJsonAsync<GlobalSettingsSummary>(
                FoundryWebAppFactory.JsonOptions,
                TestContext.Current.CancellationToken);
        summary.ShouldNotBeNull().FoundryRepositoryId.ShouldBe(repositoryId);
    }

    [Fact]
    public async Task TheQueryAnswersTheMonitoredRepository()
    {
        // Arrange
        Guid repositoryId = await SeedSettingsAndRepositoryAsync();

        // Act
        await PutAsync(repositoryId);

        // Assert
        FoundryRepositorySetting setting = await QueryAsync();
        setting.ShouldBe(new FoundryRepositorySetting.Monitored(repositoryId));
    }

    [Fact]
    public async Task ClearingItLeavesTheSettingUnset()
    {
        // Arrange
        Guid repositoryId = await SeedSettingsAndRepositoryAsync();
        await PutAsync(repositoryId);

        // Act
        HttpResponseMessage response = await PutAsync(null);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        FoundryRepositorySetting setting = await QueryAsync();
        setting.ShouldBeOfType<FoundryRepositorySetting.Unset>();
    }

    [Fact]
    public async Task OnceTheRepositoryIsRemoved_TheQueryAnswersRepositoryRemoved()
    {
        // Arrange
        Guid repositoryId = await SeedSettingsAndRepositoryAsync();
        await PutAsync(repositoryId);

        // Act
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
            MonitoredRepository repository = await dbContext.Set<MonitoredRepository>()
                .SingleAsync(TestContext.Current.CancellationToken);
            repository.Remove(DateTimeOffset.UtcNow);
            await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Assert
        FoundryRepositorySetting setting = await QueryAsync();
        setting.ShouldBe(new FoundryRepositorySetting.RepositoryRemoved(repositoryId));
    }
}
