using System.Net;
using System.Net.Http.Json;

using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Domain.Entities;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Settings.Endpoints.UpdateFoundryRepositoryTests;

public sealed class WhenRepositoryIsUnknown : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenRepositoryIsUnknown()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task ReturnsBadRequestAndLeavesTheSettingUnset()
    {
        // Arrange
        using (IServiceScope seedScope = _factory.Services.CreateScope())
        {
            DbContext seedDb = seedScope.ServiceProvider.GetRequiredService<DbContext>();
            seedDb.Set<GlobalSettings>().Add(GlobalSettings.Create());
            await seedDb.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        // Act
        HttpResponseMessage response = await _client.PutAsJsonAsync(
            new Uri("/api/settings/foundry-repository", UriKind.Relative),
            new { repositoryId = Guid.Parse("0b7e9a4c-51d2-4f3e-8c6a-9e2d1f7b5a40") },
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        GlobalSettingsSummary? summary = await _client.GetFromJsonAsync<GlobalSettingsSummary>(
            new Uri("/api/settings", UriKind.Relative),
            FoundryWebAppFactory.JsonOptions,
            TestContext.Current.CancellationToken);
        summary.ShouldNotBeNull().FoundryRepositoryId.ShouldBeNull();
    }
}
