using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Claiming.DispatchQueueQueriesTests;

public sealed class HasDispatchCandidateAsync : IAsyncDisposable
{
    private const string Host = "github.com";

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public HasDispatchCandidateAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _dbContext = new FoundryDbContext(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);
        _dbContext.Database.EnsureCreated();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenNothingIsQueued_IsFalse()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await SeedAsync(new IssueBuilder().WithMonitoredRepositoryId(repositoryId).Completed());

        // Act
        bool hasCandidate = await Sut([Eligible(repositoryId)]).HasDispatchCandidateAsync(Ct);

        // Assert
        hasCandidate.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenAnIssueIsQueuedOnAnEligibleRepository_IsTrue()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await SeedAsync(new IssueBuilder().WithMonitoredRepositoryId(repositoryId).FreshQueued());

        // Act
        bool hasCandidate = await Sut([Eligible(repositoryId)]).HasDispatchCandidateAsync(Ct);

        // Assert
        hasCandidate.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenTheQueuedIssuesRepositoryIsNotEligible_IsFalse()
    {
        // Arrange
        await SeedAsync(new IssueBuilder().WithMonitoredRepositoryId(MonitoredRepositoryId.New()).FreshQueued());

        // Act
        bool hasCandidate = await Sut([]).HasDispatchCandidateAsync(Ct);

        // Assert
        hasCandidate.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenTheQueuedIssuesRepositoryIsOnAPausedHost_IsFalse()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await SeedAsync(new IssueBuilder().WithMonitoredRepositoryId(repositoryId).FreshQueued());
        PausedHostsDispatchPauseQueries pause = new(new PausedHost(Host, DateTimeOffset.UtcNow, 0, DateTimeOffset.UtcNow.AddMinutes(1)));

        // Act
        bool hasCandidate = await Sut([Eligible(repositoryId)], pause).HasDispatchCandidateAsync(Ct);

        // Assert
        hasCandidate.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenThePackageProxyPauseHoldsTheQueuedIssuesRepository_IsFalse()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        await SeedAsync(new IssueBuilder().WithMonitoredRepositoryId(repositoryId).FreshQueued());
        PausedHostsDispatchPauseQueries pause = new()
        {
            PackageProxyPause = new PausedPackageProxy(DateTimeOffset.UtcNow, ProbeAttempts: 0, DateTimeOffset.UtcNow.AddMinutes(1)),
        };

        // Act
        bool hasCandidate = await Sut([Eligible(repositoryId) with { DeclaresPackageSources = true }], pause)
            .HasDispatchCandidateAsync(Ct);

        // Assert
        hasCandidate.ShouldBeFalse();
    }

    private static EligibleRepository Eligible(MonitoredRepositoryId repositoryId) =>
        new(repositoryId.Value, Position: 0, MaxConcurrentWorkers: 1, Host: Host);

    private DispatchQueueQueries Sut(IReadOnlyList<EligibleRepository> eligible, IDispatchPauseQueries? pause = null) =>
        new(new DispatchableRepositories(_dbContext, new StubEligibility(eligible), pause ?? new NullDispatchPauseQueries()));

    private async Task SeedAsync(Issue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(Ct);
        _dbContext.ChangeTracker.Clear();
    }

    private sealed class StubEligibility(IReadOnlyList<EligibleRepository> eligible) : IRepositoryEligibilityQuery
    {
        public Task<RepositoryEligibilityInfo?> GetEligibilityAsync(Guid repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult<RepositoryEligibilityInfo?>(null);

        public Task<IReadOnlyList<EligibleRepository>> GetEligibleRepositoriesAsync(
            IReadOnlyCollection<Guid> repositoryIds,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<EligibleRepository>>([.. eligible.Where(r => repositoryIds.Contains(r.Id))]);

        public Task<IReadOnlyDictionary<Guid, string>> GetEligibilityStatusesAsync(
            IReadOnlyCollection<Guid> repositoryIds,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<Guid, string>>(new Dictionary<Guid, string>());
    }
}
