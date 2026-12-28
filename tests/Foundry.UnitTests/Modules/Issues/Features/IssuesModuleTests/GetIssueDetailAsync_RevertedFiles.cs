using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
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

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

public sealed class GetIssueDetailAsync_RevertedFiles : IAsyncDisposable
{
    private const int IssueNumber = 503;
    private const string FontPath = "src/wwwroot/fonts/Archivo latin.woff2";
    private const string ImagePath = "docs/logo.png";
    private const string VerifiedHead = "4f2c9e1a7b3d5f6e8a0c2b4d6f8e0a1c3b5d7f9e";

    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    private static readonly RevertedFileOffer FontOffer = new(
        FontPath,
        "binary",
        88_000,
        new string('a', 64),
        new string('b', 40),
        RevertedFileRestoreFile.RegularMode,
        RestoredBlobId: null,
        "https://github.com/owner/repo/blob/0123456789abcdef0123456789abcdef01234567/src/wwwroot/fonts/Archivo%20latin.woff2");

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly StubRevertedFileRestoreQueries _restoreQueries = new();
    private readonly IIssueQueries _sut;

    public GetIssueDetailAsync_RevertedFiles()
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
            new NullReviewConflictQueries(),
            new NullRepositoryLifecycleSettingsQueries(),
            new StubPostmortemStatusQueries(),
            new StubPendingPostmortemQueries(),
            _restoreQueries,
            new NullChecksRunQueries(),
            new NullChecksRunQueries(),
            TimeProvider.System);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private static IssueBuilder Builder() =>
        new IssueBuilder()
            .WithMonitoredRepositoryId(RepositoryId)
            .WithIssueNumber(IssueNumber)
            .WithVerifiedHeadSha(VerifiedHead);

    private async Task<IssueDetail> DetailOfAsync(Issue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(issue.Id, TestContext.Current.CancellationToken);
        return result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
    }

    [Fact]
    public async Task WhenReviewIssueHasGateRevertedPathsWithOffers_ServesEachOfferWithoutTheBlobIdentity()
    {
        // Arrange
        _restoreQueries.Offer(FontOffer);

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().WithGateRevertedPaths([FontPath]).Review());

        // Assert
        detail.RevertedFileOffers.ShouldBe(
        [
            new RevertedFileOfferDetails(FontPath, "binary", 88_000, new string('a', 64), FontOffer.FileUrl),
        ]);
        detail.RevertedFileRestore.ShouldBeNull();
    }

    [Fact]
    public async Task WhenReviewIssueHasAGateRevertedPathWorkersCannotOffer_LeavesThatPathOut()
    {
        // Arrange
        _restoreQueries.Offer(FontOffer);

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().WithGateRevertedPaths([ImagePath, FontPath]).Review());

        // Assert
        detail.RevertedFileOffers.Select(offer => offer.Path).ShouldBe([FontPath]);
    }

    [Fact]
    public async Task WhenAPathHasAnOfferButTheGateRevertedNothingThisRound_OffersNothing()
    {
        // Arrange
        _restoreQueries.Offer(FontOffer);

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().Review());

        // Assert
        detail.RevertedFileOffers.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenReviewIssueHasAPendingRestore_ServesPendingWithItsRequestTimeAndFileCount()
    {
        // Arrange
        DateTimeOffset requestedAt = new(2026, 12, 18, 9, 30, 0, TimeSpan.Zero);
        _restoreQueries.Offer(FontOffer);
        _restoreQueries.Status = new RevertedFileRestoreStatus.Pending(requestedAt, 1);

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().WithGateRevertedPaths([FontPath]).Review());

        // Assert
        detail.RevertedFileRestore.ShouldBe(new RevertedFileRestoreDetails.Pending(requestedAt, 1));
    }

    [Fact]
    public async Task WhenReviewIssueHasARefusedRestore_ServesEachReasonAsItsToken()
    {
        // Arrange
        _restoreQueries.Status = new RevertedFileRestoreStatus.Refused(
        [
            new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.BlobUnreachable, FontPath),
            new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.PathChanged, ImagePath),
            new RevertedFileRestoreRefusal(RevertedFileRestoreRefusalReason.StaleHead, null),
        ]);

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().WithGateRevertedPaths([FontPath]).Review());

        // Assert
        detail.RevertedFileRestore.ShouldBe(new RevertedFileRestoreDetails.Refused(
        [
            new RevertedFileRestoreReasonDetails("blob_unreachable", FontPath),
            new RevertedFileRestoreReasonDetails("path_changed", ImagePath),
            new RevertedFileRestoreReasonDetails("stale_head", null),
        ]));
    }

    [Fact]
    public async Task WhenReviewIssueHasAFailedRestore_ServesFailedWithNoReasons()
    {
        // Arrange
        _restoreQueries.Status = new RevertedFileRestoreStatus.Failed("The provider timed out.");

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().WithGateRevertedPaths([FontPath]).Review());

        // Assert
        detail.RevertedFileRestore.ShouldBe(new RevertedFileRestoreDetails.Failed([]));
    }

    [Fact]
    public async Task WhenIssueIsNotInReview_ServesNoOffersAndNoRestore()
    {
        // Arrange
        _restoreQueries.Offer(FontOffer);
        _restoreQueries.Status = new RevertedFileRestoreStatus.Pending(DateTimeOffset.UnixEpoch, 1);

        // Act
        IssueDetail detail = await DetailOfAsync(Builder().WithGateRevertedPaths([FontPath]).ChecksPending());

        // Assert
        detail.ShouldSatisfyAllConditions(
            () => detail.RevertedFileOffers.ShouldBeEmpty(),
            () => detail.RevertedFileRestore.ShouldBeNull());
    }

    [Fact]
    public async Task WhenIssueIsInReview_ServesItsVerifiedHead()
    {
        // Act
        IssueDetail detail = await DetailOfAsync(Builder().Review());

        // Assert
        detail.StateDetails.ShouldNotBeNull().VerifiedHeadSha.ShouldBe(VerifiedHead);
    }

    [Fact]
    public async Task WhenIssueIsNotInReview_ServesNoVerifiedHead()
    {
        // Act
        IssueDetail detail = await DetailOfAsync(Builder().ChecksPending());

        // Assert
        detail.StateDetails.ShouldNotBeNull().VerifiedHeadSha.ShouldBeNull();
    }
}
