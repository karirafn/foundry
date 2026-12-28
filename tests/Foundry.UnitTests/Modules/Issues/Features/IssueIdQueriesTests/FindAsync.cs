using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.IssueIdQueriesTests;

public sealed class FindAsync : IAsyncDisposable
{
    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public FindAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _dbContext = new FoundryDbContext(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);
        _dbContext.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static DetectedIssue Detected(MonitoredRepositoryId repositoryId, int issueNumber) =>
        DetectedIssue.Detect(
            repositoryId,
            issueNumber,
            "Add the font",
            IssueAuthor.Create("octocat").ValueOrThrow(),
            ProviderUrl.Create($"https://github.com/owner/repo/issues/{issueNumber}").ValueOrThrow(),
            ["foundry"],
            DateTimeOffset.UtcNow,
            KindClassification.Unclassified);

    [Fact]
    public async Task ATrackedIssue_IsFoundByItsRepositoryAndNumber()
    {
        // Arrange
        DetectedIssue wanted = Detected(RepositoryId, 42);
        _dbContext.AddRange(wanted, Detected(RepositoryId, 43), Detected(MonitoredRepositoryId.New(), 42));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        IssueId? found = await new IssueIdQueries(_dbContext).FindAsync(RepositoryId, 42, TestContext.Current.CancellationToken);

        // Assert
        found.ShouldBe(wanted.Id);
    }

    [Fact]
    public async Task AnIssueFoundryDoesNotTrack_IsNotFound()
    {
        // Arrange
        _dbContext.Add(Detected(RepositoryId, 43));
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        // Act
        IssueId? found = await new IssueIdQueries(_dbContext).FindAsync(RepositoryId, 42, TestContext.Current.CancellationToken);

        // Assert
        found.ShouldBeNull();
    }
}
