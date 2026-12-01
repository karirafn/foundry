using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Monitoring.Features.Webhooks.MissedChanges;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Webhooks.MissedChanges.WebhookMetricsQueriesTests;

public sealed class GetMissedWebhookChangesAsync : IAsyncDisposable
{
    private static readonly DateTimeOffset From = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset To = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;

    public GetMissedWebhookChangesAsync()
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

    [Fact]
    public async Task CountsEachRepositorysMissedChangesByCategory()
    {
        // Arrange
        MonitoredRepositoryId alice = await SeedRepoAsync("owner/alice");
        MonitoredRepositoryId bob = await SeedRepoAsync("owner/bob");
        await SeedMissedChangeAsync(alice, PollChanges.IssueListing, From.AddDays(1));
        await SeedMissedChangeAsync(alice, PollChanges.IssueListing, From.AddDays(2));
        await SeedMissedChangeAsync(bob, PollChanges.Checks, From.AddDays(3));

        // Act
        IReadOnlyList<MissedWebhookChangeCount> counts = await QueryAsync(From, To);

        // Assert
        counts.ShouldBe(
            [
                new MissedWebhookChangeCount(alice, MissedChangeCategory.IssueListing, 2),
                new MissedWebhookChangeCount(bob, MissedChangeCategory.Checks, 1),
            ],
            ignoreOrder: true);
    }

    [Fact]
    public async Task AMissedChangeInSeveralCategoriesCountsOnceInEach()
    {
        // Arrange
        MonitoredRepositoryId repo = await SeedRepoAsync("owner/repo");
        await SeedMissedChangeAsync(
            repo,
            PollChanges.IssueListing | PollChanges.Review | PollChanges.Checks | PollChanges.BranchRules,
            From.AddDays(1));
        await SeedMissedChangeAsync(repo, PollChanges.Review, From.AddDays(2));

        // Act
        IReadOnlyList<MissedWebhookChangeCount> counts = await QueryAsync(From, To);

        // Assert
        counts.ShouldBe(
            [
                new MissedWebhookChangeCount(repo, MissedChangeCategory.IssueListing, 1),
                new MissedWebhookChangeCount(repo, MissedChangeCategory.Review, 2),
                new MissedWebhookChangeCount(repo, MissedChangeCategory.Checks, 1),
                new MissedWebhookChangeCount(repo, MissedChangeCategory.BranchRules, 1),
            ],
            ignoreOrder: true);
    }

    [Fact]
    public async Task TheWindowHoldsItsStartAndExcludesItsEnd()
    {
        // Arrange
        MonitoredRepositoryId repo = await SeedRepoAsync("owner/repo");
        await SeedMissedChangeAsync(repo, PollChanges.Review, From.AddTicks(-1));
        await SeedMissedChangeAsync(repo, PollChanges.Review, From);
        await SeedMissedChangeAsync(repo, PollChanges.Review, To.AddTicks(-10));
        await SeedMissedChangeAsync(repo, PollChanges.Review, To);

        // Act
        IReadOnlyList<MissedWebhookChangeCount> counts = await QueryAsync(From, To);

        // Assert
        counts.ShouldHaveSingleItem().ShouldBe(new MissedWebhookChangeCount(repo, MissedChangeCategory.Review, 2));
    }

    [Fact]
    public async Task ARepositoryWithNoMissedChangeHasNoEntry()
    {
        // Arrange
        MonitoredRepositoryId quiet = await SeedRepoAsync("owner/quiet");
        MonitoredRepositoryId noisy = await SeedRepoAsync("owner/noisy");
        await SeedMissedChangeAsync(noisy, PollChanges.Review, From.AddDays(1));

        // Act
        IReadOnlyList<MissedWebhookChangeCount> counts = await QueryAsync(From, To);

        // Assert
        counts.ShouldNotContain(c => c.RepositoryId == quiet);
        counts.ShouldHaveSingleItem().RepositoryId.ShouldBe(noisy);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task WhenTheWindowDoesNotEndAfterItStarts_Throws(int days)
    {
        // Act
        ArgumentException exception = await Should.ThrowAsync<ArgumentException>(
            () => QueryAsync(From, From.AddDays(days)));

        // Assert
        exception.ParamName.ShouldBe("to");
    }

    private FoundryDbContext CreateDbContext()
    {
        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;
        return new FoundryDbContext(options);
    }

    private async Task<IReadOnlyList<MissedWebhookChangeCount>> QueryAsync(DateTimeOffset from, DateTimeOffset to)
    {
        await using FoundryDbContext db = CreateDbContext();
        WebhookMetricsQueries sut = new(db);
        return await sut.GetMissedWebhookChangesAsync(from, to, TestContext.Current.CancellationToken);
    }

    private async Task<MonitoredRepositoryId> SeedRepoAsync(string slug)
    {
        await using FoundryDbContext db = CreateDbContext();
        int position = await db.Set<MonitoredRepository>().CountAsync(TestContext.Current.CancellationToken);
        MonitoredRepository repo = MonitoredRepository.Create(
            RepositorySlug.Create(slug).ValueOrThrow(),
            "github.com",
            null,
            position).ValueOrThrow();
        db.Set<MonitoredRepository>().Add(repo);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return repo.Id;
    }

    private async Task SeedMissedChangeAsync(MonitoredRepositoryId repositoryId, PollChanges categories, DateTimeOffset detectedAt)
    {
        await using FoundryDbContext db = CreateDbContext();
        db.Set<MissedWebhookChange>().Add(MissedWebhookChange.Record(repositoryId, categories, detectedAt));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
