using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Monitoring.Queries.RepositoryDispatchQueriesTests;

public sealed class GetPublishReadinessAsync : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory = new();

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task ARepositoryWithAUsableTokenAndNoProbeYet_IsNotHeld()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = await SeedCoveredRepositoryAsync();

        // Act
        RepositoryPublishReadiness? readiness = await ReadAsync(repositoryId);

        // Assert
        readiness.ShouldBe(new RepositoryPublishReadiness("github.com", PublishHold.None));
    }

    [Fact]
    public async Task ARepositoryWhoseAccountTokenIsInvalid_IsHeldForTheToken()
    {
        // Arrange
        Guid accountId = await AccountSeeder.SeedGitHubAccountAsync(_factory);
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.From(await RepositorySeeder.SeedRepositoryAsync(_factory, accountId));
        await AccountSeeder.SetOwnerNamespacesAsync(_factory, accountId, "owner");
        await UpdateAsync<Credential>(c => c.Id == CredentialId.From(accountId), c => c.MarkTokenInvalid(DateTimeOffset.UtcNow));

        // Act
        RepositoryPublishReadiness? readiness = await ReadAsync(repositoryId);

        // Assert
        readiness.ShouldBe(new RepositoryPublishReadiness("github.com", PublishHold.TokenUnusable));
    }

    [Fact]
    public async Task ARepositoryNoAccountCovers_IsHeldForTheToken()
    {
        // Arrange
        Guid accountId = await AccountSeeder.SeedGitHubAccountAsync(_factory);
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.From(await RepositorySeeder.SeedRepositoryAsync(_factory, accountId));
        await AccountSeeder.SetOwnerNamespacesAsync(_factory, accountId, "someone-else");

        // Act
        RepositoryPublishReadiness? readiness = await ReadAsync(repositoryId);

        // Assert
        readiness.ShouldBe(new RepositoryPublishReadiness("github.com", PublishHold.TokenUnusable));
    }

    [Fact]
    public async Task ARepositoryWhoseWriteProbeWasDenied_IsHeldForWriteAccess()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = await SeedCoveredRepositoryAsync();
        await UpdateAsync<MonitoredRepository>(
            r => r.Id == repositoryId,
            r => r.SetWriteProbeVerdict(new WriteProbeVerdict.Denied(DateTimeOffset.UtcNow)));

        // Act
        RepositoryPublishReadiness? readiness = await ReadAsync(repositoryId);

        // Assert
        readiness.ShouldBe(new RepositoryPublishReadiness("github.com", PublishHold.WriteAccessDenied));
    }

    [Fact]
    public async Task ARepositoryThatDoesNotExist_HasNoReadiness()
    {
        // Act
        RepositoryPublishReadiness? readiness = await ReadAsync(MonitoredRepositoryId.New());

        // Assert
        readiness.ShouldBeNull();
    }

    private async Task<MonitoredRepositoryId> SeedCoveredRepositoryAsync()
    {
        Guid accountId = await AccountSeeder.SeedGitHubAccountAsync(_factory);
        Guid repositoryId = await RepositorySeeder.SeedRepositoryAsync(_factory, accountId);
        await AccountSeeder.SetOwnerNamespacesAsync(_factory, accountId, "owner");
        return MonitoredRepositoryId.From(repositoryId);
    }

    private async Task UpdateAsync<TEntity>(
        System.Linq.Expressions.Expression<Func<TEntity, bool>> match,
        Action<TEntity> update)
        where TEntity : class
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        TEntity entity = await dbContext.Set<TEntity>().SingleAsync(match, TestContext.Current.CancellationToken);
        update(entity);
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<RepositoryPublishReadiness?> ReadAsync(MonitoredRepositoryId repositoryId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        IRepositoryDispatchQueries sut = scope.ServiceProvider.GetRequiredService<IRepositoryDispatchQueries>();
        return await sut.GetPublishReadinessAsync(repositoryId, TestContext.Current.CancellationToken);
    }
}
