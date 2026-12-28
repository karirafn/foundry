using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Features.WorkerReactions;
using Foundry.Modules.Workers.Contracts;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.WorkerReactions.ReviewRunCompletedHandlerTests;

public sealed class GateRevertedRouting : IAsyncDisposable
{
    private const string ReviewedCommit = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingLogger<ReviewRunCompletedHandler> _logger = new();
    private readonly ReviewRunCompletedHandler _sut;

    public GateRevertedRouting()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _sut = new ReviewRunCompletedHandler(
            _dbContext,
            new CapturingDomainEventDispatcher(),
            TimeProvider.System,
            _logger);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task ChangesRequestedAfterTheGateRevertedAFile_GoesToAPersonAndLogsTheRevertedPaths()
    {
        // Arrange
        WorkerRunId reviewRun = WorkerRunId.New();
        ReviewInProgressIssue reviewing = new IssueBuilder()
            .WithIssueNumber(503)
            .WithWorkerRunId(reviewRun)
            .WithVerifiedHeadSha(ReviewedCommit)
            .WithGateRevertedPaths(["fonts/Archivo-latin.woff2"])
            .ReviewInProgress()
            .MarkedReady();
        _dbContext.Set<Issue>().Add(reviewing);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await _sut.HandleAsync(
            new ReviewRunCompleted(
                reviewing.Id.Value,
                reviewRun,
                ReviewVerdictOutcome.ChangesRequested,
                ReviewedCommit,
                PatchId: null,
                BlockingFindings: [],
                UnmetCriteria: ["AC1"],
                ReviewTestsAssessment.Adequate,
                DateTimeOffset.UtcNow),
            CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? next = await _dbContext.Set<Issue>().FindAsync([reviewing.Id], TestContext.Current.CancellationToken);
        next.ShouldBeOfType<ReviewIssue>().GateRevertedPaths.ShouldBe(["fonts/Archivo-latin.woff2"]);
        _logger.Entries.ShouldContain(entry =>
            entry.Level == LogLevel.Information
            && entry.Message.Contains("503", StringComparison.Ordinal)
            && entry.Message.Contains("fonts/Archivo-latin.woff2", StringComparison.Ordinal));
    }
}
