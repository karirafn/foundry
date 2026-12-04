using System.Text.Json;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.Testing;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Persistence.IssueFinishedTests;

public sealed class WhenIssueEntersAState : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;

    public WhenIssueEntersAState()
    {
        _factory = new FoundryWebAppFactory();
        _ = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _factory.DisposeAsync();
    }

    [Fact]
    public async Task WhenItCompletes_WritesIssueFinishedWithTheCompletedOutcome()
    {
        // Arrange
        Issue completed = new IssueBuilder().Completed();

        // Act
        await AddAsync(completed);

        // Assert
        IssueFinished finished = (await ReadFinishedAsync()).ShouldHaveSingleItem();
        (finished.IssueId, finished.Outcome).ShouldBe((completed.Id.Value, IssueFinished.CompletedOutcome));
    }

    [Fact]
    public async Task WhenItCompletes_CarriesTheTimeItEnteredItsTerminalState()
    {
        // Arrange
        Issue completed = new IssueBuilder().Completed();

        // Act
        await AddAsync(completed);

        // Assert
        (await ReadFinishedAsync()).ShouldHaveSingleItem().FinishedAt.ShouldBe(completed.EnteredStateAt);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhenItCompletes_CarriesWhetherItsPullRequestMerged(bool merged)
    {
        // Arrange
        Issue completed = new IssueBuilder().Completed().WithPullRequestMerged(merged);

        // Act
        await AddAsync(completed);

        // Assert
        (await ReadFinishedAsync()).ShouldHaveSingleItem().PullRequestMerged.ShouldBe(merged);
    }

    [Fact]
    public async Task WhenItFailsWithACategoryThatNeverRetries_WritesIssueFinishedWithTheFailedOutcome()
    {
        // Arrange
        Issue failed = new IssueBuilder().WithFailureCategory(FailureCategory.NonZeroExit).Failed();

        // Act
        await AddAsync(failed);

        // Assert
        IssueFinished finished = (await ReadFinishedAsync()).ShouldHaveSingleItem();
        (finished.IssueId, finished.Outcome).ShouldBe((failed.Id.Value, IssueFinished.FailedOutcome));
    }

    [Fact]
    public async Task WhenItFailsWithARetryStillScheduled_WritesNoIssueFinished()
    {
        // Arrange
        Issue failed = new IssueBuilder().WithFailureCategory(FailureCategory.TransientApiError).Failed();

        // Act
        await AddAsync(failed);

        // Assert
        (await ReadFinishedAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenItFailsAfterItsRetriesAreExhausted_WritesIssueFinishedWithTheFailedOutcome()
    {
        // Arrange
        Issue failed = new IssueBuilder().WithFailureCategory(FailureCategory.TransientApiError).Failed();
        await SeedTransientFailedRunsAsync(failed.Id, FailureCategory.TransientApiError.AutomaticRetry!.MaxRetries);

        // Act
        await AddAsync(failed);

        // Assert
        IssueFinished finished = (await ReadFinishedAsync()).ShouldHaveSingleItem();
        (finished.IssueId, finished.Outcome).ShouldBe((failed.Id.Value, IssueFinished.FailedOutcome));
    }

    [Fact]
    public async Task WhenItIsBlocked_WritesNoIssueFinished()
    {
        // Act
        await AddAsync(new IssueBuilder().RevisionBlocked([3]));

        // Assert
        (await ReadFinishedAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenItEntersAnInProgressState_WritesNoIssueFinished()
    {
        // Act
        await AddAsync(new IssueBuilder().InProgress());

        // Assert
        (await ReadFinishedAsync()).ShouldBeEmpty();
    }

    private async Task AddAsync(Issue issue)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext db = scope.ServiceProvider.GetRequiredService<DbContext>();
        db.Add(issue);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task SeedTransientFailedRunsAsync(IssueId issueId, int count)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext db = scope.ServiceProvider.GetRequiredService<DbContext>();

        for (int i = 0; i < count; i++)
        {
            db.Set<WorkerRun>().Add(StartingRun.Begin(issueId, WorkerRunId.New()).Fail(new FailureReason.TransientApiError()));
        }

        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<IReadOnlyList<IssueFinished>> ReadFinishedAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext db = scope.ServiceProvider.GetRequiredService<DbContext>();
        string type = typeof(IssueFinished).AssemblyQualifiedName!;
        List<string> payloads = await db.Set<OutboxMessage>()
            .AsNoTracking()
            .Where(m => m.Type == type)
            .Select(m => m.Payload)
            .ToListAsync(TestContext.Current.CancellationToken);

        return [.. payloads.Select(payload => JsonSerializer.Deserialize<IssueFinished>(payload, OutboxSerializerOptions.Default)!)];
    }
}
