using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Features.RevertedFiles;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.AllowRevertedFilesHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private const int IssueNumber = 503;
    private const string VerifiedHead = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";
    private const string FontPath = "src/wwwroot/fonts/Archivo latin.woff2";
    private const string LogoPath = "docs/logo.png";

    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly StubRevertedFileRestoreQueries _restoreQueries = new();
    private readonly CapturingIntegrationEventDispatcher _events = new();

    public HandleAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _restoreQueries.Offer(Offer(FontPath));
        _restoreQueries.Offer(Offer(LogoPath));
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static RevertedFileOffer Offer(string path) => new(
        path,
        "binary",
        1_024,
        new string('a', 64),
        new string('b', 40),
        RevertedFileRestoreFile.RegularMode,
        RestoredBlobId: null,
        FileUrl: null);

    private static IssueBuilder Builder() =>
        new IssueBuilder()
            .WithMonitoredRepositoryId(RepositoryId)
            .WithIssueNumber(IssueNumber)
            .WithVerifiedHeadSha(VerifiedHead)
            .WithGateRevertedPaths([FontPath, LogoPath]);

    private async Task<TIssue> SeedAsync<TIssue>(TIssue issue)
        where TIssue : Issue
    {
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        return issue;
    }

    private Task<Result<bool>> AllowAsync(IssueId id, IReadOnlyList<string> paths, string headSha = VerifiedHead) =>
        new AllowRevertedFiles.Handler(_dbContext, _restoreQueries, _events)
            .HandleAsync(new AllowRevertedFiles.Command(id, paths, headSha), TestContext.Current.CancellationToken);

    private static string ErrorCodeOf(Result<bool> result) =>
        result.ShouldBeOfType<Result<bool>.Failure>().Error.Code;

    [Fact]
    public async Task WhenEveryPathIsOfferedOnTheVerifiedHead_RaisesOneRequestNamingTheBranchHeadAndPaths()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(Builder().Review());

        // Act
        Result<bool> result = await AllowAsync(review.Id, [LogoPath, FontPath, LogoPath]);

        // Assert
        result.ShouldBeOfType<Result<bool>.Success>();
        _events.DispatchedEvents.ShouldBe(
        [
            new AllowRevertedFilesRequested(RepositoryId, IssueNumber, review.BranchName, VerifiedHead, [LogoPath, FontPath]),
        ]);
    }

    [Fact]
    public async Task WhenTheIssueIsUnknown_FailsNotFound()
    {
        // Act
        Result<bool> result = await AllowAsync(IssueId.New(), [FontPath]);

        // Assert
        ErrorCodeOf(result).ShouldBe(IssueErrors.NotFoundCode);
        _events.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheIssueIsNotInReview_FailsWrongState()
    {
        // Arrange
        ChecksPendingIssue checksPending = await SeedAsync(Builder().ChecksPending());

        // Act
        Result<bool> result = await AllowAsync(checksPending.Id, [FontPath]);

        // Assert
        ErrorCodeOf(result).ShouldBe(IssueErrors.WrongStateCode);
        _events.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheHeadIsNotTheVerifiedHead_FailsStaleHead()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(Builder().Review());

        // Act
        Result<bool> result = await AllowAsync(review.Id, [FontPath], headSha: new string('9', 40));

        // Assert
        ErrorCodeOf(result).ShouldBe(IssueErrors.StaleHeadCode);
        _events.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheIssueHasNoVerifiedHead_FailsStaleHead()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(Builder().WithVerifiedHeadSha(null).Review());

        // Act
        Result<bool> result = await AllowAsync(review.Id, [FontPath]);

        // Assert
        ErrorCodeOf(result).ShouldBe(IssueErrors.StaleHeadCode);
    }

    [Fact]
    public async Task WhenARestoreIsPending_FailsRestorePending()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(Builder().Review());
        _restoreQueries.Status = new RevertedFileRestoreStatus.Pending(DateTimeOffset.UnixEpoch, 1);

        // Act
        Result<bool> result = await AllowAsync(review.Id, [FontPath]);

        // Assert
        ErrorCodeOf(result).ShouldBe(IssueErrors.RestorePendingCode);
        _events.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheLastRestoreWasRefused_RaisesTheRequest()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(Builder().Review());
        _restoreQueries.Status = new RevertedFileRestoreStatus.Refused(
            [new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.StaleHead, null)]);

        // Act
        Result<bool> result = await AllowAsync(review.Id, [FontPath]);

        // Assert
        result.ShouldBeOfType<Result<bool>.Success>();
        _events.DispatchedEvents.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WhenAPathIsNotAmongTheGateRevertedPaths_FailsPathNotOffered()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(Builder().WithGateRevertedPaths([FontPath]).Review());

        // Act
        Result<bool> result = await AllowAsync(review.Id, [FontPath, LogoPath]);

        // Assert
        ErrorCodeOf(result).ShouldBe(AllowRevertedFiles.PathNotOfferedCode);
        _events.DispatchedEvents.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenAGateRevertedPathHasNoOffer_FailsPathNotOffered()
    {
        // Arrange
        ReviewIssue review = await SeedAsync(Builder().WithGateRevertedPaths([FontPath, "bin/tool.exe"]).Review());

        // Act
        Result<bool> result = await AllowAsync(review.Id, ["bin/tool.exe"]);

        // Assert
        ErrorCodeOf(result).ShouldBe(AllowRevertedFiles.PathNotOfferedCode);
    }
}
