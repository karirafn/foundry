using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Events;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publisher.Rebase;
using Foundry.Shared;
using Foundry.UnitTests.Fakes.Workers;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Rebasing.BranchRebaserTests;

public sealed class RunsARequest
{
    private static readonly MonitoredRepositoryId RepositoryId = MonitoredRepositoryId.New();

    private static readonly DateTimeOffset EnteredAt = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);

    private const string CheckKey = "pr-head:default-head";

    private static readonly CommitSha Head = CommitSha.From("4f0c1b5a9e2d3c4b5a69788796a5b4c3d2e1f0a9");

    [Fact]
    public async Task ARequest_RunsThePublisherWithTheResolvedTokenIdentityAndPublishLimits()
    {
        // Arrange
        await using RebaserTestHost host = new();
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        RebaseRequest request = host.Publisher.RebaseRequests.ShouldHaveSingleItem();
        request.ShouldSatisfyAllConditions(
            () => request.CloneUrl.ShouldBe(RebaserTestHost.CloneUrl),
            () => request.GitPat.ShouldBe(RebaserTestHost.Token),
            () => request.Branch.ShouldBe(BranchName.From("feat/42-add-retry")),
            () => request.CheckOnly.ShouldBeFalse(),
            () => request.Identity.Name.ShouldBe("Octo Cat"),
            () => request.Identity.Email.ShouldBe("1+octocat@users.noreply.github.com"),
            () => request.Limits.MemoryLimitMb.ShouldBe(8192),
            () => request.Limits.CpuLimit.ShouldBe(2.0),
            () => request.Limits.PidsLimit.ShouldBe(512));
    }

    [Fact]
    public async Task ARunRequest_RaisesBranchRebaseCompletedWithTheEpisodeKeyAndOutcome()
    {
        // Arrange
        await using RebaserTestHost host = new(new FakePublisher().WithRebaseOutcomes(new RebaseOutcome.Rebased(Head)));
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Completed.ShouldHaveSingleItem().ShouldBe(
            new BranchRebaseCompleted(RepositoryId, 42, EnteredAt, new BranchRebaseOutcome.Rebased(Head)));
        host.Rebaser.Queued.ShouldBeEmpty();
    }

    [Fact]
    public async Task ACheckRequest_RunsThePublisherCheckOnly()
    {
        // Arrange
        await using RebaserTestHost host = new();
        await host.Rebaser.RequestCheckAsync(RepositoryId, 42, "feat/42-add-retry", CheckKey, TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        RebaseRequest request = host.Publisher.RebaseRequests.ShouldHaveSingleItem();
        request.ShouldSatisfyAllConditions(
            () => request.Branch.ShouldBe(BranchName.From("feat/42-add-retry")),
            () => request.CheckOnly.ShouldBeTrue());
    }

    [Fact]
    public async Task ACheckRequest_RaisesBranchRebaseCompletedWithItsCheckKeyAndNoEpisode()
    {
        // Arrange
        await using RebaserTestHost host = new(new FakePublisher().WithRebaseOutcomes(new RebaseOutcome.Clean()));
        await host.Rebaser.RequestCheckAsync(RepositoryId, 42, "feat/42-add-retry", CheckKey, TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Completed.ShouldHaveSingleItem().ShouldBe(
            new BranchRebaseCompleted(RepositoryId, 42, default, new BranchRebaseOutcome.Clean(), CheckKey));
        host.Rebaser.Queued.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public async Task ACheckRequestWithABlankCheckKey_IsRejected(string checkKey)
    {
        // Arrange
        await using RebaserTestHost host = new();

        // Act & Assert
        await Should.ThrowAsync<ArgumentException>(
            () => host.Rebaser.RequestCheckAsync(RepositoryId, 42, "feat/42-add-retry", checkKey, TestContext.Current.CancellationToken));
        host.Rebaser.Queued.ShouldBeEmpty();
    }

    [Fact]
    public async Task ACheckRequestWithAnEmptyBranchName_IsRejected()
    {
        // Arrange
        await using RebaserTestHost host = new();

        // Act & Assert
        await Should.ThrowAsync<ArgumentException>(
            () => host.Rebaser.RequestCheckAsync(RepositoryId, 42, " ", CheckKey, TestContext.Current.CancellationToken));
        host.Rebaser.Queued.ShouldBeEmpty();
    }

    private static readonly Dictionary<string, (RebaseOutcome Result, BranchRebaseOutcome Expected)> Mappings = new()
    {
        ["clean"] = (new RebaseOutcome.Clean(), new BranchRebaseOutcome.Clean()),
        ["up_to_date"] = (new RebaseOutcome.UpToDate(), new BranchRebaseOutcome.UpToDate()),
        ["rebased"] = (new RebaseOutcome.Rebased(Head), new BranchRebaseOutcome.Rebased(Head)),
        ["conflict"] = (new RebaseOutcome.Conflict(), new BranchRebaseOutcome.Conflict()),
        ["already_upstream"] = (new RebaseOutcome.AlreadyUpstream(), new BranchRebaseOutcome.AlreadyUpstream()),
        ["stale_head"] = (new RebaseOutcome.StaleHead(), new BranchRebaseOutcome.StaleHead()),
        ["force_push_protected"] = (new RebaseOutcome.ForcePushProtected(), new BranchRebaseOutcome.ForcePushProtected()),
        ["not_found"] = (new RebaseOutcome.NotFound(), new BranchRebaseOutcome.NotFound()),
        ["failed refused"] = (new RebaseOutcome.Failed("403", PublishFailureKind.Refused), new BranchRebaseOutcome.PermissionDenied()),
        ["failed rejected"] = (new RebaseOutcome.Failed("401", PublishFailureKind.Rejected), new BranchRebaseOutcome.PermissionDenied()),
        ["failed permanent"] = (new RebaseOutcome.Failed("invalid input", PublishFailureKind.Permanent), new BranchRebaseOutcome.PermissionDenied()),
        ["failed transient"] = (new RebaseOutcome.Failed("rate limit", PublishFailureKind.Transient), new BranchRebaseOutcome.Transient("rate limit")),
        ["failed unreachable"] = (new RebaseOutcome.Failed("dns", PublishFailureKind.Unreachable), new BranchRebaseOutcome.Transient("dns")),
    };

    [Theory]
    [InlineData("clean")]
    [InlineData("up_to_date")]
    [InlineData("rebased")]
    [InlineData("conflict")]
    [InlineData("already_upstream")]
    [InlineData("stale_head")]
    [InlineData("force_push_protected")]
    [InlineData("not_found")]
    [InlineData("failed refused")]
    [InlineData("failed rejected")]
    [InlineData("failed permanent")]
    [InlineData("failed transient")]
    [InlineData("failed unreachable")]
    public async Task ThePublishersOutcome_MapsOntoTheBranchRebaseOutcome(string publisherResult)
    {
        // Arrange
        (RebaseOutcome result, BranchRebaseOutcome expected) = Mappings[publisherResult];
        await using RebaserTestHost host = new(new FakePublisher().WithRebaseOutcomes(result));
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Completed.ShouldHaveSingleItem().Outcome.ShouldBe(expected);
    }

    [Fact]
    public async Task ARepositoryWithNoDispatchInfo_IsPermissionDeniedWithoutRunningThePublisher()
    {
        // Arrange
        await using RebaserTestHost host = new(hasDispatchInfo: false);
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Completed.ShouldHaveSingleItem().Outcome.ShouldBe(new BranchRebaseOutcome.PermissionDenied());
        host.Publisher.RebaseRequests.ShouldBeEmpty();
    }

    [Fact]
    public async Task ARepositoryWithNoToken_IsPermissionDeniedWithoutRunningThePublisher()
    {
        // Arrange
        await using RebaserTestHost host = new(dispatchInfo: new RepositoryDispatchInfo(
            "owner/repo", RebaserTestHost.CloneUrl, AccountToken: null, new WorkerProvider.GitHub(), "https://api.github.com/repos/owner/repo", RebaserTestHost.Host));
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Completed.ShouldHaveSingleItem().Outcome.ShouldBe(new BranchRebaseOutcome.PermissionDenied());
        host.Publisher.RebaseRequests.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnIdentityReadThatFails_IsTransientWithItsReason()
    {
        // Arrange
        await using RebaserTestHost host = new(publishingCommands: new RecordingRunPublishingCommands
        {
            IdentityError = new Error("provider.timeout", "the provider timed out"),
        });
        await host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, "feat/42-add-retry", TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Completed.ShouldHaveSingleItem().Outcome.ShouldBe(
            new BranchRebaseOutcome.Transient("Reading the account identity failed: the provider timed out"));
        host.Publisher.RebaseRequests.ShouldBeEmpty();
    }

    [Fact]
    public async Task AnEmptyBranchName_IsRejectedWhenRequested()
    {
        // Arrange
        await using RebaserTestHost host = new();

        // Act & Assert
        await Should.ThrowAsync<ArgumentException>(
            () => host.Rebaser.RequestAsync(RepositoryId, 42, EnteredAt, " ", TestContext.Current.CancellationToken));
        host.Rebaser.Queued.ShouldBeEmpty();
    }

    [Fact]
    public async Task TwoRequests_RunConcurrently()
    {
        // Arrange
        TaskCompletionSource firstStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        FakePublisher publisher = new FakePublisher().WithRebaseHook(async (request, cancellationToken) =>
        {
            if (request.Branch.Value == "feat/1-first")
            {
                firstStarted.TrySetResult();
                // Finishes only once the second rebase has begun, which a sequential rebaser never reaches.
                await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);
            }
            else
            {
                secondStarted.TrySetResult();
            }
        });
        await using RebaserTestHost host = new(publisher);
        await host.Rebaser.RequestAsync(RepositoryId, 1, EnteredAt, "feat/1-first", TestContext.Current.CancellationToken);
        await host.Rebaser.RequestAsync(RepositoryId, 2, EnteredAt, "feat/2-second", TestContext.Current.CancellationToken);

        // Act
        await host.Rebaser.TickForTest(TestContext.Current.CancellationToken);

        // Assert
        host.Completed.Select(completed => completed.IssueNumber).Order().ShouldBe([1, 2]);
        host.Completed.ShouldAllBe(completed => completed.Outcome is BranchRebaseOutcome.UpToDate);
    }
}
