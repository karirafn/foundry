using System.Text.Json.Nodes;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Runs;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.Shared;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Features.Verdicts.ReviewVerdictTests.ReviewVerdictSamples;

namespace Foundry.UnitTests.Modules.Workers.Features.Runs.WorkerRunQueriesTests;

public sealed class GetWorkerRunDetailAsync_DependencyScan : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public GetWorkerRunDetailAsync_DependencyScan()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task AReviewRunWithoutScanFacts_ShowsNoDependencyScan()
    {
        // Arrange
        StartingRun starting = StartingRun.Begin(IssueId.New(), WorkerRunId.New(), WorkerRole.Review);
        starting.RecordSuppliedReviewFacts(Facts());
        await SeedAsync(starting);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(starting.Id);

        // Assert
        detail.DependencyScan.ShouldBeNull();
    }

    [Fact]
    public async Task AScannedReviewWithAnAnsweredFinding_ShowsTheFindingWithItsAnswer()
    {
        // Arrange
        SuppliedReviewFacts facts = Facts().WithDependencyScan(new DependencyScanFacts(
            [new ToolScanStatus(DependencyScanTool.Dotnet, ScanStatus.Scanned)],
            [
                new IntroducedFinding(
                    1,
                    DependencyScanTool.Dotnet,
                    "System.Text.Json",
                    ["8.0.0", "8.0.1"],
                    ScanSeverity.High,
                    "https://github.com/advisories/GHSA-hh2w-p6rv-4g7w",
                    ["src/App/App.csproj", "src/Lib/Lib.csproj"]),
            ],
            3));
        CompletedRun completed = await CompleteAsync(facts, Verdict(scanFindings: [ScanAnswer("SF1", "not_exploitable")]));

        // Act
        WorkerRunDetail detail = await GetDetailAsync(completed.Id);

        // Assert
        WorkerRunDependencyScan scan = detail.DependencyScan.ShouldNotBeNull();
        WorkerRunIntroducedFinding finding = scan.Introduced.ShouldHaveSingleItem();
        scan.ShouldSatisfyAllConditions(
            () => scan.Tools.ShouldBe([new WorkerRunScanTool("dotnet", "scanned", FailureReason: null)]),
            () => scan.PreExistingCount.ShouldBe(3),
            () => finding.Id.ShouldBe("SF1"),
            () => finding.Severity.ShouldBe("High"),
            () => finding.PackageId.ShouldBe("System.Text.Json"),
            () => finding.ResolvedVersions.ShouldBe(["8.0.0", "8.0.1"]),
            () => finding.AdvisoryUrl.ShouldBe("https://github.com/advisories/GHSA-hh2w-p6rv-4g7w"),
            () => finding.Projects.ShouldBe(["src/App/App.csproj", "src/Lib/Lib.csproj"]),
            () => finding.Answer.ShouldBe(
                new ReviewScanFindingAnswer("SF1", ScanFindingDisposition.NotExploitable, "Not reached.")));
    }

    [Fact]
    public async Task AFindingTheVerdictLeftUnanswered_ShowsNoAnswer()
    {
        // Arrange
        SuppliedReviewFacts facts = Facts().WithDependencyScan(ScanIntroducing(2));
        CompletedRun completed = await CompleteAsync(facts, Verdict(scanFindings: [ScanAnswer("SF2", "blocking")]));

        // Act
        WorkerRunDetail detail = await GetDetailAsync(completed.Id);

        // Assert
        IReadOnlyList<WorkerRunIntroducedFinding> introduced = detail.DependencyScan.ShouldNotBeNull().Introduced;
        introduced.ShouldSatisfyAllConditions(
            () => introduced.Select(finding => finding.Id).ShouldBe(["SF1", "SF2"]),
            () => introduced[0].Answer.ShouldBeNull(),
            () => introduced[1].Answer.ShouldNotBeNull().Disposition.ShouldBe(ScanFindingDisposition.Blocking));
    }

    [Fact]
    public async Task AScannedReviewWithoutAVerdict_ShowsItsFindingsWithoutAnswers()
    {
        // Arrange
        StartingRun starting = StartingRun.Begin(IssueId.New(), WorkerRunId.New(), WorkerRole.Review);
        starting.RecordSuppliedReviewFacts(Facts().WithDependencyScan(ScanIntroducing(1)));
        await SeedAsync(starting);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(starting.Id);

        // Assert
        detail.DependencyScan.ShouldNotBeNull().Introduced.ShouldHaveSingleItem().Answer.ShouldBeNull();
    }

    [Theory]
    [InlineData(ScanFailureReason.Restore, "restore")]
    [InlineData(ScanFailureReason.ToolError, "tool_error")]
    [InlineData(ScanFailureReason.MalformedOutput, "malformed_output")]
    [InlineData(ScanFailureReason.Timeout, "timeout")]
    public async Task AFailedTool_ShowsItsStatusAndReason(ScanFailureReason reason, string expected)
    {
        // Arrange
        StartingRun starting = StartingRun.Begin(IssueId.New(), WorkerRunId.New(), WorkerRole.Review);
        starting.RecordSuppliedReviewFacts(Facts().WithDependencyScan(DependencyScanFacts.Failed(reason)));
        await SeedAsync(starting);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(starting.Id);

        // Assert
        detail.DependencyScan.ShouldNotBeNull().Tools.ShouldBe(
        [
            new WorkerRunScanTool("dotnet", "failed", expected),
            new WorkerRunScanTool("npm", "failed", expected),
        ]);
    }

    [Theory]
    [InlineData("scanned")]
    [InlineData("unchanged")]
    [InlineData("not_applicable")]
    public async Task APassingTool_ShowsItsStatusWithoutAReason(string expected)
    {
        // Arrange
        ScanStatus status = expected switch
        {
            "scanned" => ScanStatus.Scanned,
            "unchanged" => ScanStatus.Unchanged,
            _ => ScanStatus.NotApplicable,
        };
        StartingRun starting = StartingRun.Begin(IssueId.New(), WorkerRunId.New(), WorkerRole.Review);
        starting.RecordSuppliedReviewFacts(Facts().WithDependencyScan(
            new DependencyScanFacts([new ToolScanStatus(DependencyScanTool.Dotnet, status)], [], 0)));
        await SeedAsync(starting);

        // Act
        WorkerRunDetail detail = await GetDetailAsync(starting.Id);

        // Assert
        detail.DependencyScan.ShouldNotBeNull().Tools.ShouldHaveSingleItem()
            .ShouldBe(new WorkerRunScanTool("dotnet", expected, FailureReason: null));
    }

    private async Task<CompletedRun> CompleteAsync(SuppliedReviewFacts facts, JsonObject verdict)
    {
        StartingRun starting = StartingRun.Begin(IssueId.New(), WorkerRunId.New(), WorkerRole.Review);
        starting.RecordSuppliedReviewFacts(facts);
        ActiveRun active = starting.Activate(ContainerId.From("container-review"), branchName: null, MonitoredRepositoryId.New());
        RecordedReviewVerdict recorded = ReviewVerdict.TryParse(verdict)
            .ShouldNotBeNull()
            .CheckAgainst(facts, PrincipleIds)
            .ToRecorded();
        CompletedRun completed = active.Complete(0, branchName: null, pullRequestUrl: null, reviewVerdict: recorded);
        await SeedAsync(completed);
        return completed;
    }

    private async Task SeedAsync(WorkerRun run)
    {
        _dbContext.Set<WorkerRun>().Add(run);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
    }

    private async Task<WorkerRunDetail> GetDetailAsync(WorkerRunId id)
    {
        WorkerRunQueries sut = new(_dbContext);
        Result<WorkerRunDetail> result = await sut.GetWorkerRunDetailAsync(id.Value, TestContext.Current.CancellationToken);
        return result.ShouldBeOfType<Result<WorkerRunDetail>.Success>().Value;
    }
}
