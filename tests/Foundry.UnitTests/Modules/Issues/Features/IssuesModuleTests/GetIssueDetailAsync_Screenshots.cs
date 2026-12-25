using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.IssuesModuleTests;

public sealed class GetIssueDetailAsync_Screenshots : IAsyncDisposable
{
    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    private static readonly DateTimeOffset Now = new(2026, 11, 26, 10, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly IIssueQueries _sut;

    public GetIssueDetailAsync_Screenshots()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        StubRepositorySlugQueries slugQueries = new();
        slugQueries.AddSlug(RepositoryId, "owner/repo", "github");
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
            new StubRevertedFileRestoreQueries(),
            new NullChecksRunQueries(),
            new NullChecksRunQueries(),
            TimeProvider.System);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private async Task<IssueDetail> SaveAndGetDetailAsync(Issue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        Result<IssueDetail> result = await _sut.GetIssueDetailAsync(issue.Id, TestContext.Current.CancellationToken);
        return result.ShouldBeOfType<Result<IssueDetail>.Success>().Value;
    }

    private static Issue ReadyFromTriage(TriageVerdict.Ready verdict) =>
        new IssueBuilder().WithMonitoredRepositoryId(RepositoryId).TriageInProgress().MarkReady(verdict, [], Now);

    [Fact]
    public async Task WhenTriageRequiredScreenshots_TheTriageDetailCarriesRequiredAndTheReason()
    {
        // Arrange
        Issue issue = ReadyFromTriage(new TriageVerdict.Ready(
            IssueKind.Feature, Now, ImplementDemand.Routine, "none", ScreenshotRequirement.Required, "Adds a settings dialog."));

        // Act
        IssueDetail detail = await SaveAndGetDetailAsync(issue);

        // Assert
        TriageVerdictDetails triage = detail.Triage.ShouldNotBeNull();
        triage.ShouldSatisfyAllConditions(
            () => triage.Screenshots.ShouldBe("required"),
            () => triage.ScreenshotsReason.ShouldBe("Adds a settings dialog."));
    }

    [Fact]
    public async Task WhenTriageOwedNoScreenshots_TheTriageDetailCarriesNoneAndTheReason()
    {
        // Arrange
        Issue issue = ReadyFromTriage(new TriageVerdict.Ready(
            IssueKind.Feature, Now, ImplementDemand.Routine, "none", ScreenshotRequirement.None, "desktop UI, cannot render"));

        // Act
        IssueDetail detail = await SaveAndGetDetailAsync(issue);

        // Assert
        TriageVerdictDetails triage = detail.Triage.ShouldNotBeNull();
        triage.ShouldSatisfyAllConditions(
            () => triage.Screenshots.ShouldBe("none"),
            () => triage.ScreenshotsReason.ShouldBe("desktop UI, cannot render"));
    }

    [Fact]
    public async Task WhenTheVerdictPredatesScreenshots_TheTriageDetailCarriesNoneWithNoReason()
    {
        // Arrange
        Issue issue = ReadyFromTriage(new TriageVerdict.Ready(IssueKind.Feature, Now, ImplementDemand.Routine, "none"));

        // Act
        IssueDetail detail = await SaveAndGetDetailAsync(issue);

        // Assert
        TriageVerdictDetails triage = detail.Triage.ShouldNotBeNull();
        triage.ShouldSatisfyAllConditions(
            () => triage.Screenshots.ShouldBe("none"),
            () => triage.ScreenshotsReason.ShouldBeNull());
    }

    [Fact]
    public async Task WhenTriageAskedQuestions_TheTriageDetailCarriesNoScreenshots()
    {
        // Arrange
        Issue issue = new IssueBuilder().WithMonitoredRepositoryId(RepositoryId).AwaitingInputFromTriage(IssueKind.Feature);

        // Act
        IssueDetail detail = await SaveAndGetDetailAsync(issue);

        // Assert
        TriageVerdictDetails triage = detail.Triage.ShouldNotBeNull();
        triage.ShouldSatisfyAllConditions(
            () => triage.Screenshots.ShouldBeNull(),
            () => triage.ScreenshotsReason.ShouldBeNull());
    }
}
