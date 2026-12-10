using System.Net.Http.Json;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Runs;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Workers.Runs.GetWorkerRunDetailTests;

public sealed class WhenTheTranscriptIsPruned : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenTheTranscriptIsPruned()
    {
        // A plain singleton, so the test drives one sweep without the background timer loop.
        _factory = FoundryWebAppFactory.WithOverrides(services =>
            services.AddSingleton(sp => new RunTranscriptRetentionService(
                sp.GetRequiredService<IServiceScopeFactory>(),
                TimeProvider.System,
                NullLogger<RunTranscriptRetentionService>.Instance)));
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task TheRunDetailStillShowsItsToolErrors()
    {
        // Arrange
        WorkerRunId runId = await SeedRunWithExpiredTranscriptAsync();
        RunTranscriptRetentionService retention = _factory.Services.GetRequiredService<RunTranscriptRetentionService>();
        await retention.TickForTest(TestContext.Current.CancellationToken);

        // Act
        WorkerRunDetail? detail = await _client.GetFromJsonAsync<WorkerRunDetail>(
            new Uri($"/api/workers/runs/{runId.Value}", UriKind.Relative),
            TestContext.Current.CancellationToken);

        // Assert
        bool transcriptKept = await TranscriptExistsAsync(runId);
        WorkerRunToolErrors toolErrors = detail.ShouldNotBeNull().ToolErrors.ShouldNotBeNull();
        toolErrors.ShouldSatisfyAllConditions(
            () => transcriptKept.ShouldBeFalse(),
            () => toolErrors.FailedToolCalls.ShouldBe(new Dictionary<string, int> { ["Bash"] = 2 }),
            () => toolErrors.MissingBinaries.ShouldBe(new Dictionary<string, int> { ["python3"] = 2 }));
    }

    private async Task<WorkerRunId> SeedRunWithExpiredTranscriptAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        ActiveRun active = StartingRun.Begin(IssueId.New(), WorkerRunId.New())
            .Activate(ContainerId.From("container-pruned"), BranchName.From("feat/45-test"), MonitoredRepositoryId.New());
        active.RecordToolErrors(ToolErrorCounts.Create(
            new Dictionary<string, int> { ["Bash"] = 2 },
            new Dictionary<string, int> { ["python3"] = 2 },
            new Dictionary<string, int>()));
        FailedRun failed = active.Fail(new FailureReason.NonZeroExit(1), branchNameOrNull: null);
        DateTimeOffset capturedAt = DateTimeOffset.UtcNow - TimeSpan.FromDays(31);

        dbContext.Set<WorkerRun>().Add(failed);
        dbContext.Set<WorkerRunTranscript>().Add(WorkerRunTranscript.Capture(failed.Id, "transcript", capturedAt));
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);

        return failed.Id;
    }

    private async Task<bool> TranscriptExistsAsync(WorkerRunId runId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();
        return await dbContext.Set<WorkerRunTranscript>()
            .AnyAsync(transcript => transcript.Id == runId, TestContext.Current.CancellationToken);
    }
}
