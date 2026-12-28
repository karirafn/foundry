using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.ProviderReactions;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.ProviderReactions.ChecksVerdictResolvedHandlerTests;

public sealed class HandleAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly CapturingDomainEventDispatcher _dispatcher;
    private readonly CapturingLogger<ChecksVerdictResolvedHandler> _logger = new();
    private readonly IIntegrationEventHandler<ChecksVerdictResolved> _sut;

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
        _sut = new ChecksVerdictResolvedHandler(
            _dbContext,
            _dispatcher,
            TimeProvider.System,
            _logger);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private const string VerifiedHead = "9e8d7c6b5a4f3e2d1c0b9a8f7e6d5c4b3a291807";

    private static readonly IReadOnlyList<FailingCheck> DefaultFailingChecks =
    [
        new FailingCheck("ci/build", "FAILURE", "https://github.com/owner/repo/actions/runs/1"),
    ];

    private ChecksPendingIssue SeedChecksPendingIssue(
        MonitoredRepositoryId repositoryId,
        int issueNumber = 1,
        DateTimeOffset? feedbackCutoffAt = null,
        bool markedReady = false)
    {
        ChecksPendingIssue checksPending = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithBranchName("feat/1-test-issue")
            .WithPullRequestUrl("https://github.com/owner/repo/pull/10")
            .WithFeedbackCutoffAt(feedbackCutoffAt ?? new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero))
            .ChecksPending();
        if (markedReady)
        {
            checksPending.MarkedReady();
        }

        _dbContext.Set<Issue>().Add(checksPending);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return checksPending;
    }

    private ChecksPendingIssue SeedChecksPendingIssueAtFixCap(
        MonitoredRepositoryId repositoryId,
        int issueNumber = 1,
        bool markedReady = false)
    {
        // Delegate to ChecksPendingAtCap() — the canonical builder terminal that reaches the cap state
        // via the same production path as integration tests, avoiding divergence.
        ChecksPendingIssue checksPending = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .WithBranchName("feat/1-test-issue")
            .WithPullRequestUrl("https://github.com/owner/repo/pull/10")
            .WithFailingChecks(DefaultFailingChecks)
            .ChecksPendingAtCap();
        if (markedReady)
        {
            checksPending.MarkedReady();
        }

        _dbContext.Set<Issue>().Add(checksPending);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return checksPending;
    }

    private FreshQueuedIssue SeedQueuedIssue(MonitoredRepositoryId repositoryId, int issueNumber = 2)
    {
        FreshQueuedIssue queued = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .FreshQueued();
        _dbContext.Set<Issue>().Add(queued);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return queued;
    }

    private ReviewIssue SeedReviewIssue(MonitoredRepositoryId repositoryId, int issueNumber = 3)
    {
        ReviewIssue review = new IssueBuilder()
            .WithMonitoredRepositoryId(repositoryId)
            .WithIssueNumber(issueNumber)
            .Review();
        _dbContext.Set<Issue>().Add(review);
        _dbContext.SaveChanges();
        _dbContext.ChangeTracker.Clear();
        return review;
    }

    [Fact]
    public async Task WhenChecksPendingAndOutcomePassed_TransitionsToRebasePendingBeforeReady()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssue(repositoryId, issueNumber: 1);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: "passed",
            FailingChecks: [],
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        RebasePendingIssue rebasePending = issue.ShouldBeOfType<RebasePendingIssue>();
        rebasePending.ShouldSatisfyAllConditions(
            () => rebasePending.Reason.ShouldBeOfType<RebasePendingReason.BeforeReady>(),
            () => rebasePending.ChecksOutcome.ShouldBeOfType<ChecksOutcome.Passed>());
    }

    [Fact]
    public async Task WhenChecksPendingAndOutcomeNoneDetected_TransitionsToRebasePendingBeforeReadyWithNoneDetected()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssue(repositoryId, issueNumber: 1);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: "none_detected",
            FailingChecks: [],
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        RebasePendingIssue rebasePending = issue.ShouldBeOfType<RebasePendingIssue>();
        rebasePending.ShouldSatisfyAllConditions(
            () => rebasePending.Reason.ShouldBeOfType<RebasePendingReason.BeforeReady>(),
            () => rebasePending.ChecksOutcome.ShouldBeOfType<ChecksOutcome.NoneDetected>());
    }

    [Fact]
    public async Task WhenChecksPendingAndOutcomeUnfinished_TransitionsToReviewIssueWithUnfinished()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssue(repositoryId, issueNumber: 1, markedReady: true);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: "unfinished",
            FailingChecks: [],
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        ReviewIssue reviewIssue = issue.ShouldBeOfType<ReviewIssue>();
        reviewIssue.ChecksOutcome.ShouldBeOfType<ChecksOutcome.Unfinished>();
    }

    [Fact]
    public async Task WhenChecksPendingResolvesToReviewOnAnUnmarkedPullRequest_TransitionsToMarkReadyPendingAndLogsIt()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        ChecksPendingIssue seeded = SeedChecksPendingIssue(repositoryId, issueNumber: 1);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: "unfinished",
            FailingChecks: [],
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        IssueStepTransition row = await TransitionLogReader.LastAsync(_dbContext, seeded.Id);
        issue.ShouldSatisfyAllConditions(
            () => issue.ShouldBeOfType<MarkReadyPendingIssue>().ChecksOutcome.ShouldBeOfType<ChecksOutcome.Unfinished>(),
            () => row.State.ShouldBe("mark_ready_pending"),
            () => _dispatcher.DispatchedEvents.OfType<IssueMarkReadyPending>().ShouldHaveSingleItem(),
            () => _dispatcher.DispatchedEvents.OfType<IssueInReview>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenChecksPendingAndOutcomeStillFailingAndUnderCap_TransitionsToRevisionQueued()
    {
        // Arrange — ChecksFixAttempts = 0 (below ChecksMaxFixPushes = 2)
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssue(repositoryId, issueNumber: 1);

        IReadOnlyList<FailingCheck> failingChecks =
        [
            new FailingCheck("ci/build", "FAILURE", "https://github.com/owner/repo/actions/runs/1"),
            new FailingCheck("ci/lint", "FAILURE", null),
        ];

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: "still_failing",
            FailingChecks: failingChecks,
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert — should dispatch a fix run, not go to review
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        RevisionQueuedIssue revisionQueued = issue.ShouldBeOfType<RevisionQueuedIssue>();
        RevisionTrigger.FailedChecks trigger = revisionQueued.Trigger.ShouldBeOfType<RevisionTrigger.FailedChecks>();
        trigger.ShouldSatisfyAllConditions(
            () => trigger.FailingChecks.Count.ShouldBe(2),
            () => trigger.FailingChecks[0].Name.ShouldBe("ci/build"),
            () => trigger.FailingChecks[1].Name.ShouldBe("ci/lint"));
        revisionQueued.ChecksFixAttempts.ShouldBe(1);
    }

    [Fact]
    public async Task WhenChecksPendingAndOutcomeStillFailingAndAtCap_TransitionsToReviewIssueWithFailingChecks()
    {
        // Arrange — ChecksFixAttempts = 2 (at ChecksMaxFixPushes cap)
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssueAtFixCap(repositoryId, issueNumber: 1, markedReady: true);

        IReadOnlyList<FailingCheck> failingChecks =
        [
            new FailingCheck("ci/build", "FAILURE", "https://github.com/owner/repo/actions/runs/1"),
            new FailingCheck("ci/lint", "FAILURE", null),
        ];

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: "still_failing",
            FailingChecks: failingChecks,
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert — cap reached, transitions to ReviewIssue with StillFailing outcome
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        ReviewIssue reviewIssue = issue.ShouldBeOfType<ReviewIssue>();
        ChecksOutcome.StillFailing stillFailing = reviewIssue.ChecksOutcome.ShouldBeOfType<ChecksOutcome.StillFailing>();
        stillFailing.FailingChecks.Count.ShouldBe(2);
        stillFailing.FailingChecks[0].Name.ShouldBe("ci/build");
        stillFailing.FailingChecks[1].Name.ShouldBe("ci/lint");
    }

    [Fact]
    public async Task WhenChecksPendingAndOutcomeInfrastructureFailed_TransitionsToReviewIssueWithInfrastructureFailed()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssue(repositoryId, issueNumber: 1, markedReady: true);
        FailingCheck failingCheck = new(
            "build", "ci_quota_exceeded", "https://gitlab.com/group/project/-/jobs/1", IsInfrastructureFailure: true);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: "infrastructure_failed",
            FailingChecks: [failingCheck],
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<ReviewIssue>().ChecksOutcome
            .ShouldBeOfType<ChecksOutcome.InfrastructureFailed>().FailingChecks.ShouldBe([failingCheck]);
    }

    [Fact]
    public async Task WhenChecksPendingAndOutcomeStillFailingWithNoNamedCheckAndUnderCap_TransitionsToReviewIssueWithEmptyFailingChecks()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssue(repositoryId, issueNumber: 1, markedReady: true);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: "still_failing",
            FailingChecks: [],
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        ReviewIssue reviewIssue = issue.ShouldBeOfType<ReviewIssue>();
        ChecksOutcome.StillFailing stillFailing = reviewIssue.ChecksOutcome.ShouldBeOfType<ChecksOutcome.StillFailing>();
        stillFailing.FailingChecks.ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenStillFailingNamesNoCheck_LogsInformationNamingRepositoryAndIssue()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssue(repositoryId, issueNumber: 7);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 7,
            Outcome: "still_failing",
            FailingChecks: [],
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        string message = _logger.Entries
            .Where(entry => entry.Level == LogLevel.Information)
            .ShouldHaveSingleItem()
            .Message;
        message.ShouldContain(repositoryId.ToString());
        message.ShouldContain("issue 7 ");
    }

    [Fact]
    public async Task WhenStillFailingNamesChecksAtCap_DoesNotLogInformation()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssueAtFixCap(repositoryId, issueNumber: 1);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: "still_failing",
            FailingChecks: DefaultFailingChecks,
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _logger.Entries.ShouldNotContain(entry => entry.Level == LogLevel.Information);
    }

    [Fact]
    public async Task WhenChecksPendingAndOutcomeStillFailingAndUnderCap_DispatchesIssueRevisionQueuedEvent()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssue(repositoryId, issueNumber: 1);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: "still_failing",
            FailingChecks: DefaultFailingChecks,
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents
            .OfType<IssueRevisionQueued>()
            .ShouldHaveSingleItem();
    }

    [Fact]
    public async Task WhenChecksPendingAndOutcomeUnreadable_TransitionsToReviewIssueWithUnreadable()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssue(repositoryId, issueNumber: 1, markedReady: true);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: "unreadable",
            FailingChecks: [],
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        ReviewIssue reviewIssue = issue.ShouldBeOfType<ReviewIssue>();
        reviewIssue.ChecksOutcome.ShouldBeOfType<ChecksOutcome.Unreadable>();
    }

    [Fact]
    public async Task WhenChecksPendingIssueTransitions_FeedbackCutoffAtIsCarriedForward()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        DateTimeOffset expectedCutoff = new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero);
        ChecksPendingIssue seeded = SeedChecksPendingIssue(repositoryId, issueNumber: 1, feedbackCutoffAt: expectedCutoff);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: "passed",
            FailingChecks: [],
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        RebasePendingIssue rebasePending = issue.ShouldBeOfType<RebasePendingIssue>();
        rebasePending.FeedbackCutoffAt.ShouldBe(seeded.FeedbackCutoffAt);
    }

    [Fact]
    public async Task WhenChecksPendingIssueTransitionsBeforeReady_DispatchesIssueRebasePendingEvent()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssue(repositoryId, issueNumber: 1);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: "passed",
            FailingChecks: [],
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _dispatcher.DispatchedEvents.ShouldSatisfyAllConditions(
            () => _dispatcher.DispatchedEvents.OfType<IssueRebasePending>().ShouldHaveSingleItem(),
            () => _dispatcher.DispatchedEvents.OfType<IssueInReview>().ShouldBeEmpty());
    }

    [Fact]
    public async Task WhenIssueIsNotChecksPending_SilentlyIgnores()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedQueuedIssue(repositoryId, issueNumber: 2);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 2,
            Outcome: "passed",
            FailingChecks: [],
            HeadSha: VerifiedHead);

        // Act
        Task act = _sut.HandleAsync(@event, CancellationToken.None);

        // Assert — does not throw; issue remains in original state
        await Should.NotThrowAsync(act);
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<FreshQueuedIssue>();
    }

    [Fact]
    public async Task WhenIssueAlreadyInReviewState_SilentlyIgnores()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedReviewIssue(repositoryId, issueNumber: 3);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 3,
            Outcome: "passed",
            FailingChecks: [],
            HeadSha: VerifiedHead);

        // Act
        Task act = _sut.HandleAsync(@event, CancellationToken.None);

        // Assert — redelivery is idempotent; issue stays ReviewIssue
        await Should.NotThrowAsync(act);
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<ReviewIssue>();
    }

    [Theory]
    [InlineData("passed")]
    [InlineData("none_detected")]
    public async Task WhenChecksPendingRebasesBeforeReady_StoresHeadShaAsVerifiedHead(string outcome)
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssue(repositoryId, issueNumber: 1);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: outcome,
            FailingChecks: [],
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<RebasePendingIssue>().VerifiedHeadSha.ShouldBe(VerifiedHead);
    }

    [Theory]
    [InlineData("unfinished")]
    [InlineData("unreadable")]
    public async Task WhenChecksPendingTransitionsToReview_StoresHeadShaAsVerifiedHead(string outcome)
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssue(repositoryId, issueNumber: 1, markedReady: true);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: outcome,
            FailingChecks: [],
            HeadSha: VerifiedHead);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<ReviewIssue>().VerifiedHeadSha.ShouldBe(VerifiedHead);
    }

    [Fact]
    public async Task WhenEventPredatesHeadSha_StoresNullVerifiedHead()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        SeedChecksPendingIssue(repositoryId, issueNumber: 1, markedReady: true);

        ChecksVerdictResolved @event = new(
            RepositoryId: repositoryId,
            IssueNumber: 1,
            Outcome: "passed",
            FailingChecks: [],
            HeadSha: null);

        // Act
        await _sut.HandleAsync(@event, CancellationToken.None);

        // Assert
        _dbContext.ChangeTracker.Clear();
        Issue? issue = await _dbContext.Set<Issue>()
            .FirstOrDefaultAsync(
                i => i.MonitoredRepositoryId == repositoryId,
                TestContext.Current.CancellationToken);
        issue.ShouldBeOfType<ReviewIssue>().VerifiedHeadSha.ShouldBeNull();
    }

    [Fact]
    public async Task WhenIssueNotFound_SilentlyIgnores()
    {
        // Arrange
        MonitoredRepositoryId unknownRepositoryId = MonitoredRepositoryId.New();

        ChecksVerdictResolved @event = new(
            RepositoryId: unknownRepositoryId,
            IssueNumber: 999,
            Outcome: "passed",
            FailingChecks: [],
            HeadSha: VerifiedHead);

        // Act
        Task act = _sut.HandleAsync(@event, CancellationToken.None);

        // Assert — does not throw
        await Should.NotThrowAsync(act);
    }
}
