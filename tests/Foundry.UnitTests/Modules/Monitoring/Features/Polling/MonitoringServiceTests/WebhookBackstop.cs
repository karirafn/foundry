using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.MarkReady;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.Checks;
using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Features.Providers.Feedback;
using Foundry.Modules.Monitoring.Features.Polling;
using Foundry.Modules.Monitoring.Features.ReviewConflict;
using Foundry.Modules.Monitoring.Features.Webhooks;
using Foundry.Modules.Monitoring.Features.Webhooks.Delivery;
using Foundry.Modules.Monitoring.Features.Webhooks.Ingress;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Monitoring.Features.Webhooks.Registration;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Settings.Contracts.Queries;
using Foundry.Modules.Workers.Contracts.Commands;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Monitoring.Features.ReviewConflict;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Polling.MonitoringServiceTests;

/// <summary>
/// The health-gated backstop and nudge consumption of <see cref="MonitoringService"/> (ADR 0085).
/// </summary>
public sealed class WebhookBackstop : IAsyncDisposable
{
    private const int WebhookPort = 5099;
    private static readonly DateTimeOffset Now = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);
    private const string PublicBaseUrl = "https://hooks.example.com";
    private static readonly string CurrentStamp = WebhookSpecStamp.For(WebhookProvider.GitHub, PublicBaseUrl);

    private readonly SqliteConnection _connection;

    public WebhookBackstop()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        using FoundryDbContext setup = CreateDbContext();
        setup.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _connection.DisposeAsync();
    }

    [Fact]
    public async Task WhenActiveAndIngressConfigured_PollsAtBackstopNotNormalInterval()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-5));
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: true));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.TotalCalls.ShouldBe(0);
        (await LoadAsync(repoId)).LastPolledAt.ShouldBe(Now.AddMinutes(-5));
    }

    [Fact]
    public async Task WhenActiveButIngressNotConfigured_PollsAtNormalInterval()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-5));
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: false));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.GetIssuesCallCount.ShouldBe(1);
        (await LoadAsync(repoId)).LastPolledAt.ShouldBe(Now);
    }

    [Fact]
    public async Task WhenScheduledPollOfActiveHookFindsMappedChange_BecomesSilent()
    {
        // Arrange — the listing returns an issue Foundry does not know yet: a missed "issues" delivery.
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-16));
        CountingIssueProvider provider = new([NewIssue(5)]);
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: true));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        MonitoredRepository repo = await LoadAsync(repoId);
        repo.WebhookStatus.ShouldBe(WebhookStatus.Silent);
        repo.IsDueForPoll(TimeSpan.FromSeconds(30), Now.AddSeconds(31), TimeSpan.FromMinutes(15)).ShouldBeTrue();
    }

    [Fact]
    public async Task WhenHookGoesSilent_ReRegistersItOnceWithTheAccountToken()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-16));
        CountingIssueProvider provider = new([NewIssue(5)]);
        FixedProviderFactory factory = new(provider);
        MonitoringService service = BuildService(BuildServiceProvider(
            provider,
            ingressConfigured: true,
            registerWebhooks: true,
            factory: factory));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert — the re-registration succeeded, so the hook waits for its next delivery.
        provider.UpsertWebhookCallCount.ShouldBe(1);
        factory.Tokens.ShouldContain("ghp_test_token");
        (await LoadAsync(repoId)).WebhookStatus.ShouldBe(WebhookStatus.Pending);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WhenNudgeForTheChangedCategoryIsWaiting_HookStaysActiveAndIsNotReRegistered(bool deferred)
    {
        // Arrange — the delivery for issue 5 was verified; its listing nudge has not run yet.
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-16));
        CountingIssueProvider provider = new([NewIssue(5)]);
        MonitoringService service = BuildService(BuildServiceProvider(
            provider,
            ingressConfigured: true,
            registerWebhooks: true));
        service.Scheduler.Add(
            new Nudge(new NudgeKey(repoId, NudgePass.IssueListing), deferred ? Now.AddMinutes(1) : null),
            Now);

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.UpsertWebhookCallCount.ShouldBe(0);
        (await LoadAsync(repoId)).WebhookStatus.ShouldBe(WebhookStatus.Active);
    }

    [Fact]
    public async Task WhenNudgeForAnotherCategoryIsWaiting_ChangeStillCountsAsMissed()
    {
        // Arrange — a pending review nudge exempts only the review category.
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-16));
        CountingIssueProvider provider = new([NewIssue(5)]);
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: true));
        service.Scheduler.Add(new Nudge(new NudgeKey(repoId, NudgePass.Review, 7)), Now);

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        (await LoadAsync(repoId)).WebhookStatus.ShouldBe(WebhookStatus.Silent);
    }

    [Fact]
    public async Task WhenAlreadySilent_ADueScheduledPollDoesNotRetryRegistration()
    {
        // Arrange — the hook went Silent earlier and its one re-registration did not help.
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-16), silent: true);
        CountingIssueProvider provider = new([NewIssue(5)]);
        MonitoringService service = BuildService(BuildServiceProvider(
            provider,
            ingressConfigured: true,
            registerWebhooks: true));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.UpsertWebhookCallCount.ShouldBe(0);
        (await LoadAsync(repoId)).WebhookStatus.ShouldBe(WebhookStatus.Silent);
    }

    [Fact]
    public async Task WhenScheduledPollOfActiveHookFindsMappedChange_RecordsTheMissedChange()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-16));
        CountingIssueProvider provider = new([NewIssue(5)]);
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: true));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        MissedWebhookChange change = (await LoadMissedChangesAsync()).ShouldHaveSingleItem();
        change.MonitoredRepositoryId.ShouldBe(repoId);
        change.Categories.ShouldBe(PollChanges.IssueListing);
        change.DetectedAt.ShouldBe(Now);
    }

    [Fact]
    public async Task WhenAlreadySilent_AnotherMissedChangeIsStillRecorded()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-16), silent: true);
        CountingIssueProvider provider = new([NewIssue(5)]);
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: true));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        (await LoadMissedChangesAsync()).ShouldHaveSingleItem().MonitoredRepositoryId.ShouldBe(repoId);
        (await LoadAsync(repoId)).WebhookStatus.ShouldBe(WebhookStatus.Silent);
    }

    [Fact]
    public async Task WhenHookIsPending_AChangeIsNotRecordedAsMissed()
    {
        // Arrange — registered but no verified delivery yet, so no delivery was expected to announce the change.
        await SeedRepoAsync(active: false, lastPolledAt: Now.AddMinutes(-16), specStamp: CurrentStamp);
        CountingIssueProvider provider = new([NewIssue(5)]);
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: true));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.GetIssuesCallCount.ShouldBe(1);
        (await LoadMissedChangesAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenNudgeForTheChangedCategoryIsWaiting_NoMissedChangeIsRecorded()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-16), silent: true);
        CountingIssueProvider provider = new([NewIssue(5)]);
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: true));
        service.Scheduler.Add(new Nudge(new NudgeKey(repoId, NudgePass.IssueListing), Now.AddMinutes(1)), Now);

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        (await LoadMissedChangesAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenScheduledPollOfActiveHookFindsNoChange_StaysActive()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-16));
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: true));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.GetIssuesCallCount.ShouldBe(1);
        (await LoadAsync(repoId)).WebhookStatus.ShouldBe(WebhookStatus.Active);
    }

    [Fact]
    public async Task ScheduledPoll_RunsTheReviewConflictCheckAsTheBackstopForALostPushDelivery()
    {
        // Arrange
        await SeedRepoAsync(active: false, lastPolledAt: Now.AddMinutes(-5));
        CountingIssueProvider provider = new([]) { DefaultBranchHead = Result<BranchHead>.Ok(new BranchHead.Present(ConflictDefaultHead)) };
        RecordingCheckRebaser conflictChecks = new();
        MonitoringService service = BuildService(BuildServiceProvider(
            provider,
            ingressConfigured: false,
            reviewIssues: [ConflictReviewIssue],
            conflictChecks: conflictChecks));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        conflictChecks.Checks.ShouldHaveSingleItem().CheckKey.ShouldBe($"{ConflictReviewIssue.VerifiedHeadSha}:{ConflictDefaultHead}");
    }

    [Fact]
    public async Task WhenReviewConflictNudgeIsDue_RunsOnlyTheReviewConflictCheck()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-1));
        CountingIssueProvider provider = new([]) { DefaultBranchHead = Result<BranchHead>.Ok(new BranchHead.Present(ConflictDefaultHead)) };
        RecordingCheckRebaser conflictChecks = new();
        MonitoringService service = BuildService(BuildServiceProvider(
            provider,
            ingressConfigured: true,
            reviewIssues: [ConflictReviewIssue],
            conflictChecks: conflictChecks));
        service.Scheduler.Add(new Nudge(new NudgeKey(repoId, NudgePass.ReviewConflict)), Now);

        // Act
        await service.ExecuteNudgesAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        conflictChecks.Checks.ShouldHaveSingleItem().IssueNumber.ShouldBe(ConflictReviewIssue.IssueNumber);
        provider.GetDefaultBranchHeadCallCount.ShouldBe(1);
        provider.TotalCalls.ShouldBe(0);
        (await LoadAsync(repoId)).LastPolledAt.ShouldBe(Now.AddMinutes(-1));
    }

    [Fact]
    public async Task WhenListingNudgeIsDue_RunsOnlyListingPassWithoutStampingPollTime()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-1));
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: true));
        service.Scheduler.Add(new Nudge(new NudgeKey(repoId, NudgePass.IssueListing)), Now);

        // Act
        await service.ExecuteNudgesAsync(Now, TestContext.Current.CancellationToken);

        // Assert — one listing call, no eligibility/branch-rules call, cadence untouched.
        provider.GetIssuesCallCount.ShouldBe(1);
        provider.TotalCalls.ShouldBe(1);
        (await LoadAsync(repoId)).LastPolledAt.ShouldBe(Now.AddMinutes(-1));
    }

    [Fact]
    public async Task WhenIssueClosesAfterItsPullRequestMerged_TheClosureNudgesCompleteItWithoutAScheduledPoll()
    {
        // Arrange — review issue 20 on pull request 21; the provider closes the issue asynchronously after the merge.
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-1));
        CountingIssueProvider provider = new([]) { PullRequest = new PullRequestState.Merged() };
        RecordingIntegrationEventDispatcher events = new();
        ReviewIssueInfo review = new(20, "https://github.com/owner/repo/pull/21", Now.AddHours(-1), null, ChecksPassed: true, IsPullRequestMarkedReady: false, BranchName: "feat/branch", EnteredReviewAt: DateTimeOffset.UnixEpoch, RebaseConflictAttempts: 0, RebaseConflictAttemptLimit: 2);
        MonitoringService service = BuildService(BuildServiceProvider(
            provider,
            ingressConfigured: true,
            reviewIssues: [review],
            integrationEvents: events));
        WebhookTrackingContext tracked = new(new HashSet<int> { 20 }, [review], []);

        // Act — the merge delivery arrives while the issue is still open.
        await RunDeliveryAsync(service, repoId, tracked, "pull_request", """{"pull_request":{"number":21,"head":{"ref":"feat/20-thing"}}}""", Now);
        events.Events.ShouldBeEmpty();

        // The issue closes and its close delivery arrives.
        provider.IssueClosed = true;
        await RunDeliveryAsync(service, repoId, tracked, "issues", """{"action":"closed","issue":{"number":20,"labels":[]}}""", Now.AddMinutes(1));

        // Assert
        events.Events.OfType<ProviderIssueClosed>().ShouldHaveSingleItem()
            .ShouldBe(new ProviderIssueClosed(repoId, 20, PullRequestMerged: true));
        (await LoadMissedChangesAsync()).ShouldBeEmpty();
        (await LoadAsync(repoId)).WebhookStatus.ShouldBe(WebhookStatus.Active);
    }

    [Fact]
    public async Task WhenMarkReadyNudgeIsDue_RunsTheMarkReadyStepForTheIssue()
    {
        // Arrange — the pull request already reads non-draft.
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-1));
        CountingIssueProvider provider = new([]);
        RecordingIntegrationEventDispatcher events = new();
        MonitoringService service = BuildService(BuildServiceProvider(
            provider,
            ingressConfigured: true,
            integrationEvents: events,
            markReadyPending: [new MarkReadyPendingIssueInfo(20, "https://github.com/owner/repo/pull/21", Now, false)]));
        service.Scheduler.Add(new Nudge(new NudgeKey(repoId, NudgePass.MarkReady, 20)), Now);

        // Act
        await service.ExecuteNudgesAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.GetPullRequestStateCallCount.ShouldBe(1);
        events.Events.ShouldHaveSingleItem().ShouldBe(new MarkReadyResolved(repoId, 20, Marked: true));
        (await LoadAsync(repoId)).LastPolledAt.ShouldBe(Now.AddMinutes(-1));
    }

    [Fact]
    public async Task WhenAScheduledPollRuns_TheMarkReadyStepRunsAsTheBackstop()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-5));
        CountingIssueProvider provider = new([]);
        RecordingIntegrationEventDispatcher events = new();
        MonitoringService service = BuildService(BuildServiceProvider(
            provider,
            ingressConfigured: false,
            integrationEvents: events,
            markReadyPending: [new MarkReadyPendingIssueInfo(20, "https://github.com/owner/repo/pull/21", Now, false)]));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        events.Events.OfType<MarkReadyResolved>().ShouldHaveSingleItem().ShouldBe(new MarkReadyResolved(repoId, 20, Marked: true));
    }

    private static async Task RunDeliveryAsync(
        MonitoringService service,
        MonitoredRepositoryId repoId,
        WebhookTrackingContext tracked,
        string eventName,
        string json,
        DateTimeOffset now)
    {
        using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(json);
        foreach (NudgeKey key in GitHubWebhookEventMapper.Map(eventName, document.RootElement, repoId, tracked))
        {
            service.Scheduler.Add(new Nudge(key), now);
        }

        await service.ExecuteNudgesAsync(now, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WhenNudgeForInactiveRepository_IsDropped()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now, isActive: false);
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: true));
        service.Scheduler.Add(new Nudge(new NudgeKey(repoId, NudgePass.IssueListing)), Now);

        // Act
        await service.ExecuteNudgesAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.TotalCalls.ShouldBe(0);
        service.Scheduler.PendingCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenScheduledPollOfActiveGitLabHookFindsMappedChange_BecomesSilent()
    {
        // Arrange — an issue Foundry does not know yet: GitLab has an Issue event for that.
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-16));
        CountingIssueProvider provider = new([NewIssue(5)]);
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: true, gitLab: true));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        (await LoadAsync(repoId)).WebhookStatus.ShouldBe(WebhookStatus.Silent);
    }

    [Fact]
    public async Task WhenScheduledPollOfActiveGitLabHookFindsBranchRuleChange_StaysActive()
    {
        // Arrange — the protected-branch rules changed; GitLab has no webhook event for that.
        MonitoredRepositoryId repoId = await SeedRepoAsync(
            active: true,
            lastPolledAt: Now.AddMinutes(-16),
            eligibility: new RepositoryEligibility.Eligible());
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(BuildServiceProvider(
            provider,
            ingressConfigured: true,
            gitLab: true,
            eligibilityAfterEvaluation: BranchRulesViolated()));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        MonitoredRepository repo = await LoadAsync(repoId);
        repo.Eligibility.ShouldBeOfType<RepositoryEligibility.Ineligible>();
        repo.WebhookStatus.ShouldBe(WebhookStatus.Active);
    }

    [Fact]
    public async Task WhenScheduledPollOfActiveGitHubHookFindsBranchRuleChange_BecomesSilent()
    {
        // Arrange — GitHub announces branch-rule changes (branch_protection_rule, repository_ruleset).
        MonitoredRepositoryId repoId = await SeedRepoAsync(
            active: true,
            lastPolledAt: Now.AddMinutes(-16),
            eligibility: new RepositoryEligibility.Eligible());
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(BuildServiceProvider(
            provider,
            ingressConfigured: true,
            eligibilityAfterEvaluation: BranchRulesViolated()));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        (await LoadAsync(repoId)).WebhookStatus.ShouldBe(WebhookStatus.Silent);
    }

    [Fact]
    public async Task WhenBranchRulesBecomeUnreadable_StaysActive()
    {
        // Arrange — a transient read failure is not a branch-rule change.
        MonitoredRepositoryId repoId = await SeedRepoAsync(
            active: true,
            lastPolledAt: Now.AddMinutes(-16),
            eligibility: new RepositoryEligibility.Eligible());
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(BuildServiceProvider(
            provider,
            ingressConfigured: true,
            eligibilityAfterEvaluation: new RepositoryEligibility.Unreachable(UnreachableReason.BranchRulesUnavailable)));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        (await LoadAsync(repoId)).WebhookStatus.ShouldBe(WebhookStatus.Active);
    }

    [Fact]
    public async Task WhenScheduledPollOfActiveGitLabHookFindsDependencyLinkChange_StaysActive()
    {
        // Arrange — tracked issue 5 gained blocker 6; GitLab has no webhook event for issue links.
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-16));
        CountingIssueProvider provider = new([], dependencies: [6]);
        MonitoringService service = BuildService(BuildServiceProvider(
            provider,
            ingressConfigured: true,
            gitLab: true,
            dispatchCandidates: new HashSet<int> { 5 }));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.GetDependenciesCallCount.ShouldBe(1);
        (await LoadAsync(repoId)).WebhookStatus.ShouldBe(WebhookStatus.Active);
    }

    [Fact]
    public async Task OnFirstTickAfterStartup_PollsActiveRepositoryNotYetDue()
    {
        // Arrange — polled 5 min ago, well within the 15 min Backstop Interval.
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-5));
        CountingIssueProvider provider = new([], dependencies: [6]);
        MonitoringService service = BuildService(
            BuildServiceProvider(provider, ingressConfigured: true, dispatchCandidates: new HashSet<int> { 5 }),
            startupCatchUp: true);

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert — a full scheduled poll: eligibility (branch rules), listing and dependency passes.
        provider.GetIssuesCallCount.ShouldBe(1);
        provider.GetDependenciesCallCount.ShouldBe(1);
        (await LoadAsync(repoId)).LastPolledAt.ShouldBe(Now);
        service.StartupCatchUpPending.ShouldBeFalse();
    }

    [Fact]
    public async Task AfterFirstTick_LaterTicksPollOnlyDueRepositories()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-5));
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: true), startupCatchUp: true);
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Act — the next heartbeat; the Backstop Interval has not elapsed since the catch-up.
        await service.ExecuteTickAsync(Now.AddSeconds(30), TestContext.Current.CancellationToken);

        // Assert
        provider.GetIssuesCallCount.ShouldBe(1);
        (await LoadAsync(repoId)).LastPolledAt.ShouldBe(Now);
    }

    [Fact]
    public async Task WhenFirstTickPollFails_RepositoryReturnsToNormalSchedule()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-5));
        CountingIssueProvider provider = new([]) { ListingError = new Error("Test.Failure", "listing failed") };
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: true), startupCatchUp: true);
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Act — later ticks inside the Backstop Interval measured from the original poll.
        await service.ExecuteTickAsync(Now.AddSeconds(30), TestContext.Current.CancellationToken);
        await service.ExecuteTickAsync(Now.AddMinutes(5), TestContext.Current.CancellationToken);

        // Assert — the failed catch-up is not retried; the repository waits for its scheduled poll.
        provider.GetIssuesCallCount.ShouldBe(1);
        (await LoadAsync(repoId)).LastPolledAt.ShouldBe(Now.AddMinutes(-5));
    }

    [Fact]
    public async Task OnFirstTickAfterStartup_NeverPolledRepositoryIsPolledOnce()
    {
        // Arrange — a repository that has never been polled (LastPolledAt null).
        MonitoredRepositoryId repoId = await SeedNeverPolledRepoAsync();
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(BuildServiceProvider(provider, ingressConfigured: false), startupCatchUp: true);

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.GetIssuesCallCount.ShouldBe(1);
        (await LoadAsync(repoId)).LastPolledAt.ShouldBe(Now);
    }

    [Fact]
    public async Task WhenCatchUpPollOfActiveHookFindsMappedChange_StaysActive()
    {
        // Arrange — the listing returns an issue Foundry does not know yet: lost to downtime.
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-5));
        CountingIssueProvider provider = new([NewIssue(5)]);
        MonitoringService service = BuildService(
            BuildServiceProvider(
                provider,
                ingressConfigured: true,
                registerWebhooks: true),
            startupCatchUp: true);

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert — no missed change recorded and no silent-hook re-registration.
        provider.GetIssuesCallCount.ShouldBe(1);
        provider.UpsertWebhookCallCount.ShouldBe(0);
        (await LoadAsync(repoId)).WebhookStatus.ShouldBe(WebhookStatus.Active);
    }

    [Fact]
    public async Task WhenEveryStampIsCurrent_CatchUpMakesNoRegistrationCall()
    {
        // Arrange
        MonitoredRepositoryId[] repoIds =
        [
            await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-5), slug: "owner/one"),
            await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-5), slug: "owner/two"),
            await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-5), slug: "owner/three"),
        ];
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(
            BuildServiceProvider(provider, ingressConfigured: true, registerWebhooks: true),
            startupCatchUp: true);

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.GetIssuesCallCount.ShouldBe(repoIds.Length);
        provider.UpsertWebhookCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenTheSubscribedEventsChanged_CatchUpReRegistersEveryRepositoryWithTheNewStamp()
    {
        // Arrange — registered before an event was added to the subscribed list.
        string oldStamp = WebhookSpecStamp.ForGitHub(
            [.. GitHubWebhookEventMapper.SubscribedEvents.Where(e => e != "push")],
            PublicBaseUrl);
        MonitoredRepositoryId[] repoIds =
        [
            await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-5), slug: "owner/one", specStamp: oldStamp),
            await SeedRepoAsync(active: false, lastPolledAt: Now.AddMinutes(-5), slug: "owner/two", specStamp: oldStamp),
            await SeedRepoAsync(active: false, lastPolledAt: Now.AddMinutes(-5), slug: "owner/three", specStamp: oldStamp),
        ];
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(
            BuildServiceProvider(provider, ingressConfigured: true, registerWebhooks: true),
            startupCatchUp: true);

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.UpsertWebhookCallCount.ShouldBe(repoIds.Length);
        foreach (MonitoredRepositoryId repoId in repoIds)
        {
            (await LoadAsync(repoId)).WebhookSpecStamp.ShouldBe(CurrentStamp);
        }
    }

    [Fact]
    public async Task WhenTheStampIsCurrent_TheStepMakesNoProviderCall()
    {
        // Arrange — due for a scheduled poll at the backstop.
        await SeedRepoAsync(active: true, lastPolledAt: Now.AddMinutes(-16));
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(
            BuildServiceProvider(provider, ingressConfigured: true, registerWebhooks: true));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.GetIssuesCallCount.ShouldBe(1);
        provider.UpsertWebhookCallCount.ShouldBe(0);
        provider.TestWebhookCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenNeverRegistered_TheScheduledPollRegistersItOnce()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(active: false, lastPolledAt: Now.AddMinutes(-1));
        CountingIssueProvider provider = new([]);
        FixedProviderFactory factory = new(provider);
        MonitoringService service = BuildService(
            BuildServiceProvider(provider, ingressConfigured: true, registerWebhooks: true, factory: factory));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.UpsertWebhookCallCount.ShouldBe(1);
        provider.TestWebhookCallCount.ShouldBe(1);
        MonitoredRepository repo = await LoadAsync(repoId);
        repo.WebhookSpecStamp.ShouldBe(CurrentStamp);
        repo.WebhookStatus.ShouldBe(WebhookStatus.Pending);
    }

    [Fact]
    public async Task WhenIngressIsNotConfigured_TheStepDoesNothing()
    {
        // Arrange
        await SeedRepoAsync(active: false, lastPolledAt: Now.AddMinutes(-1));
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(
            BuildServiceProvider(provider, ingressConfigured: false, registerWebhooks: true));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.UpsertWebhookCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenRegistrationFailedHalfAnHourAgo_TheStepDoesNotRetry()
    {
        // Arrange
        await SeedRepoAsync(active: false, lastPolledAt: Now.AddMinutes(-1), registrationFailedAt: Now.AddMinutes(-30));
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(
            BuildServiceProvider(provider, ingressConfigured: true, registerWebhooks: true));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.UpsertWebhookCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenRegistrationFailedMoreThanAnHourAgo_TheStepRetries()
    {
        // Arrange
        MonitoredRepositoryId repoId = await SeedRepoAsync(
            active: false,
            lastPolledAt: Now.AddMinutes(-1),
            registrationFailedAt: Now.AddHours(-1).AddSeconds(-1));
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(
            BuildServiceProvider(provider, ingressConfigured: true, registerWebhooks: true));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.UpsertWebhookCallCount.ShouldBe(1);
        (await LoadAsync(repoId)).WebhookRegistrationFailedAt.ShouldBeNull();
    }

    [Fact]
    public async Task WhenTheWriteProbeVerdictIsDenied_TheStepDoesNotRegister()
    {
        // Arrange
        await SeedRepoAsync(active: false, lastPolledAt: Now.AddMinutes(-1), verdict: new WriteProbeVerdict.Denied(Now));
        CountingIssueProvider provider = new([]);
        MonitoringService service = BuildService(
            BuildServiceProvider(provider, ingressConfigured: true, registerWebhooks: true));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        provider.UpsertWebhookCallCount.ShouldBe(0);
    }

    [Fact]
    public async Task WhenOneRepositoryCannotBeRegistered_TheOthersStillAre()
    {
        // Arrange
        MonitoredRepositoryId brokenId = await SeedRepoAsync(active: false, lastPolledAt: Now.AddMinutes(-1), slug: "owner/broken");
        MonitoredRepositoryId healthyId = await SeedRepoAsync(active: false, lastPolledAt: Now.AddMinutes(-1), slug: "owner/healthy");
        CountingIssueProvider provider = new([]);
        provider.FailingWebhookSlugs.Add("owner/broken");
        MonitoringService service = BuildService(
            BuildServiceProvider(provider, ingressConfigured: true, registerWebhooks: true));

        // Act
        await service.ExecuteTickAsync(Now, TestContext.Current.CancellationToken);

        // Assert
        (await LoadAsync(brokenId)).WebhookRegistrationFailedAt.ShouldNotBeNull();
        (await LoadAsync(healthyId)).WebhookSpecStamp.ShouldBe(CurrentStamp);
    }

    private async Task<MonitoredRepositoryId> SeedNeverPolledRepoAsync()
    {
        await using FoundryDbContext db = CreateDbContext();
        MonitoredRepository repo = MonitoredRepository.Create(
            RepositorySlug.Create("owner/repo").ValueOrThrow(),
            "github.com",
            null).ValueOrThrow();
        repo.SetWriteProbeVerdict(new WriteProbeVerdict.Granted());
        db.Set<MonitoredRepository>().Add(repo);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return repo.Id;
    }

    private const string ConflictDefaultHead = "d000000000000000000000000000000000000001";

    private static readonly ReviewIssueInfo ConflictReviewIssue = new(
        30,
        "https://github.com/owner/repo/pull/31",
        Now.AddHours(-1),
        "a000000000000000000000000000000000000030",
        ChecksPassed: true,
        IsPullRequestMarkedReady: true,
        BranchName: "feat/30-thing",
        EnteredReviewAt: Now.AddHours(-1),
        RebaseConflictAttempts: 0,
        RebaseConflictAttemptLimit: 2);

    private static RepositoryEligibility BranchRulesViolated() =>
        new RepositoryEligibility.Ineligible([EligibilityViolation.AllowForcePushes()]);

    private static ProviderIssue NewIssue(int number) =>
        new(number, $"Issue {number}", "user", $"https://github.com/owner/repo/issues/{number}", ["foundry"], "feature");

    private FoundryDbContext CreateDbContext()
    {
        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;
        return new FoundryDbContext(options);
    }

    private async Task<MonitoredRepositoryId> SeedRepoAsync(
        bool active,
        DateTimeOffset lastPolledAt,
        bool isActive = true,
        RepositoryEligibility? eligibility = null,
        bool silent = false,
        string slug = "owner/repo",
        string? specStamp = null,
        DateTimeOffset? registrationFailedAt = null,
        WriteProbeVerdict? verdict = null)
    {
        await using FoundryDbContext db = CreateDbContext();
        int position = await db.Set<MonitoredRepository>().CountAsync(TestContext.Current.CancellationToken);
        MonitoredRepository repo = MonitoredRepository.Create(
            RepositorySlug.Create(slug).ValueOrThrow(),
            "github.com",
            null,
            position).ValueOrThrow();
        repo.SetWriteProbeVerdict(verdict ?? new WriteProbeVerdict.Granted());

        if (active || specStamp is not null)
        {
            repo.MarkWebhookRegistered(specStamp ?? CurrentStamp);
        }

        if (active)
        {
            repo.RecordWebhookDelivery();
        }

        if (registrationFailedAt is { } failedAt)
        {
            repo.RecordWebhookRegistrationFailed(failedAt);
        }

        if (silent)
        {
            repo.RecordMissedChange();
        }

        if (!isActive)
        {
            repo.Update(null, isActive: false, MonitoredRepository.DefaultMaxConcurrentWorkers);
        }

        if (eligibility is not null)
        {
            repo.SetEligibility(eligibility);
        }

        repo.MarkPolled(lastPolledAt);
        db.Set<MonitoredRepository>().Add(repo);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        return repo.Id;
    }

    private async Task<List<MissedWebhookChange>> LoadMissedChangesAsync()
    {
        await using FoundryDbContext db = CreateDbContext();
        return await db.Set<MissedWebhookChange>().ToListAsync(TestContext.Current.CancellationToken);
    }

    private async Task<MonitoredRepository> LoadAsync(MonitoredRepositoryId id)
    {
        await using FoundryDbContext db = CreateDbContext();
        return await db.Set<MonitoredRepository>().SingleAsync(r => r.Id == id, TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Builds the service in its steady state (startup catch-up already consumed) unless
    /// <paramref name="startupCatchUp"/> asks for a freshly started one.
    /// </summary>
    private static MonitoringService BuildService(ServiceProvider serviceProvider, bool startupCatchUp = false) =>
        new(
            serviceProvider.GetRequiredService<IServiceScopeFactory>(),
            serviceProvider.GetRequiredService<WebhookNudgeQueue>(),
            TimeProvider.System,
            NullLogger<MonitoringService>.Instance)
        {
            StartupCatchUpPending = startupCatchUp,
        };

    private ServiceProvider BuildServiceProvider(
        CountingIssueProvider provider,
        bool ingressConfigured,
        bool gitLab = false,
        RepositoryEligibility? eligibilityAfterEvaluation = null,
        IReadOnlySet<int>? dispatchCandidates = null,
        bool registerWebhooks = false,
        FixedProviderFactory? factory = null,
        IReadOnlyList<ReviewIssueInfo>? reviewIssues = null,
        IIntegrationEventDispatcher? integrationEvents = null,
        RecordingCheckRebaser? conflictChecks = null,
        IReadOnlyList<MarkReadyPendingIssueInfo>? markReadyPending = null)
    {
        SqliteConnection connection = _connection;
        ServiceCollection services = new();

        services.AddScoped<FoundryDbContext>(_ => new FoundryDbContext(
            new DbContextOptionsBuilder<FoundryDbContext>().UseSqlite(connection).Options));
        services.AddScoped<DbContext>(sp => sp.GetRequiredService<FoundryDbContext>());
        services.AddLogging();
        services.AddScoped<IIssueQueries>(_ => new StubIssueQueries(
            dispatchCandidates ?? new HashSet<int>(),
            reviewIssues ?? [],
            markReadyPending ?? []));
        services.AddScoped<IDomainEventDispatcher, NullDomainEventDispatcher>();
        services.AddScoped<IIntegrationEventDispatcher>(_ => integrationEvents ?? new NullIntegrationEventDispatcher());
        services.AddScoped<IRepositoryEligibilityEvaluator>(_ => new FixedRepositoryEligibilityEvaluator(eligibilityAfterEvaluation));
        services.AddScoped<IIssueProviderFactory>(_ => factory ?? new FixedProviderFactory(provider));

        Credential credential = gitLab
            ? GitLabCredential.Create(AccountName.Create("my-group").ValueOrThrow(), new IssuedToken("glpat_test_token", new TokenExpiry.NotChecked()), BaseUrl.Create("https://gitlab.com").ValueOrThrow())
            : GitHubCredential.Create(AccountName.Create("my-org").ValueOrThrow(), new IssuedToken("ghp_test_token", new TokenExpiry.NotChecked()), BaseUrl.Create("https://github.com").ValueOrThrow());
        services.AddScoped<ICredentialResolver>(_ => new StubCredentialResolverWithFixedCredential(credential));
        services.AddSingleton(new WebhookNudgeQueue(NullLogger<WebhookNudgeQueue>.Instance));
        services.AddScoped<PostedCommentRegistry>();
        services.AddScoped<BranchRuleEnforcer>();
        services.AddSingleton<Foundry.UnitTests.Fakes.Workers.FakeChecksRuns>();
        services.AddSingleton<Foundry.Modules.Workers.Contracts.Queries.IChecksRunQueries>(sp => sp.GetRequiredService<Foundry.UnitTests.Fakes.Workers.FakeChecksRuns>());
        services.AddSingleton<Foundry.Modules.Workers.Contracts.Commands.IChecksRunner>(sp => sp.GetRequiredService<Foundry.UnitTests.Fakes.Workers.FakeChecksRuns>());
        services.AddScoped<RepositoryPoller>();
        services.AddScoped<IGlobalSettingsQueries>(_ => new StubSettingsQueries(30));

        services.AddSingleton(Options.Create(new WebhookIngressOptions { Port = WebhookPort }));
        services.AddScoped<IWebhookSettingsQueries>(_ => new StubWebhookSettingsQueries(
            ingressConfigured ? PublicBaseUrl : null));
        services.AddScoped<WebhookIngress>();

        if (registerWebhooks)
        {
            services.AddSingleton(TimeProvider.System);
            services.AddScoped<WebhookRegistrar>();
        }

        if (markReadyPending is not null)
        {
            services.AddScoped<MarkReadyStep>();
        }

        if (conflictChecks is not null)
        {
            StubReviewCycleQueries reviewCycle = new();
            reviewCycle.IssueNumbers.UnionWith((reviewIssues ?? []).Select(i => i.IssueNumber));
            services.AddSingleton<IReviewCycleQueries>(reviewCycle);
            services.AddSingleton<IBranchRebaser>(conflictChecks);
            services.AddSingleton<IIntegrationEventProcessor>(new RecordingProcessor());
            services.AddScoped<ReviewConflictQueueStore>();
            services.AddScoped<ReviewConflictCheckStep>();
        }

        return services.BuildServiceProvider();
    }

    private sealed class FixedProviderFactory(CountingIssueProvider provider) : IIssueProviderFactory
    {
        public List<string> Tokens { get; } = [];

        public IIssueProvider CreateProvider(Credential credential, string token)
        {
            Tokens.Add(token);
            return provider;
        }
    }

    private sealed class StubWebhookSettingsQueries(string? publicBaseUrl) : IWebhookSettingsQueries
    {
        public Task<WebhookSettingsSnapshot> GetWebhookSettingsAsync(CancellationToken cancellationToken)
            => Task.FromResult(new WebhookSettingsSnapshot(publicBaseUrl, TimeSpan.FromMinutes(15)));
    }

    private sealed class StubSettingsQueries(int pollIntervalSeconds) : IGlobalSettingsQueries
    {
        public Task<int> GetPollIntervalSecondsAsync(CancellationToken cancellationToken)
            => Task.FromResult(pollIntervalSeconds);

        public Task<TimeSpan> GetAwaitingInputReminderDelayAsync(CancellationToken cancellationToken)
            => Task.FromResult(TimeSpan.FromDays(3));

        public Task<Foundry.Modules.Settings.Contracts.GlobalSettingsSummary?> GetSettingsAsync(
            CancellationToken cancellationToken)
            => Task.FromResult<Foundry.Modules.Settings.Contracts.GlobalSettingsSummary?>(null);

        public Task<int> GetMaxConcurrentAsync(CancellationToken cancellationToken)
            => Task.FromResult(1);

        public Task<int> GetTimeoutMinutesAsync(CancellationToken cancellationToken)
            => Task.FromResult(120);

        public Task<int> GetProbeIntervalMinutesAsync(CancellationToken cancellationToken)
            => Task.FromResult(60);


        public Task<bool> GetAutoResumeOnUsageResetAsync(CancellationToken cancellationToken)
            => Task.FromResult(true);

        public Task<Foundry.Modules.Settings.Contracts.ImageBuildStatus> GetImageBuildStatusAsync(
            CancellationToken cancellationToken)
            => Task.FromResult(Foundry.Modules.Settings.Contracts.ImageBuildStatus.Idle);

        public Task<string> GetWorkerImageTagAsync(CancellationToken cancellationToken)
            => Task.FromResult(string.Empty);

        public Task<bool> GetWorkerImageBuildEnabledAsync(CancellationToken cancellationToken)
            => Task.FromResult(false);

        public Task<bool> GetSelfImprovementEnabledAsync(CancellationToken cancellationToken)
            => Task.FromResult(true);

        public Task<FoundryRepositorySetting> GetFoundryRepositoryIdAsync(CancellationToken cancellationToken)
            => Task.FromResult<FoundryRepositorySetting>(new FoundryRepositorySetting.Unset());

        public Task<IReadOnlyList<string>> GetSettingsAtDefaultAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<bool> GetNestedDockerEnabledAsync(CancellationToken cancellationToken)
            => Task.FromResult(false);

        public Task<WorkerResourceLimitsSnapshot> GetWorkerResourceLimitsAsync(CancellationToken cancellationToken)
            => Task.FromResult(new WorkerResourceLimitsSnapshot(8192, 2.0, 512));

        public Task<ClaudeCodeSettingsSnapshot> GetClaudeCodeSettingsAsync(CancellationToken cancellationToken)

            => Task.FromResult(new ClaudeCodeSettingsSnapshot([]));

        public Task<IReadOnlyList<string>> GetAllowedProviderHostsAsync(CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<string>>([]);
    }

    private sealed class StubIssueQueries(
        IReadOnlySet<int> dispatchCandidates,
        IReadOnlyList<ReviewIssueInfo> reviewIssues,
        IReadOnlyList<MarkReadyPendingIssueInfo> markReadyPending) : IIssueQueries
    {
        public Task<IReadOnlyList<AwaitingInputIssueInfo>> GetAwaitingInputIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AwaitingInputIssueInfo>>([]);

        public Task<IReadOnlySet<int>> GetKnownIssueNumbersAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());
        }

        public Task<IReadOnlyDictionary<int, IssueSnapshot>> GetIssueSnapshotsAsync(
            MonitoredRepositoryId repositoryId,
            IReadOnlySet<int> issueNumbers,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyDictionary<int, IssueSnapshot>>(
                new Dictionary<int, IssueSnapshot>());
        }

        public Task<IReadOnlyList<DependencyEdge>> GetDependencyGraphAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<DependencyEdge>>([]);
        }

        public Task<IReadOnlyList<ReviewStepIssueInfo>> GetReviewStepIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReviewStepIssueInfo>>([]);


        public Task<IReadOnlyList<QueuedRevisionIssueInfo>> GetQueuedRevisionIssuesAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>

            Task.FromResult<IReadOnlyList<QueuedRevisionIssueInfo>>([]);

        public Task<IReadOnlyList<MarkReadyPendingIssueInfo>> GetMarkReadyPendingIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult(markReadyPending);

        public Task<IReadOnlyList<ReviewIssueInfo>> GetReviewIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(reviewIssues);
        }

        public Task<IReadOnlyList<MergePendingIssueInfo>> GetMergePendingIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<MergePendingIssueInfo>>([]);

        public Task<IReadOnlyList<MergeQueueIssueInfo>> GetMergeQueueIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<MergeQueueIssueInfo>>([]);

        public Task<IReadOnlyList<RebasePendingIssueInfo>> GetRebasePendingIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<RebasePendingIssueInfo>>([]);

        public Task<IReadOnlyList<ChecksPendingIssueInfo>> GetChecksPendingIssuesAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyList<ChecksPendingIssueInfo>>([]);

        public Task<IReadOnlyList<IssueSummary>> GetIssueSummariesAsync(
            MonitoredRepositoryId? repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlyList<IssueSummary>>([]);
        }

        public Task<IssueSummary?> GetIssueSummaryAsync(IssueId issueId, CancellationToken cancellationToken)
        {
            return Task.FromResult<IssueSummary?>(null);
        }

        public Task<Result<IssueDetail>> GetIssueDetailAsync(IssueId issueId, CancellationToken cancellationToken)
        {
            return Task.FromResult(Result<IssueDetail>.Fail(IssueErrors.NotFound(issueId)));
        }

        public Task<IReadOnlySet<int>> GetUnpublishedRunIssueNumbersAsync(MonitoredRepositoryId repositoryId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());

        public Task<IReadOnlySet<int>> GetUntrackableIssueNumbersAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult<IReadOnlySet<int>>(new HashSet<int>());
        }

        public Task<IReadOnlySet<int>> GetDispatchCandidateIssueNumbersAsync(
            MonitoredRepositoryId repositoryId,
            CancellationToken cancellationToken)
        {
            return Task.FromResult(dispatchCandidates);
        }

        public Task<IReadOnlyList<IssueSummary>> GetActiveIssueSummariesAsync(
            MonitoredRepositoryId? repositoryId,
            IReadOnlyCollection<string>? states,
            CancellationToken cancellationToken)
            => throw new NotImplementedException();

        public Task<PagedIssues> GetResolvedIssueSummariesAsync(
            MonitoredRepositoryId? repositoryId,
            IReadOnlyCollection<string> states,
            string? cursor,
            int limit,
            CancellationToken cancellationToken)
            => throw new NotImplementedException();

        public Task<IssueStateCounts> GetIssueStateCountsAsync(
            MonitoredRepositoryId? repositoryId,
            CancellationToken cancellationToken)
            => throw new NotImplementedException();
    }

    private sealed class NullDomainEventDispatcher : IDomainEventDispatcher
    {
        public Task DispatchAsync(IEnumerable<IDomainEvent> events, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingIntegrationEventDispatcher : IIntegrationEventDispatcher
    {
        public List<IIntegrationEvent> Events { get; } = [];

        public Task DispatchAsync(IEnumerable<IIntegrationEvent> events, CancellationToken cancellationToken)
        {
            Events.AddRange(events);
            return Task.CompletedTask;
        }
    }

    private sealed class NullIntegrationEventDispatcher : IIntegrationEventDispatcher
    {
        public Task DispatchAsync(IEnumerable<IIntegrationEvent> events, CancellationToken cancellationToken)
        {
            return Task.CompletedTask;
        }
    }

    /// <summary>Stores <paramref name="eligibility"/> when supplied; otherwise leaves eligibility untouched.</summary>
    private sealed class FixedRepositoryEligibilityEvaluator(RepositoryEligibility? eligibility) : IRepositoryEligibilityEvaluator
    {
        public Task EvaluateFullyAndStoreAsync(
            MonitoredRepository repo,
            DateTimeOffset now,
            CancellationToken cancellationToken)
            => EvaluateBranchRulesAndStoreAsync(repo, cancellationToken);

        public Task EvaluateBranchRulesAndStoreAsync(
            MonitoredRepository repo,
            CancellationToken cancellationToken)
        {
            if (eligibility is not null)
            {
                repo.SetEligibility(eligibility);
            }

            return Task.CompletedTask;
        }
    }

    private sealed class StubCredentialResolverWithFixedCredential(Credential credential) : ICredentialResolver
    {
        public Task<Credential?> ResolveAsync(string host, RepositorySlug slug, CancellationToken cancellationToken)
            => Task.FromResult<Credential?>(credential);
    }
}
