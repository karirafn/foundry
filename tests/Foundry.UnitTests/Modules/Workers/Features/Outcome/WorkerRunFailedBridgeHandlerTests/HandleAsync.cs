using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Shared;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

using DomainWorkerRunFailed = Foundry.Modules.Workers.Domain.Events.WorkerRunFailed;
using IntegrationWorkerRunFailed = Foundry.Modules.Workers.Contracts.WorkerRunFailed;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.WorkerRunFailedBridgeHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;

    public HandleAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();
        _dbContext = new FoundryDbContext(new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(_connection).Options);
        _dbContext.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    [Theory]
    [InlineData("usage_limited", true)]
    [InlineData("provider_unreachable", true)]
    [InlineData("start_interrupted", true)]
    [InlineData("host_interrupted", true)]
    [InlineData("verdict_invalid", false)]
    [InlineData("container_error", false)]
    public async Task WhenAVettingRunFails_PublishesTheVettingFailureWithWhetherItIsAHold(string category, bool isHold)
    {
        // Arrange
        CapturingIntegrationEventDispatcher dispatcher = new();
        WorkerRunFailedBridgeHandler sut = new(_dbContext, dispatcher, TimeProvider.System);
        WorkerRunId workerRunId = WorkerRunId.New();
        Guid suggestionId = Guid.NewGuid();
        Guid vettingId = Guid.NewGuid();
        DomainWorkerRunFailed domainEvent = new(
            workerRunId,
            IssueId: null,
            ReasonDescription: "It failed.",
            Category: category,
            BranchName: null,
            ClaimsIssue: false,
            SuggestionId: suggestionId,
            VettingId: vettingId);

        // Act
        await sut.HandleAsync(domainEvent, CancellationToken.None);

        // Assert
        SuggestionVettingFailed failed = dispatcher.Captured.ShouldHaveSingleItem().ShouldBeOfType<SuggestionVettingFailed>();
        failed.ShouldSatisfyAllConditions(
            () => failed.SuggestionId.ShouldBe(suggestionId),
            () => failed.VettingId.ShouldBe(vettingId),
            () => failed.WorkerRunId.ShouldBe(workerRunId.Value),
            () => failed.Category.ShouldBe(category),
            () => failed.Reason.ShouldBe("It failed."),
            () => failed.IsHold.ShouldBe(isHold));
    }

    [Fact]
    public async Task WhenAVettingRunFails_EndsTheRequestItServedInTheSameSave()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        PendingVetting served = PendingVetting.Request(Guid.NewGuid(), 0, Guid.NewGuid(), DateTimeOffset.UtcNow);
        served.Start(workerRunId);
        PendingVetting other = PendingVetting.Request(Guid.NewGuid(), 0, Guid.NewGuid(), DateTimeOffset.UtcNow);
        _dbContext.Set<PendingVetting>().AddRange(served, other);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();
        WorkerRunFailedBridgeHandler sut = new(_dbContext, new CapturingIntegrationEventDispatcher(), TimeProvider.System);

        // Act
        await sut.HandleAsync(
            new DomainWorkerRunFailed(workerRunId, null, "It failed.", "non_zero_exit", null, false, SuggestionId: served.SuggestionId, VettingId: served.VettingId),
            CancellationToken.None);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Assert
        (await _dbContext.Set<PendingVetting>().SingleAsync(TestContext.Current.CancellationToken)).SuggestionId.ShouldBe(other.SuggestionId);
    }

    private sealed class CapturingIntegrationEventDispatcher : IIntegrationEventDispatcher
    {
        private readonly List<IIntegrationEvent> _captured = [];

        public IReadOnlyList<IIntegrationEvent> Captured => _captured;

        public Task DispatchAsync(IEnumerable<IIntegrationEvent> events, CancellationToken cancellationToken)
        {
            _captured.AddRange(events);
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task WhenDomainEventIsHandled_DispatchesIntegrationEventExactlyOnce()
    {
        // Arrange
        CapturingIntegrationEventDispatcher dispatcher = new();
        WorkerRunFailedBridgeHandler sut = new(_dbContext, dispatcher, TimeProvider.System);
        DomainWorkerRunFailed domainEvent = new(
            WorkerRunId.New(),
            IssueId.New(),
            ReasonDescription: "Container error",
            Category: "container_error",
            BranchName: null);

        // Act
        await sut.HandleAsync(domainEvent, CancellationToken.None);

        // Assert
        dispatcher.Captured.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhenDomainEventIsHandled_DispatchedIntegrationEventHasMatchingWorkerRunId()
    {
        // Arrange
        CapturingIntegrationEventDispatcher dispatcher = new();
        WorkerRunFailedBridgeHandler sut = new(_dbContext, dispatcher, TimeProvider.System);
        WorkerRunId workerRunId = WorkerRunId.New();
        DomainWorkerRunFailed domainEvent = new(
            workerRunId,
            IssueId.New(),
            ReasonDescription: "Container error",
            Category: "container_error",
            BranchName: null);

        // Act
        await sut.HandleAsync(domainEvent, CancellationToken.None);

        // Assert
        IntegrationWorkerRunFailed integrationEvent =
            dispatcher.Captured.ShouldHaveSingleItem()
                .ShouldBeOfType<IntegrationWorkerRunFailed>();
        integrationEvent.WorkerRunId.ShouldBe(workerRunId);
    }

    [Fact]
    public async Task WhenDomainEventIsHandled_DispatchedIntegrationEventHasMatchingIssueId()
    {
        // Arrange
        CapturingIntegrationEventDispatcher dispatcher = new();
        WorkerRunFailedBridgeHandler sut = new(_dbContext, dispatcher, TimeProvider.System);
        IssueId issueId = IssueId.New();
        DomainWorkerRunFailed domainEvent = new(
            WorkerRunId.New(),
            issueId,
            ReasonDescription: "Container error",
            Category: "container_error",
            BranchName: null);

        // Act
        await sut.HandleAsync(domainEvent, CancellationToken.None);

        // Assert
        IntegrationWorkerRunFailed integrationEvent =
            dispatcher.Captured.ShouldHaveSingleItem()
                .ShouldBeOfType<IntegrationWorkerRunFailed>();
        integrationEvent.IssueId.ShouldBe(issueId.Value);
    }

    [Fact]
    public async Task WhenHandledWithNullBranch_DispatchedEventHasNullBranchName()
    {
        // Arrange
        CapturingIntegrationEventDispatcher dispatcher = new();
        WorkerRunFailedBridgeHandler sut = new(_dbContext, dispatcher, TimeProvider.System);
        DomainWorkerRunFailed domainEvent = new(
            WorkerRunId.New(),
            IssueId.New(),
            ReasonDescription: "Container error",
            Category: "container_error",
            BranchName: null);

        // Act
        await sut.HandleAsync(domainEvent, CancellationToken.None);

        // Assert
        IntegrationWorkerRunFailed integrationEvent =
            dispatcher.Captured.ShouldHaveSingleItem()
                .ShouldBeOfType<IntegrationWorkerRunFailed>();
        integrationEvent.BranchName.ShouldBeNull();
    }

    [Fact]
    public async Task WhenHandledWithNonNullBranch_DispatchedEventHasBranchName()
    {
        // Arrange
        CapturingIntegrationEventDispatcher dispatcher = new();
        WorkerRunFailedBridgeHandler sut = new(_dbContext, dispatcher, TimeProvider.System);
        DomainWorkerRunFailed domainEvent = new(
            WorkerRunId.New(),
            IssueId.New(),
            ReasonDescription: "Timed out",
            Category: "timed_out",
            BranchName: "feat/42-partial-work");

        // Act
        await sut.HandleAsync(domainEvent, CancellationToken.None);

        // Assert
        IntegrationWorkerRunFailed integrationEvent =
            dispatcher.Captured.ShouldHaveSingleItem()
                .ShouldBeOfType<IntegrationWorkerRunFailed>();
        integrationEvent.BranchName.ShouldBe("feat/42-partial-work");
    }

    [Fact]
    public async Task WhenDomainEventIsHandled_DispatchedIntegrationEventHasMatchingReasonDescription()
    {
        // Arrange
        CapturingIntegrationEventDispatcher dispatcher = new();
        WorkerRunFailedBridgeHandler sut = new(_dbContext, dispatcher, TimeProvider.System);
        DomainWorkerRunFailed domainEvent = new(
            WorkerRunId.New(),
            IssueId.New(),
            ReasonDescription: "Branch pre-creation failed: 403 Forbidden",
            Category: "container_error",
            BranchName: null);

        // Act
        await sut.HandleAsync(domainEvent, CancellationToken.None);

        // Assert
        IntegrationWorkerRunFailed integrationEvent =
            dispatcher.Captured.ShouldHaveSingleItem()
                .ShouldBeOfType<IntegrationWorkerRunFailed>();
        integrationEvent.ReasonDescription.ShouldBe("Branch pre-creation failed: 403 Forbidden");
    }

    [Fact]
    public async Task WhenDomainEventIsHandled_DispatchedIntegrationEventHasMatchingCategory()
    {
        // Arrange
        CapturingIntegrationEventDispatcher dispatcher = new();
        WorkerRunFailedBridgeHandler sut = new(_dbContext, dispatcher, TimeProvider.System);
        DomainWorkerRunFailed domainEvent = new(
            WorkerRunId.New(),
            IssueId.New(),
            ReasonDescription: "Timed out",
            Category: "timed_out",
            BranchName: null);

        // Act
        await sut.HandleAsync(domainEvent, CancellationToken.None);

        // Assert
        IntegrationWorkerRunFailed integrationEvent =
            dispatcher.Captured.ShouldHaveSingleItem()
                .ShouldBeOfType<IntegrationWorkerRunFailed>();
        integrationEvent.Category.ShouldBe("timed_out");
    }

    [Fact]
    public async Task WhenAPostmortemRunFails_DispatchesPostmortemRunFailedInsteadOfWorkerRunFailed()
    {
        // Arrange
        DateTimeOffset now = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
        IssueId issueId = IssueId.New();
        CapturingIntegrationEventDispatcher dispatcher = new();
        WorkerRunFailedBridgeHandler sut = new(_dbContext, dispatcher, new FixedTimeProvider(now));
        StartingRun starting = StartingRun.BeginForFinishedIssue(
            new FinishedIssueDispatch(
                issueId,
                7,
                "Title",
                "owner/repo",
                new Uri("https://example.test/owner/repo.git"),
                MonitoredRepositoryId.New(),
                new WorkerProvider.GitHub(),
                "https://example.test/api/issues/7",
                [],
                [],
                false),
            WorkerRunId.New(),
            WorkerRole.Postmortem,
            "worker:1",
            new RunModel(demand: null, string.Empty, string.Empty),
            foundryCommit: null);
        starting.Fail(new FailureReason.ContainerError("Docker daemon unreachable"));
        DomainWorkerRunFailed domainEvent = starting.DomainEvents.OfType<DomainWorkerRunFailed>().ShouldHaveSingleItem();

        // Act
        await sut.HandleAsync(domainEvent, CancellationToken.None);

        // Assert
        dispatcher.Captured.ShouldHaveSingleItem().ShouldBe(
            new PostmortemRunFailed(issueId.Value, starting.Id, "container_error", domainEvent.ReasonDescription, now));
    }

    [Fact]
    public async Task WhenARetrospectiveFails_DispatchesRetrospectiveRunFailedForItsAuditInsteadOfWorkerRunFailed()
    {
        // Arrange
        Guid auditId = Guid.NewGuid();
        DateTimeOffset now = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);
        CapturingIntegrationEventDispatcher dispatcher = new();
        WorkerRunFailedBridgeHandler sut = new(_dbContext, dispatcher, new FixedTimeProvider(now));
        StartingRun starting = StartingRun.BeginWithoutIssue(
            auditId,
            WorkerRunId.New(),
            WorkerRole.Retrospective,
            "image:tag",
            new RunModel(demand: null, string.Empty, string.Empty),
            foundryCommit: null);
        starting.Fail(new FailureReason.ContainerError("Audit is not open."));
        DomainWorkerRunFailed domainEvent = starting.DomainEvents.OfType<DomainWorkerRunFailed>().ShouldHaveSingleItem();

        // Act
        await sut.HandleAsync(domainEvent, CancellationToken.None);

        // Assert
        RetrospectiveRunFailed published = dispatcher.Captured.ShouldHaveSingleItem().ShouldBeOfType<RetrospectiveRunFailed>();
        published.ShouldSatisfyAllConditions(
            () => published.AuditId.ShouldBe(auditId),
            () => published.WorkerRunId.ShouldBe(starting.Id),
            () => published.Category.ShouldBe("container_error"),
            () => published.FailedAt.ShouldBe(now));
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
