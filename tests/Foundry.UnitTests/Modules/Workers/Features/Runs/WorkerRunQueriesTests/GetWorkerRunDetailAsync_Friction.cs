using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Runs;
using Foundry.Modules.Workers.Features.Verdicts;
using Foundry.Shared;
using Foundry.UnitTests.Modules.Workers.Domain.Entities.States.PublishingRunTests;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Runs.WorkerRunQueriesTests;

public sealed class GetWorkerRunDetailAsync_Friction : IAsyncDisposable
{
    private const string DoneVerdict =
        """{"outcome":"done","pullRequest":{"summary":"add retry","changes":["Adds retry."],"verification":["dotnet test: passed."]}""";

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public GetWorkerRunDetailAsync_Friction()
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
    public async Task ARunWhoseVerdictReportedFriction_ShowsItsItemsWithTheirSchemaCategories()
    {
        // Arrange
        CompletedRun completed = await SeedCompletedAsync(
            DoneVerdict + ""","friction":[{"category":"missing_tool","note":"No jq in the image."},{"category":"slow_feedback","note":"The build took nine minutes."}]}""");

        // Act
        WorkerRunDetail detail = await GetDetailAsync(completed.Id);

        // Assert
        detail.Friction.ShouldNotBeNull().ShouldBe(
        [
            new WorkerRunFrictionItem("missing_tool", "No jq in the image."),
            new WorkerRunFrictionItem("slow_feedback", "The build took nine minutes."),
        ]);
    }

    [Fact]
    public async Task ARunWhoseVerdictReportedNoFriction_ShowsAnEmptyList()
    {
        // Arrange
        CompletedRun completed = await SeedCompletedAsync(DoneVerdict + ""","friction":[]}""");

        // Act
        WorkerRunDetail detail = await GetDetailAsync(completed.Id);

        // Assert
        detail.Friction.ShouldNotBeNull().ShouldBeEmpty();
    }

    [Fact]
    public async Task ARunWhoseVerdictWasInvalid_ShowsFrictionAsUnknown()
    {
        // Arrange
        CompletedRun completed = await SeedCompletedAsync(DoneVerdict + "}");

        // Act
        WorkerRunDetail detail = await GetDetailAsync(completed.Id);

        // Assert
        detail.Friction.ShouldBeNull();
    }

    private async Task<CompletedRun> SeedCompletedAsync(string structuredOutput)
    {
        RunVerdict verdict = new ImplementVerdictParser().Parse(JsonNode.Parse(structuredOutput)!.AsObject());
        CompletedRun completed = PublishingRunFixture.ActiveRun()
            .Complete(0, PublishingRunFixture.Branch, pullRequestUrl: null, verdict: verdict);

        _dbContext.Set<WorkerRun>().Add(completed);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        return completed;
    }

    private async Task<WorkerRunDetail> GetDetailAsync(WorkerRunId id)
    {
        WorkerRunQueries sut = new(_dbContext);
        Result<WorkerRunDetail> result = await sut.GetWorkerRunDetailAsync(id.Value, TestContext.Current.CancellationToken);
        return result.ShouldBeOfType<Result<WorkerRunDetail>.Success>().Value;
    }
}
