using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.Webhooks.Delivery;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Webhooks.Delivery.WebhookRelevanceTests;

public sealed class MapIssueChange
{
    private static readonly MonitoredRepositoryId RepoId = MonitoredRepositoryId.New();

    // Issue 10 is tracked; 77 blocks a tracked issue and is itself tracked; 88 blocks one and is untracked.
    private static readonly WebhookTrackingContext Tracked = new(
        new HashSet<int> { 10, 77 },
        [],
        [],
        new HashSet<int> { 77, 88 });

    private static NudgeKey[] ClosureKeys(int issueNumber) =>
    [
        new NudgeKey(RepoId, NudgePass.Review, issueNumber),
        new NudgeKey(RepoId, NudgePass.Checks, issueNumber),
        new NudgeKey(RepoId, NudgePass.Rebase, issueNumber),
        new NudgeKey(RepoId, NudgePass.Merge, issueNumber),
        new NudgeKey(RepoId, NudgePass.AwaitingInput, issueNumber),
    ];

    [Fact]
    public void WhenKnownIssueCloses_ReturnsListingThenEachClosurePassOnce()
    {
        WebhookRelevance.MapIssueChange(RepoId, Tracked, 10, hasTriggerLabel: false, isEdit: false, isClose: true)
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListing), .. ClosureKeys(10)]);
    }

    [Fact]
    public void WhenUnknownLabeledIssueCloses_ReturnsOnlyListing()
    {
        WebhookRelevance.MapIssueChange(RepoId, Tracked, 99, hasTriggerLabel: true, isEdit: false, isClose: true)
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListing)]);
    }

    [Fact]
    public void WhenKnownIssueChangesWithoutClosing_ReturnsOnlyListing()
    {
        WebhookRelevance.MapIssueChange(RepoId, Tracked, 10, hasTriggerLabel: false, isEdit: false, isClose: false)
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListing)]);
    }

    [Fact]
    public void WhenKnownBlockerCloses_ReturnsDependencyListingThenClosurePasses()
    {
        WebhookRelevance.MapIssueChange(RepoId, Tracked, 77, hasTriggerLabel: false, isEdit: false, isClose: true)
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListingAndDependencies), .. ClosureKeys(77)]);
    }

    [Fact]
    public void WhenUnknownBlockerCloses_ReturnsOnlyDependencyListing()
    {
        WebhookRelevance.MapIssueChange(RepoId, Tracked, 88, hasTriggerLabel: false, isEdit: false, isClose: true)
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListingAndDependencies)]);
    }
}
