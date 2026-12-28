using System.Text.Json;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.Webhooks.Delivery;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Webhooks.Delivery.WebhookRelevanceTests;

public sealed class MapPush
{
    private static readonly MonitoredRepositoryId RepoId = MonitoredRepositoryId.New();

    private static readonly WebhookTrackingContext Tracked = new(
        new HashSet<int>(),
        [],
        [],
        AwaitingInputIssues: [new AwaitingInputThread(70, null, "feat/70-continue")]);

    private static NudgeKey? Map(string pushedRef)
    {
        using JsonDocument document = JsonDocument.Parse($$"""{"ref":"{{pushedRef}}"}""");
        return WebhookRelevance.MapPush(RepoId, Tracked, document.RootElement);
    }

    [Fact]
    public void WhenThePushMovesAnAwaitingInputResumeBranch_NudgesItsAwaitingInputPass() =>
        Map("refs/heads/feat/70-continue").ShouldBe(new NudgeKey(RepoId, NudgePass.AwaitingInput, 70));

    [Theory]
    [InlineData("refs/heads/main")]
    [InlineData("refs/heads/feat/71-other")]
    public void WhenThePushMovesAnyOtherBranch_NudgesTheRepositorysReviewConflictCheck(string pushedRef) =>
        Map(pushedRef).ShouldBe(new NudgeKey(RepoId, NudgePass.ReviewConflict));

    [Theory]
    [InlineData("refs/tags/v1.0.0")]
    [InlineData("refs/tags/feat/70-continue")]
    public void WhenThePushIsATag_ReturnsNull(string pushedRef) =>
        Map(pushedRef).ShouldBeNull();
}
