using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Features.ProviderReactions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.ProviderReactions.ChecksInfrastructureRetriedHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private const string RedHead = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    private static readonly DateTimeOffset Now = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingDomainEventDispatcher _dispatcher;
    private readonly IIntegrationEventHandler<ChecksInfrastructureRetried> _sut;

    public HandleAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _dispatcher = new CapturingDomainEventDispatcher();
        _sut = new ChecksInfrastructureRetriedHandler(
            _dbContext,
            _dispatcher,
            NullLogger<ChecksInfrastructureRetriedHandler>.Instance);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private void Seed(Issue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
    }

    private async Task<Issue?> LoadAsync(MonitoredRepositoryId repositoryId)
    {
        _dbContext.ChangeTracker.Clear();
        return await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(i => i.MonitoredRepositoryId == repositoryId, TestContext.Current.CancellationToken);
    }

    private static ChecksPendingIssue CheckingChecks(MonitoredRepositoryId repositoryId) =>
        new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(1)
            .ChecksPending();

    [Fact]
    public async Task WhenNoInfrastructureRetryIsSpentOnTheHead_StaysInTheGateWithTheRetrySpent()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        Seed(CheckingChecks(repositoryId));
        DateTimeOffset retriedAt = Now.AddMinutes(20);

        // Act
        await _sut.HandleAsync(new ChecksInfrastructureRetried(repositoryId, 1, RedHead, retriedAt), CancellationToken.None);

        // Assert
        ChecksPendingIssue checksPending = (await LoadAsync(repositoryId)).ShouldBeOfType<ChecksPendingIssue>();
        checksPending.ShouldSatisfyAllConditions(
            () => checksPending.InfrastructureChecksRetryHeadSha.ShouldBe(RedHead),
            () => checksPending.ChecksRetriedAt.ShouldBe(retriedAt),
            () => checksPending.EnteredChecksPendingAt.ShouldBe(retriedAt),
            () => _dispatcher.DispatchedEvents.OfType<IssueChecksPending>().ShouldHaveSingleItem());
    }

    [Fact]
    public async Task WhenTheInfrastructureRetryIsAlreadySpentOnTheHead_ChangesNothing()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        Seed(CheckingChecks(repositoryId).RecordInfrastructureChecksRetried(RedHead, Now));
        DateTimeOffset retriedAgainAt = Now.AddMinutes(20);

        // Act
        await _sut.HandleAsync(
            new ChecksInfrastructureRetried(repositoryId, 1, RedHead, retriedAgainAt),
            CancellationToken.None);

        // Assert
        ChecksPendingIssue checksPending = (await LoadAsync(repositoryId)).ShouldBeOfType<ChecksPendingIssue>();
        checksPending.ShouldSatisfyAllConditions(
            () => checksPending.EnteredChecksPendingAt.ShouldBe(Now),
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenTheIssueLeftTheGate_ChangesNothing()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        Seed(new IssueBuilder().WithMonitoredRepositoryId(repositoryId).WithIssueNumber(1).Review());

        // Act
        await _sut.HandleAsync(new ChecksInfrastructureRetried(repositoryId, 1, RedHead, Now), CancellationToken.None);

        // Assert
        (await LoadAsync(repositoryId)).ShouldBeOfType<ReviewIssue>();
    }
}
