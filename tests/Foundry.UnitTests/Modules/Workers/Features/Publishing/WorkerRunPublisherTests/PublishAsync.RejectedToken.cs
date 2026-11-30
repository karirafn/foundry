using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publishing;
using Foundry.Shared;
using Foundry.Testing;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

using WorkerRunFailedEvent = Foundry.Modules.Workers.Contracts.WorkerRunFailed;

namespace Foundry.UnitTests.Modules.Workers.Features.Publishing.WorkerRunPublisherTests;

public sealed partial class PublishAsync
{
    [Fact]
    public async Task ARejectedIdentityRead_RetriesWithBackoffAndTellsMonitoringWithoutPushing()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Published(Head, 2, ["feat: add retry"], [], []));
        RecordingRunPublishingCommands commands = new() { IdentityError = RunPublishingErrors.Rejected("returned 401.") };

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true), commands: commands);

        // Assert
        PublishFailedRun failed = (await LoadRunAsync()).ShouldBeOfType<PublishFailedRun>();
        AssertRetryScheduledAfterTheFirstDelay(failed);
        failed.PublishFailureReason.ShouldStartWith("Reading the account identity failed: ");
        publisher.PublishRequests.ShouldBeEmpty();
        _events.Captured.OfType<WorkerRunTokenRejected>().ShouldHaveSingleItem()
            .ShouldBe(new WorkerRunTokenRejected(failed.Id, _repositoryId.Value));
        _events.Captured.OfType<WorkerRunFailedEvent>().ShouldBeEmpty();
    }

    [Fact]
    public async Task APermanentIdentityFailure_FailsThePublishWithoutTellingMonitoringOfARejection()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Published(Head, 2, ["feat: add retry"], [], []));
        RecordingRunPublishingCommands commands = new() { IdentityError = RunPublishingErrors.Permanent("returned 400.") };

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true), commands: commands);

        // Assert
        (await LoadRunAsync()).ShouldBeOfType<PublishFailedRun>().IsExhausted.ShouldBeTrue();
        _events.Captured.OfType<WorkerRunTokenRejected>().ShouldBeEmpty();
    }

    [Fact]
    public async Task ARejectedPullRequestOpen_RetriesWithBackoffTellsMonitoringAndKeepsThePush()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Published(Head, 2, ["feat: add retry"], [], []));
        RecordingRunPublishingCommands commands = new() { OpenError = RunPublishingErrors.Rejected("returned 401.") };

        // Act
        await RunPublisherAsync(publisher, new StubPostExitProviderQueries(hasCommits: true), commands: commands);

        // Assert
        PublishFailedRun failed = (await LoadRunAsync()).ShouldBeOfType<PublishFailedRun>();
        AssertRetryScheduledAfterTheFirstDelay(failed);
        failed.PublishedAt.ShouldNotBeNull();
        _events.Captured.OfType<WorkerRunTokenRejected>().ShouldHaveSingleItem()
            .ShouldBe(new WorkerRunTokenRejected(failed.Id, _repositoryId.Value));
        _events.Captured.OfType<WorkerRunAccessRefused>().ShouldBeEmpty();
        _events.Captured.OfType<WorkerRunFailedEvent>().ShouldBeEmpty();
    }

    [Fact]
    public async Task ARetryAfterARejectedPullRequestOpen_OpensThePullRequestWithoutPushingAgain()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(
            new PublishResult.Published(Head, 2, ["feat: add retry"], [], []));
        StubPostExitProviderQueries provider = new(hasCommits: true);
        await RunPublisherAsync(
            publisher,
            provider,
            commands: new RecordingRunPublishingCommands { OpenError = RunPublishingErrors.Rejected("returned 401.") });
        await StartScheduledRetryAsync();
        RecordingRunPublishingCommands commands = new();

        // Act
        await RunPublisherAsync(publisher, provider, commands: commands);

        // Assert
        publisher.PublishRequests.ShouldHaveSingleItem();
        commands.Opened.ShouldHaveSingleItem().Branch.ShouldBe(Branch);
    }

    [Fact]
    public async Task ARejectedBodyUpdate_RetriesWithBackoffAndTellsMonitoring()
    {
        // Arrange
        SeedEarlierRun(Branch, EarlierBody);
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        RecordingRunPublishingCommands commands = new() { BodyUpdateError = RunPublishingErrors.Rejected("returned 401.") };

        // Act
        await PublishOnOpenPullRequestAsync(
            new StubIssueContentQueries(pullRequestDescription: Result<string>.Ok(EarlierBody)),
            commands: commands);

        // Assert
        PublishFailedRun failed = (await LoadRunAsync()).ShouldBeOfType<PublishFailedRun>();
        AssertRetryScheduledAfterTheFirstDelay(failed);
        failed.PublishedAt.ShouldNotBeNull();
        _events.Captured.OfType<WorkerRunTokenRejected>().ShouldHaveSingleItem()
            .ShouldBe(new WorkerRunTokenRejected(failed.Id, _repositoryId.Value));
        commands.Summaries.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARejectedSummaryPost_RetriesWithBackoffAndTellsMonitoring()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        RecordingRunPublishingCommands commands = new() { PostError = RunPublishingErrors.Rejected("returned 401.") };

        // Act
        await PublishOnOpenPullRequestAsync(new StubIssueContentQueries(), commands: commands);

        // Assert
        PublishFailedRun failed = (await LoadRunAsync()).ShouldBeOfType<PublishFailedRun>();
        AssertRetryScheduledAfterTheFirstDelay(failed);
        failed.PublishedAt.ShouldNotBeNull();
        _events.Captured.OfType<WorkerRunTokenRejected>().ShouldHaveSingleItem()
            .ShouldBe(new WorkerRunTokenRejected(failed.Id, _repositoryId.Value));
        _events.Captured.OfType<WorkerRunFailedEvent>().ShouldBeEmpty();
    }

    [Fact]
    public async Task ARetryAfterARejectedSummaryPost_PostsTheSummaryWithoutPushingOrOpeningAgain()
    {
        // Arrange
        SeedPublishingRun(new RunExit(0, OomKilled: false, RunStopReason.Exited, DateTimeOffset.UtcNow));
        FakePublisher publisher = new FakePublisher().WithPublishResults(new PublishResult.Published(Head, 3, ["fix: b"], [], []));
        StubPostExitProviderQueries provider = new(
            hasCommits: true,
            mergeRequest: new MergeRequestByBranch(MergeRequestPresence.Open, OpenPullRequestUrl));
        await RunPublisherAsync(
            publisher,
            provider,
            commands: new RecordingRunPublishingCommands { PostError = RunPublishingErrors.Rejected("returned 401.") });
        await StartScheduledRetryAsync();
        RecordingRunPublishingCommands commands = new();

        // Act
        await RunPublisherAsync(publisher, provider, commands: commands);

        // Assert
        publisher.PublishRequests.ShouldHaveSingleItem();
        commands.ShouldSatisfyAllConditions(
            retry => retry.Opened.ShouldBeEmpty(),
            retry => retry.Summaries.ShouldHaveSingleItem().PullRequestUrl.ShouldBe(OpenPullRequestUrl));
    }
}
