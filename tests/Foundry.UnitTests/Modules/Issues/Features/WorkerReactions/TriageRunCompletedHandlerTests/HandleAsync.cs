using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features;
using Foundry.Modules.Issues.Features.Claiming;
using Foundry.Modules.Issues.Features.WorkerReactions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.WorkerReactions.TriageRunCompletedHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private static readonly DateTimeOffset DecidedAt = new(2026, 11, 11, 12, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingDomainEventDispatcher _dispatcher;
    private readonly IIntegrationEventHandler<TriageRunCompleted> _sut;

    public HandleAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
        _dispatcher = new CapturingDomainEventDispatcher();
        _sut = new TriageRunCompletedHandler(
            _dbContext,
            new IssuePollQueries(_dbContext, new NullGlobalSettingsQueries()),
            _dispatcher,
            TimeProvider.System,
            NullLogger<TriageRunCompletedHandler>.Instance);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private TriageInProgressIssue Seed(TriageInProgressIssue issue)
    {
        _dbContext.Set<Issue>().Add(issue);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return issue;
    }

    private void SeedBlockedBy(MonitoredRepositoryId repositoryId, int issueNumber, IReadOnlyList<int> blockedBy)
    {
        TriageQueuedIssue other = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithBlockedBy(blockedBy)
            .TriageQueued();
        _dbContext.Set<Issue>().Add(other);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
    }

    private async Task<Issue> ReloadAsync(Issue issue)
    {
        _dbContext.ChangeTracker.Clear();
        Issue? reloaded = await _dbContext.Set<Issue>().FindAsync([issue.Id], TestContext.Current.CancellationToken);
        return reloaded.ShouldNotBeNull();
    }

    [Fact]
    public async Task WhenReady_TheUnclassifiedIssueIsQueuedTriagedWithTheVerdictRecorded()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder()
            .WithWorkerRunId(workerRunId)
            .WithKindClassification(KindClassification.Unclassified)
            .TriageInProgress());

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(triaging.Id.Value, workerRunId, new TriageResult.Ready(TriageKind.Bug, []), DecidedAt),
            CancellationToken.None);

        // Assert
        FreshQueuedIssue queued = (await ReloadAsync(triaging)).ShouldBeOfType<FreshQueuedIssue>();
        queued.ShouldSatisfyAllConditions(
            () => queued.KindClassification.ShouldBe(new KindClassification.Triaged(IssueKind.Bug)),
            () => queued.TriageVerdict.ShouldBe(new TriageVerdict.Ready(IssueKind.Bug, DecidedAt)),
            () => _dispatcher.DispatchedEvents.OfType<IssueQueued>().ShouldHaveSingleItem());
    }

    [Fact]
    public async Task WhenReadyWithADemand_TheRecordedVerdictCarriesTheDemandAndReason()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder().WithWorkerRunId(workerRunId).TriageInProgress());

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.Ready(TriageKind.Documentation, [], ImplementDemand.Routine, "none"),
                DecidedAt),
            CancellationToken.None);

        // Assert
        TriageVerdict.Ready verdict = (await ReloadAsync(triaging)).TriageVerdict.ShouldBeOfType<TriageVerdict.Ready>();
        verdict.ShouldSatisfyAllConditions(
            () => verdict.Demand.ShouldBe(ImplementDemand.Routine),
            () => verdict.DemandReason.ShouldBe("none"));
    }

    [Fact]
    public async Task WhenReadyRequiringScreenshots_TheRecordedVerdictCarriesTheRequirementAndReason()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder().WithWorkerRunId(workerRunId).TriageInProgress());

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.Ready(
                    TriageKind.Feature, [], ImplementDemand.Routine, "none", ScreenshotRequirement.Required, "Adds a dialog."),
                DecidedAt),
            CancellationToken.None);

        // Assert
        TriageVerdict.Ready verdict = (await ReloadAsync(triaging)).TriageVerdict.ShouldBeOfType<TriageVerdict.Ready>();
        verdict.ShouldSatisfyAllConditions(
            () => verdict.Screenshots.ShouldBe(ScreenshotRequirement.Required),
            () => verdict.ScreenshotsReason.ShouldBe("Adds a dialog."));
    }

    [Fact]
    public async Task WhenReadyWithDescriptionItems_TheRecordedVerdictCarriesThemInOrder()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder().WithWorkerRunId(workerRunId).TriageInProgress());

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.Ready(
                    TriageKind.Feature,
                    [],
                    ImplementDemand.Routine,
                    "none",
                    ScreenshotRequirement.None,
                    "none",
                    ["The post-merge steps under Notes.", "The commands run (AC 8)."]),
                DecidedAt),
            CancellationToken.None);

        // Assert
        (await ReloadAsync(triaging)).TriageVerdict.ShouldBeOfType<TriageVerdict.Ready>().DescriptionItems
            .ShouldBe(["The post-merge steps under Notes.", "The commands run (AC 8)."]);
    }

    [Fact]
    public async Task WhenReadyWithOpenBlockers_TheIssueIsBlocked()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder()
            .WithWorkerRunId(workerRunId)
            .WithBlockedBy([5])
            .TriageInProgress());

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(triaging.Id.Value, workerRunId, new TriageResult.Ready(TriageKind.Feature, []), DecidedAt),
            CancellationToken.None);

        // Assert
        (await ReloadAsync(triaging)).ShouldBeOfType<BlockedIssue>().BlockedBy.ShouldBe([5]);
    }

    [Fact]
    public async Task WhenNeedsInput_TheIssueAwaitsInputToRetriage()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder().WithWorkerRunId(workerRunId).TriageInProgress());
        IReadOnlyList<InputQuestion> questions = [new InputQuestion.Legacy("Which endpoint?", "Two match.", "The v2 one.")];

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.NeedsInput(TriageKind.Feature, questions, []),
                DecidedAt),
            CancellationToken.None);

        // Assert
        AwaitingInputIssue awaiting = (await ReloadAsync(triaging)).ShouldBeOfType<AwaitingInputIssue>();
        awaiting.ShouldSatisfyAllConditions(
            () => awaiting.ResumeTarget.ShouldBeOfType<ResumeTarget.Retriage>(),
            () => awaiting.Questions.ShouldBe(questions),
            () => awaiting.TriageVerdict.ShouldBeOfType<TriageVerdict.NeedsInput>().Questions.ShouldBe(questions),
            () => _dispatcher.DispatchedEvents.OfType<IssueAwaitingInput>().ShouldHaveSingleItem());
    }

    [Fact]
    public async Task WhenReadyWithDecisions_TheQueuedIssueLogsThemAsADecidedRound()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder().WithWorkerRunId(workerRunId).TriageInProgress());
        TriageDecision decision = TriageDecisionBuilder.Build();

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(triaging.Id.Value, workerRunId, new TriageResult.Ready(TriageKind.Bug, [decision]), DecidedAt),
            CancellationToken.None);

        // Assert
        FreshQueuedIssue queued = (await ReloadAsync(triaging)).ShouldBeOfType<FreshQueuedIssue>();
        queued.ShouldSatisfyAllConditions(
            () => queued.Clarifications.ShouldBe([Clarification.Decide([decision], DecidedAt)]),
            () => queued.OpenClarification.ShouldBeNull());
    }

    [Fact]
    public async Task WhenReadyWithDecisionsAndOpenBlockers_TheBlockedIssueLogsTheDecidedRound()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder()
            .WithWorkerRunId(workerRunId)
            .WithBlockedBy([5])
            .TriageInProgress());
        TriageDecision decision = TriageDecisionBuilder.Build();

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(triaging.Id.Value, workerRunId, new TriageResult.Ready(TriageKind.Feature, [decision]), DecidedAt),
            CancellationToken.None);

        // Assert
        (await ReloadAsync(triaging)).ShouldBeOfType<BlockedIssue>()
            .Clarifications.ShouldBe([Clarification.Decide([decision], DecidedAt)]);
    }

    [Fact]
    public async Task WhenReadyWithoutDecisions_TheLogStaysEmpty()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder().WithWorkerRunId(workerRunId).TriageInProgress());

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(triaging.Id.Value, workerRunId, new TriageResult.Ready(TriageKind.Bug, []), DecidedAt),
            CancellationToken.None);

        // Assert
        (await ReloadAsync(triaging)).Clarifications.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenNeedsInputWithDecisions_TheOpenRoundCarriesThem()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder().WithWorkerRunId(workerRunId).TriageInProgress());
        IReadOnlyList<InputQuestion> questions = [StructuredQuestionBuilder.Build()];
        TriageDecision decision = TriageDecisionBuilder.Build(ground: TriageDecisionGround.ImplementationDetail);

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.NeedsInput(TriageKind.Feature, questions, [decision]),
                DecidedAt),
            CancellationToken.None);

        // Assert
        AwaitingInputIssue awaiting = (await ReloadAsync(triaging)).ShouldBeOfType<AwaitingInputIssue>();
        awaiting.ShouldSatisfyAllConditions(
            () => awaiting.Clarifications.ShouldHaveSingleItem(),
            () => awaiting.OpenClarification.ShouldNotBeNull().Questions.ShouldBe(questions),
            () => awaiting.OpenClarification!.Decisions.ShouldBe([decision]));
    }

    [Fact]
    public async Task WhenBlockedWithoutACycle_TheIssueWaitsUntriagedAndTheBlockersAreNamed()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder()
            .WithWorkerRunId(workerRunId)
            .WithIssueNumber(10)
            .TriageInProgress());
        TriageBlocker blocker = new(15, "Needs its schema.");

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.Blocked(TriageKind.Feature, [blocker]),
                DecidedAt),
            CancellationToken.None);

        // Assert
        TriageBlockedIssue blocked = (await ReloadAsync(triaging)).ShouldBeOfType<TriageBlockedIssue>();
        blocked.ShouldSatisfyAllConditions(
            () => blocked.BlockedBy.ShouldBe([15]),
            () => _dispatcher.DispatchedEvents.OfType<TriageBlockersNamed>().ShouldHaveSingleItem().Blockers.ShouldBe([blocker]));
    }

    [Fact]
    public async Task WhenTheResultNamesMoreBlockersThanAVerdictAllows_TheIssueFailsTriageAsAnInvalidVerdict()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder()
            .WithWorkerRunId(workerRunId)
            .WithIssueNumber(10)
            .TriageInProgress());
        TriageBlocker[] blockers = [.. Enumerable.Range(100, 51).Select(number => new TriageBlocker(number, "Needs it."))];

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(triaging.Id.Value, workerRunId, new TriageResult.Blocked(TriageKind.Feature, blockers), DecidedAt),
            CancellationToken.None);

        // Assert
        TriageFailedIssue failed = (await ReloadAsync(triaging)).ShouldBeOfType<TriageFailedIssue>();
        failed.ShouldSatisfyAllConditions(
            () => failed.FailureCategory.ShouldBe(FailureCategory.VerdictInvalid),
            () => failed.FailedAt.ShouldBe(DecidedAt),
            () => _dispatcher.DispatchedEvents.OfType<TriageBlockersNamed>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenABlockersReasonIsBlank_TheIssueFailsTriageAsAnInvalidVerdict()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder()
            .WithWorkerRunId(workerRunId)
            .WithIssueNumber(10)
            .TriageInProgress());

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.Blocked(TriageKind.Feature, [new TriageBlocker(15, "  ")]),
                DecidedAt),
            CancellationToken.None);

        // Assert
        TriageFailedIssue failed = (await ReloadAsync(triaging)).ShouldBeOfType<TriageFailedIssue>();
        failed.ShouldSatisfyAllConditions(
            () => failed.FailureCategory.ShouldBe(FailureCategory.VerdictInvalid),
            () => _dispatcher.DispatchedEvents.OfType<TriageBlockersNamed>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenOnlyTheSecondNamedBlockerClosesACycle_TheIssueFailsOnThatCycle()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithWorkerRunId(workerRunId)
            .WithIssueNumber(10)
            .TriageInProgress());
        SeedBlockedBy(repositoryId, issueNumber: 20, blockedBy: [10]);

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.Blocked(
                    TriageKind.Feature,
                    [new TriageBlocker(15, "Needs its schema."), new TriageBlocker(20, "Needs its client.")]),
                DecidedAt),
            CancellationToken.None);

        // Assert
        TriageFailedIssue failed = (await ReloadAsync(triaging)).ShouldBeOfType<TriageFailedIssue>();
        failed.ShouldSatisfyAllConditions(
            () => failed.FailureCategory.ShouldBe(FailureCategory.BlockerCycle),
            () => failed.FailedAt.ShouldBe(DecidedAt),
            () => failed.FailureReason.ShouldContain("#20"),
            () => _dispatcher.DispatchedEvents.OfType<TriageBlockersNamed>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenSeveralNamedBlockersCloseACycle_TheFirstInVerdictOrderIsReported()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithWorkerRunId(workerRunId)
            .WithIssueNumber(10)
            .TriageInProgress());
        SeedBlockedBy(repositoryId, issueNumber: 20, blockedBy: [10]);
        SeedBlockedBy(repositoryId, issueNumber: 30, blockedBy: [10]);

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.Blocked(
                    TriageKind.Feature,
                    [new TriageBlocker(30, "Needs its client."), new TriageBlocker(20, "Needs its schema.")]),
                DecidedAt),
            CancellationToken.None);

        // Assert
        TriageFailedIssue failed = (await ReloadAsync(triaging)).ShouldBeOfType<TriageFailedIssue>();
        failed.FailureReason.ShouldContain("#30");
    }

    [Fact]
    public async Task WhenANamedBlockerIsTheIssueItself_TheIssueFailsOnThatCycle()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder()
            .WithWorkerRunId(workerRunId)
            .WithIssueNumber(10)
            .TriageInProgress());

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.Blocked(TriageKind.Feature, [new TriageBlocker(10, "Needs itself.")]),
                DecidedAt),
            CancellationToken.None);

        // Assert
        TriageFailedIssue failed = (await ReloadAsync(triaging)).ShouldBeOfType<TriageFailedIssue>();
        failed.ShouldSatisfyAllConditions(
            () => failed.FailureCategory.ShouldBe(FailureCategory.BlockerCycle),
            () => failed.FailureReason.ShouldContain("#10 → #10"),
            () => _dispatcher.DispatchedEvents.OfType<TriageBlockersNamed>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenANamedBlockerReachesTheIssueThroughSeveralStoredIssues_TheIssueFailsOnTheWholeCycle()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithWorkerRunId(workerRunId)
            .WithIssueNumber(10)
            .TriageInProgress());
        SeedBlockedBy(repositoryId, issueNumber: 20, blockedBy: [30]);
        SeedBlockedBy(repositoryId, issueNumber: 30, blockedBy: [10]);

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.Blocked(TriageKind.Feature, [new TriageBlocker(20, "Needs its client.")]),
                DecidedAt),
            CancellationToken.None);

        // Assert
        TriageFailedIssue failed = (await ReloadAsync(triaging)).ShouldBeOfType<TriageFailedIssue>();
        failed.FailureReason.ShouldContain("#10 → #20 → #30 → #10");
    }

    [Fact]
    public async Task WhenANamedBlockerIsAlreadyRecorded_TheBlockersAreMergedWithoutDuplicates()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder()
            .WithWorkerRunId(workerRunId)
            .WithIssueNumber(10)
            .WithBlockedBy([5, 15])
            .TriageInProgress());

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.Blocked(TriageKind.Feature, [new TriageBlocker(15, "Needs its schema.")]),
                DecidedAt),
            CancellationToken.None);

        // Assert
        (await ReloadAsync(triaging)).ShouldBeOfType<TriageBlockedIssue>().BlockedBy.ShouldBe([15, 5]);
    }

    [Fact]
    public async Task WhenTheIssueIsNoLongerInTriage_NothingHappens()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        FreshQueuedIssue queued = new IssueBuilder().FreshQueued();
        _dbContext.Set<Issue>().Add(queued);
        await _dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        _dbContext.ChangeTracker.Clear();

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(queued.Id.Value, workerRunId, new TriageResult.Ready(TriageKind.Bug, []), DecidedAt),
            CancellationToken.None);

        // Assert
        Issue reloaded = await ReloadAsync(queued);
        reloaded.ShouldSatisfyAllConditions(
            () => reloaded.ShouldBeOfType<FreshQueuedIssue>(),
            () => reloaded.TriageVerdict.ShouldBeNull(),
            () => _dispatcher.DispatchedEvents.ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenTheRunIdIsStale_NothingHappens()
    {
        // Arrange
        TriageInProgressIssue triaging = Seed(new IssueBuilder().WithWorkerRunId(WorkerRunId.New()).TriageInProgress());

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(triaging.Id.Value, WorkerRunId.New(), new TriageResult.Ready(TriageKind.Bug, []), DecidedAt),
            CancellationToken.None);

        // Assert
        (await ReloadAsync(triaging)).ShouldBeOfType<TriageInProgressIssue>();
    }

    [Fact]
    public async Task WhenTheRunCarriesTheSpecHashItWasDispatchedWith_TheIssueRecordsItAsItsTriagedSpecHash()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder().WithWorkerRunId(workerRunId).TriageInProgress());

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.Ready(TriageKind.Feature, []),
                DecidedAt,
                SpecHashFixtures.Other),
            CancellationToken.None);

        // Assert
        (await ReloadAsync(triaging)).TriagedSpecHash.ShouldBe(SpecHashFixtures.Other);
    }

    [Fact]
    public async Task WhenABlockedVerdictCarriesTheSpecHash_TheTriageBlockedIssueRecordsIt()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder().WithWorkerRunId(workerRunId).TriageInProgress());

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.Blocked(TriageKind.Feature, [new TriageBlocker(42, "Needs the API first.")]),
                DecidedAt,
                SpecHashFixtures.Other),
            CancellationToken.None);

        // Assert
        Issue reloaded = await ReloadAsync(triaging);
        reloaded.ShouldSatisfyAllConditions(
            () => reloaded.ShouldBeOfType<TriageBlockedIssue>(),
            () => reloaded.TriagedSpecHash.ShouldBe(SpecHashFixtures.Other));
    }

    [Fact]
    public async Task WhenTheRunRecordedNoSpecHash_TheIssueHasNone()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        TriageInProgressIssue triaging = Seed(new IssueBuilder().WithWorkerRunId(workerRunId).TriageInProgress());

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(triaging.Id.Value, workerRunId, new TriageResult.Ready(TriageKind.Feature, []), DecidedAt),
            CancellationToken.None);

        // Assert
        (await ReloadAsync(triaging)).TriagedSpecHash.ShouldBeNull();
    }

    [Fact]
    public async Task WhenReadyAndTheIssueHoldsOpenWork_ASpecChangedRevisionIsQueuedOnItsBranch()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        OpenWork work = OpenWork.Of("feat/7-add-retry", "https://github.com/o/r/pull/9");
        TriageInProgressIssue triaging = Seed(
            TriageQueuedIssue.HoldingOpenWork(new IssueBuilder().TriageQueued(), work, DecidedAt).Claim(workerRunId, DecidedAt));

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(triaging.Id.Value, workerRunId, new TriageResult.Ready(TriageKind.Bug, []), DecidedAt),
            CancellationToken.None);

        // Assert
        RevisionQueuedIssue revision = (await ReloadAsync(triaging)).ShouldBeOfType<RevisionQueuedIssue>();
        revision.ShouldSatisfyAllConditions(
            () => revision.BranchName.ShouldBe(work.BranchName),
            () => revision.PullRequestUrl.ShouldBe(work.PullRequestUrl),
            () => revision.Trigger.ShouldBeOfType<RevisionTrigger.SpecChanged>(),
            () => _dispatcher.DispatchedEvents.OfType<IssueQueued>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenNeedsInputAndTheIssueHoldsOpenWork_AwaitingInputKeepsIt()
    {
        // Arrange
        WorkerRunId workerRunId = WorkerRunId.New();
        OpenWork work = OpenWork.Of("feat/7-add-retry", "https://github.com/o/r/pull/9");
        TriageInProgressIssue triaging = Seed(
            TriageQueuedIssue.HoldingOpenWork(new IssueBuilder().TriageQueued(), work, DecidedAt).Claim(workerRunId, DecidedAt));

        // Act
        await _sut.HandleAsync(
            new TriageRunCompleted(
                triaging.Id.Value,
                workerRunId,
                new TriageResult.NeedsInput(TriageKind.Feature, IssueBuilder.DefaultQuestions, []),
                DecidedAt),
            CancellationToken.None);

        // Assert
        AwaitingInputIssue awaiting = (await ReloadAsync(triaging)).ShouldBeOfType<AwaitingInputIssue>();
        awaiting.ShouldSatisfyAllConditions(
            () => awaiting.ResumeTarget.ShouldBeOfType<ResumeTarget.Retriage>(),
            () => awaiting.OpenWork.ShouldBe(work));
    }
}
