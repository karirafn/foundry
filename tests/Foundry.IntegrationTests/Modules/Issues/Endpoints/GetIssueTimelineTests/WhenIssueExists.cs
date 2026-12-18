using System.Net;
using System.Net.Http.Json;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Issues.Infrastructure;
using Foundry.Shared;
using Foundry.Shared.Infrastructure;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Endpoints.GetIssueTimelineTests;

public sealed class WhenIssueExists : IAsyncDisposable
{
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    public WhenIssueExists()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task ReturnsTheLoggedRoundWithItsRunAndTheRunInFocus()
    {
        // Arrange
        FreshQueuedIssue queued = new IssueBuilder().WithTransitionedAt(Start).FreshQueued();
        WorkerRunId runId = WorkerRunId.New();
        await SeedAsync(queued, queued.Claim(runId, Start.AddMinutes(1)), StartingRun.Begin(queued.Id, runId));

        // Act
        HttpResponseMessage response = await _client.GetAsync(
            new Uri($"/api/issues/{queued.Id.Value}/timeline", UriKind.Relative),
            TestContext.Current.CancellationToken);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        IssueTimeline timeline = (await response.Content.ReadFromJsonAsync<IssueTimeline>(TestContext.Current.CancellationToken))
            .ShouldNotBeNull();
        timeline.ShouldSatisfyAllConditions(
            () => timeline.RecordedSince.ShouldBe(Start),
            () => timeline.TimeBuckets.ShouldBeNull(),
            () => timeline.FocusRunId.ShouldBe(runId.Value),
            () => timeline.Rounds.ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                round => (round.Number, round.Cause, round.Current).ShouldBe((1, TimelineRound.FirstRunCause, true)),
                round => round.Entries.OfType<TimelineEntry.Steps>().ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                    steps => steps.Bucket.ShouldBe("waiting"),
                    steps => steps.Loops.ShouldBe([new TimelineStepLoop([new TimelineStep("queued", null)], 1)])),
                round => round.Entries.OfType<TimelineEntry.Run>().ShouldHaveSingleItem().ShouldSatisfyAllConditions(
                    run => run.WorkerRunId.ShouldBe(runId.Value),
                    run => run.State.ShouldBe("starting"))));
    }

    private async Task SeedAsync(FreshQueuedIssue queued, InProgressIssue claimed, WorkerRun run)
    {
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext db = scope.ServiceProvider.GetRequiredService<DbContext>();
            db.Add(queued);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext db = scope.ServiceProvider.GetRequiredService<DbContext>();
            IDomainEventDispatcher dispatcher = scope.ServiceProvider.GetRequiredService<IDomainEventDispatcher>();
            db.Attach(queued);
            await db.TransitionAsync(queued, claimed, dispatcher, TestContext.Current.CancellationToken);
        }

        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            DbContext db = scope.ServiceProvider.GetRequiredService<DbContext>();
            db.Add(run);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
    }
}
