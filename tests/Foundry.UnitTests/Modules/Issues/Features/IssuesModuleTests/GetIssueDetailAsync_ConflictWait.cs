using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

/// <summary>The issue detail's conflict wait: the slot holder a conflicting review issue's fix waits for.</summary>
public sealed class GetIssueDetailAsync_ConflictWait : IAsyncDisposable
{
    private const int IssueNumber = 42;
    private const int RoundLimit = 3;

    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly RecordingReviewConflictQueries _reviewConflict = new();
    private readonly IIssueQueries _sut;

    public GetIssueDetailAsync_ConflictWait()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        StubRepositorySlugQueries slugQueries = new();
        slugQueries.AddSlug(RepositoryId, "owner/repo");
        _sut = new IssueQueries(
            _dbContext,
            slugQueries,
            new NullRepositoryEligibilityQuery(),
            new NullWorkerRunQueries(),
            new InFlightWorkerCountQuery(_dbContext, new NullWorkerRunQueries()),
            new NullGlobalSettingsQueries(),
            new NullMergeQueueQueries(),
            _reviewConflict,
            new NullRepositoryLifecycleSettingsQueries(),
            new StubPostmortemStatusQueries(),
            new StubPendingPostmortemQueries(),
            TimeProvider.System);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static IssueBuilder Builder() =>
        new IssueBuilder().WithMonitoredRepositoryId(RepositoryId).WithIssueNumber(IssueNumber);

    private async Task<IssueStateDetails> DetailsOfAsync(Issue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(issue.Id, TestContext.Current.CancellationToken);
        return result.ShouldBeOfType<Result<IssueDetail>.Success>().Value.StateDetails.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenAReviewIssuesConflictWaits_ReportsTheHolderReadForItsVerifiedHead()
    {
        // Arrange
        _reviewConflict.WaitsFor = 7;

        // Act
        IssueStateDetails details = await DetailsOfAsync(Builder().WithVerifiedHeadSha("abc123").Review());

        // Assert
        details.ConflictWaitsFor.ShouldBe(7);
        _reviewConflict.Reads.ShouldHaveSingleItem().ShouldBe((RepositoryId, IssueNumber, "abc123"));
    }

    [Fact]
    public async Task WhenTheIssueIsNotInReview_ReadsNoConflictWait()
    {
        // Arrange
        _reviewConflict.WaitsFor = 7;

        // Act
        IssueStateDetails details = await DetailsOfAsync(Builder().RebasePending());

        // Assert
        details.ConflictWaitsFor.ShouldBeNull();
        _reviewConflict.Reads.ShouldBeEmpty();
    }

    private sealed class RecordingReviewConflictQueries : IReviewConflictQueries
    {
        public int? WaitsFor { get; set; }

        public List<(MonitoredRepositoryId RepositoryId, int IssueNumber, string? Head)> Reads { get; } = [];

        public Task<int?> GetConflictWaitsForAsync(
            MonitoredRepositoryId repositoryId,
            int issueNumber,
            string? pullRequestHeadSha,
            CancellationToken cancellationToken)
        {
            Reads.Add((repositoryId, issueNumber, pullRequestHeadSha));
            return Task.FromResult(WaitsFor);
        }
    }
}
