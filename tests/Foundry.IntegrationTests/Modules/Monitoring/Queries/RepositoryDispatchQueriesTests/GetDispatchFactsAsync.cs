using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Monitoring.Queries.RepositoryDispatchQueriesTests;

public sealed class GetDispatchFactsAsync : IAsyncDisposable
{
    private const string SourceUrl = "https://gitlab.com/api/v4/groups/7/-/packages/nuget/index.json";

    private readonly FoundryWebAppFactory _factory = new();
    private int _nextPosition;

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task ARepositoryDeclaringASourceAnswersItsHostAndTheDeclaration()
    {
        // Arrange
        MonitoredRepository repository = await SeedAsync("group/app", "gitlab.com", declares: true);

        // Act
        IReadOnlyList<RepositoryWaitFacts> facts = await QueryAsync([repository.Id]);

        // Assert
        facts.ShouldBe([new RepositoryWaitFacts(repository.Id, "gitlab.com", DeclaresPackageSources: true)]);
    }

    [Fact]
    public async Task ARepositoryWithNoDeclaredSourceAnswersNoDeclaration()
    {
        // Arrange
        MonitoredRepository repository = await SeedAsync("owner/repo", "github.com", declares: false);

        // Act
        IReadOnlyList<RepositoryWaitFacts> facts = await QueryAsync([repository.Id]);

        // Assert
        facts.ShouldHaveSingleItem().DeclaresPackageSources.ShouldBeFalse();
    }

    [Fact]
    public async Task ARemovedRepositoryKeepsItsHost()
    {
        // Arrange
        MonitoredRepository repository = await SeedAsync("owner/gone", "github.com", declares: false, removed: true);

        // Act
        IReadOnlyList<RepositoryWaitFacts> facts = await QueryAsync([repository.Id]);

        // Assert
        facts.ShouldHaveSingleItem().Host.ShouldBe("github.com");
    }

    [Fact]
    public async Task OnlyTheAskedRepositoriesAreAnswered()
    {
        // Arrange
        MonitoredRepository asked = await SeedAsync("owner/asked", "github.com", declares: false);
        await SeedAsync("owner/other", "github.com", declares: false);

        // Act
        IReadOnlyList<RepositoryWaitFacts> facts = await QueryAsync([asked.Id, MonitoredRepositoryId.New()]);

        // Assert
        facts.Select(f => f.MonitoredRepositoryId).ShouldBe([asked.Id]);
    }

    private async Task<IReadOnlyList<RepositoryWaitFacts>> QueryAsync(IReadOnlyCollection<MonitoredRepositoryId> ids)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        IRepositoryDispatchQueries sut = scope.ServiceProvider.GetRequiredService<IRepositoryDispatchQueries>();
        return await sut.GetDispatchFactsAsync(ids, TestContext.Current.CancellationToken);
    }

    private async Task<MonitoredRepository> SeedAsync(string slug, string host, bool declares, bool removed = false)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        MonitoredRepository repository = MonitoredRepository.Create(
            RepositorySlug.Create(slug).ValueOrThrow(),
            host,
            pollInterval: null,
            position: _nextPosition++).ValueOrThrow();
        repository.RecordRootListing(
            new RootNuGetConfig.Declared(
                "sha",
                "<configuration />",
                declares ? [DeclaredPackageSource.Create("group", SourceUrl).ValueOrThrow()] : []),
            listingETag: null);
        if (removed)
        {
            repository.Remove(DateTimeOffset.UtcNow).IsSuccess.ShouldBeTrue();
        }

        dbContext.Add(repository);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        return repository;
    }
}
