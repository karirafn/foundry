using System.Text.Json;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.Webhooks.Delivery;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Webhooks.Delivery.GitLabWebhookEventMapperTests;

public sealed class Map
{
    private static readonly MonitoredRepositoryId RepoId = MonitoredRepositoryId.New();
    private static readonly DateTimeOffset At = new(2026, 11, 4, 12, 0, 0, TimeSpan.Zero);

    // Issue 10 is tracked and blocked by untracked issue 77; 20 is in review on MR 21;
    // 30 is checks-pending on MR 31; 40 awaits input on its own thread; 50 awaits input on MR 51 of branch
    // feat/50-revise; 70 awaits input on its own thread with commits on feat/70-continue; 60 is in review with checks that are not passed on MR 61.
    // 80 is triage_failed; 90's spec is watched.
    private static readonly WebhookTrackingContext Tracked = new(
        new HashSet<int> { 10, 20, 30, 40, 50, 60, 80, 90 },
        [
            new ReviewIssueInfo(20, "https://gitlab.com/group/sub/project/-/merge_requests/21", At, null, ChecksPassed: true, IsPullRequestMarkedReady: false, "feat/20-fix", At, 0, 2),
            new ReviewIssueInfo(60, "https://gitlab.com/group/sub/project/-/merge_requests/61", At, null, ChecksPassed: false, IsPullRequestMarkedReady: false, "feat/60-fix", At, 0, 2),
        ],
        [new ChecksPendingIssueInfo(30, "https://gitlab.com/group/sub/project/-/merge_requests/31", At, At, "feat/30-branch")],
        new HashSet<int> { 77, 20 },
        [
            new AwaitingInputThread(40, null, null),
            new AwaitingInputThread(50, "https://gitlab.com/group/sub/project/-/merge_requests/51", "feat/50-revise"),
            new AwaitingInputThread(70, null, "feat/70-continue"),
        ],
        new HashSet<int> { 80 },
        new HashSet<int> { 90 });

    private static IReadOnlyList<NudgeKey> MapEvent(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        return GitLabWebhookEventMapper.Map(document.RootElement, RepoId, Tracked);
    }

    [Theory]
    [InlineData("issue")]
    [InlineData("work_item")]
    public void WhenIssueEventForTrackedIssue_NudgesIssueListing(string objectKind)
    {
        MapEvent($$"""{"object_kind":"{{objectKind}}","object_attributes":{"iid":10,"action":"update"},"labels":[]}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListing)]);
    }

    [Theory]
    [InlineData("issue")]
    [InlineData("work_item")]
    public void WhenAnIssueAwaitingInputOnItsOwnThreadIsUpdated_NudgesIssueListingAndItsAwaitingInputPass(string objectKind)
    {
        MapEvent($$"""{"object_kind":"{{objectKind}}","object_attributes":{"iid":40,"action":"update"},"labels":[]}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListing), new NudgeKey(RepoId, NudgePass.AwaitingInput, 40)]);
    }

    [Theory]
    [InlineData("issue")]
    [InlineData("work_item")]
    public void WhenATriageFailedIssueIsUpdated_NudgesIssueListingAndItsFailedTriageEditStep(string objectKind)
    {
        MapEvent($$"""{"object_kind":"{{objectKind}}","object_attributes":{"iid":80,"action":"update"},"labels":[]}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListing), new NudgeKey(RepoId, NudgePass.TriageFailedEdit, 80)]);
    }

    [Theory]
    [InlineData("issue")]
    [InlineData("work_item")]
    public void WhenASpecWatchedIssueIsUpdated_NudgesIssueListingAndItsSpecRewriteStep(string objectKind)
    {
        MapEvent($$"""{"object_kind":"{{objectKind}}","object_attributes":{"iid":90,"action":"update"},"labels":[]}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListing), new NudgeKey(RepoId, NudgePass.SpecRewrite, 90)]);
    }

    [Fact]
    public void WhenAnUpdateConcernsEveryPerIssueStep_NudgesTheListingThenAwaitingInputThenFailedTriageThenSpecRewrite()
    {
        WebhookTrackingContext everyStep = Tracked with
        {
            TriageFailedIssueNumbers = new HashSet<int> { 40 },
            SpecWatchedIssueNumbers = new HashSet<int> { 40 },
        };
        using JsonDocument document = JsonDocument.Parse("""{"object_kind":"issue","object_attributes":{"iid":40,"action":"update"},"labels":[]}""");

        GitLabWebhookEventMapper.Map(document.RootElement, RepoId, everyStep).ShouldBe(
        [
            new NudgeKey(RepoId, NudgePass.IssueListing),
            new NudgeKey(RepoId, NudgePass.AwaitingInput, 40),
            new NudgeKey(RepoId, NudgePass.TriageFailedEdit, 40),
            new NudgeKey(RepoId, NudgePass.SpecRewrite, 40),
        ]);
    }

    [Theory]
    [InlineData(80)]
    [InlineData(90)]
    public void WhenAWatchedIssueIsReopened_NudgesOnlyIssueListing(int iid)
    {
        MapEvent($$$"""{"object_kind":"issue","object_attributes":{"iid":{{{iid}}},"action":"reopen"},"labels":[]}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListing)]);
    }

    [Fact]
    public void WhenAnIssueAwaitingInputOnItsMergeRequestIsUpdated_NudgesIssueListing()
    {
        MapEvent("""{"object_kind":"issue","object_attributes":{"iid":50,"action":"update"},"labels":[]}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListing)]);
    }

    [Fact]
    public void WhenAnIssueAwaitingInputOnItsOwnThreadIsReopened_NudgesIssueListing()
    {
        MapEvent("""{"object_kind":"issue","object_attributes":{"iid":40,"action":"reopen"},"labels":[]}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListing)]);
    }

    [Fact]
    public void WhenConfidentialIssueEventForTrackedIssue_NudgesIssueListing()
    {
        MapEvent("""{"object_kind":"issue","event_type":"confidential_issue","object_attributes":{"iid":10,"action":"update","confidential":true}}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListing)]);
    }

    [Fact]
    public void WhenIssueEventForUntrackedIssueWithTriggerLabel_NudgesIssueListing()
    {
        MapEvent("""{"object_kind":"issue","object_attributes":{"iid":99,"action":"open"},"labels":[{"title":"Foundry"}]}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListing)]);
    }

    [Fact]
    public void WhenTriggerLabelRemovedFromUntrackedIssue_NudgesIssueListing()
    {
        MapEvent("""{"object_kind":"issue","object_attributes":{"iid":99,"action":"update"},"labels":[],"changes":{"labels":{"previous":[{"title":"foundry"}],"current":[]}}}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListing)]);
    }

    [Fact]
    public void WhenIssueEventForUntrackedIssueWithoutTriggerLabel_IsDropped()
    {
        MapEvent("""{"object_kind":"issue","object_attributes":{"iid":99,"action":"open"},"labels":[{"title":"bug"}]}""")
            .ShouldBeEmpty();
    }

    [Fact]
    public void WhenTrackedReviewIssueCloses_NudgesListingAndEveryClosurePass()
    {
        MapEvent("""{"object_kind":"issue","object_attributes":{"iid":60,"action":"close"},"labels":[]}""")
            .ShouldBe(ClosureKeys(60));
    }

    [Fact]
    public void WhenUntrackedIssueCloses_NudgesNoClosurePass()
    {
        MapEvent("""{"object_kind":"issue","object_attributes":{"iid":99,"action":"close"},"labels":[]}""")
            .ShouldBeEmpty();
    }

    [Fact]
    public void WhenTrackedBlockerCloses_NudgesListingAndDependenciesThenClosurePasses()
    {
        MapEvent("""{"object_kind":"issue","object_attributes":{"iid":20,"action":"close"},"labels":[]}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListingAndDependencies), .. ClosureKeys(20).Skip(1)]);
    }

    private static NudgeKey[] ClosureKeys(int issueNumber) =>
    [
        new NudgeKey(RepoId, NudgePass.IssueListing),
        new NudgeKey(RepoId, NudgePass.Review, issueNumber),
        new NudgeKey(RepoId, NudgePass.Checks, issueNumber),
        new NudgeKey(RepoId, NudgePass.Rebase, issueNumber),
        new NudgeKey(RepoId, NudgePass.Merge, issueNumber),
        new NudgeKey(RepoId, NudgePass.AwaitingInput, issueNumber),
    ];

    [Fact]
    public void WhenBlockerOfTrackedIssueCloses_NudgesListingAndDependencies()
    {
        MapEvent("""{"object_kind":"issue","object_attributes":{"iid":77,"action":"close"},"labels":[]}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.IssueListingAndDependencies)]);
    }

    [Fact]
    public void WhenBlockerOfTrackedIssueIsEditedWithoutClosing_IsDropped()
    {
        MapEvent("""{"object_kind":"issue","object_attributes":{"iid":77,"action":"update"},"labels":[]}""")
            .ShouldBeEmpty();
    }

    [Fact]
    public void WhenMergeRequestEventForReviewIssue_NudgesReviewPassForOwningIssue()
    {
        MapEvent("""{"object_kind":"merge_request","object_attributes":{"iid":21,"source_branch":"other-branch"}}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.Review, 20)]);
    }

    [Fact]
    public void WhenMergeRequestEventMatchesWorkerBranch_NudgesReviewPassForOwningIssue()
    {
        MapEvent("""{"object_kind":"merge_request","object_attributes":{"iid":500,"source_branch":"feat/20-thing"}}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.Review, 20)]);
    }

    [Fact]
    public void WhenMergeRequestEventForChecksPendingIssue_NudgesChecksPass()
    {
        MapEvent("""{"object_kind":"merge_request","object_attributes":{"iid":31,"source_branch":"feat/30-x"}}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.Checks, 30)]);
    }

    [Fact]
    public void WhenMergeRequestEventForUntrackedMergeRequest_IsDropped()
    {
        MapEvent("""{"object_kind":"merge_request","object_attributes":{"iid":500,"source_branch":"main"}}""")
            .ShouldBeEmpty();
    }

    [Theory]
    [InlineData("note")]
    [InlineData("confidential_note")]
    public void WhenCommentOnReviewMergeRequest_NudgesReviewPass(string eventType)
    {
        MapEvent($$$"""{"object_kind":"note","event_type":"{{{eventType}}}","object_attributes":{"noteable_type":"MergeRequest"},"merge_request":{"iid":21,"source_branch":"x"}}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.Review, 20)]);
    }

    [Fact]
    public void WhenCommentOnIssue_IsDropped()
    {
        MapEvent("""{"object_kind":"note","object_attributes":{"noteable_type":"Issue"},"issue":{"iid":10}}""")
            .ShouldBeEmpty();
    }

    [Theory]
    [InlineData("note")]
    [InlineData("confidential_note")]
    public void WhenCommentOnAwaitingInputIssueWithoutMergeRequest_NudgesAwaitingInputPass(string eventType)
    {
        MapEvent($$$"""{"object_kind":"note","event_type":"{{{eventType}}}","object_attributes":{"noteable_type":"Issue"},"issue":{"iid":40}}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.AwaitingInput, 40)]);
    }

    [Fact]
    public void WhenCommentOnAwaitingInputWorkItem_NudgesAwaitingInputPass()
    {
        MapEvent("""{"object_kind":"note","object_attributes":{"noteable_type":"WorkItem"},"work_item":{"iid":40}}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.AwaitingInput, 40)]);
    }

    [Fact]
    public void WhenCommentOnAwaitingInputIssueWhoseQuestionIsOnItsMergeRequest_IsDropped()
    {
        MapEvent("""{"object_kind":"note","object_attributes":{"noteable_type":"Issue"},"issue":{"iid":50}}""")
            .ShouldBeEmpty();
    }

    [Fact]
    public void WhenCommentOnAwaitingInputMergeRequest_NudgesAwaitingInputPass()
    {
        MapEvent("""{"object_kind":"note","object_attributes":{"noteable_type":"MergeRequest"},"merge_request":{"iid":51,"source_branch":"feat/50-thing"}}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.AwaitingInput, 50)]);
    }

    [Fact]
    public void WhenMergeRequestEventOnAwaitingInputMergeRequest_IsDropped()
    {
        MapEvent("""{"object_kind":"merge_request","object_attributes":{"iid":51,"source_branch":"feat/50-thing"}}""")
            .ShouldBeEmpty();
    }

    [Theory]
    [InlineData("success")]
    [InlineData("failed")]
    [InlineData("canceled")]
    [InlineData("manual")]
    public void WhenFinishedPipelineForChecksPendingMergeRequest_NudgesChecksPass(string status)
    {
        MapEvent($$$"""{"object_kind":"pipeline","object_attributes":{"ref":"main","status":"{{{status}}}"},"merge_request":{"iid":31}}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.Checks, 30)]);
    }

    [Fact]
    public void WhenFinishedPipelineOnWorkerBranch_NudgesChecksPass()
    {
        MapEvent("""{"object_kind":"pipeline","object_attributes":{"ref":"feat/30-x","status":"success"},"merge_request":null}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.Checks, 30)]);
    }

    [Theory]
    [InlineData("running")]
    [InlineData("pending")]
    [InlineData("created")]
    public void WhenPipelineStillRunning_IsDropped(string status)
    {
        MapEvent($$$"""{"object_kind":"pipeline","object_attributes":{"ref":"feat/30-x","status":"{{{status}}}"},"merge_request":{"iid":31}}""")
            .ShouldBeEmpty();
    }

    [Fact]
    public void WhenFinishedPipelineForReviewIssueWithChecksPassed_IsDropped()
    {
        // A passed verdict is never re-read, so nudging its review pass would only waste reads.
        MapEvent("""{"object_kind":"pipeline","object_attributes":{"ref":"feat/20-thing","status":"success"},"merge_request":{"iid":21}}""")
            .ShouldBeEmpty();
    }

    [Theory]
    [InlineData("success")]
    [InlineData("failed")]
    public void WhenFinishedPipelineForReviewMergeRequestWithChecksNotPassed_NudgesReviewPass(string status)
    {
        MapEvent($$$"""{"object_kind":"pipeline","object_attributes":{"ref":"main","status":"{{{status}}}"},"merge_request":{"iid":61}}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.Review, 60)]);
    }

    [Fact]
    public void WhenFinishedPipelineOnReviewBranchWithChecksNotPassed_NudgesReviewPass()
    {
        MapEvent("""{"object_kind":"pipeline","object_attributes":{"ref":"feat/60-x","status":"success"},"merge_request":null}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.Review, 60)]);
    }

    [Fact]
    public void WhenRunningPipelineForReviewIssueWithChecksNotPassed_IsDropped()
    {
        MapEvent("""{"object_kind":"pipeline","object_attributes":{"ref":"feat/60-x","status":"running"},"merge_request":{"iid":61}}""")
            .ShouldBeEmpty();
    }

    [Fact]
    public void WhenFinishedPipelineMatchesChecksPendingAndReviewIssue_NudgesChecksPass()
    {
        MapEvent("""{"object_kind":"pipeline","object_attributes":{"ref":"feat/30-x","status":"success"},"merge_request":{"iid":61}}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.Checks, 30)]);
    }

    [Theory]
    [InlineData("tag_push")]
    [InlineData("build")]
    public void WhenUnmappedKind_IsDropped(string objectKind)
    {
        MapEvent($$"""{"object_kind":"{{objectKind}}","ref":"refs/heads/feat/20-thing"}""")
            .ShouldBeEmpty();
    }

    [Theory]
    [InlineData("refs/heads/feat/50-revise", 50)]
    [InlineData("refs/heads/feat/70-continue", 70)]
    public void WhenPushMovesTheResumeBranchOfAnAwaitingInputIssue_NudgesItsAwaitingInputPass(string pushedRef, int issueNumber)
    {
        MapEvent($$"""{"object_kind":"push","event_name":"push","before":"95790bf891e76fee5e1747ab589903a6a1f80f22","after":"da1560886d4f094c3e6c9ef40349f7d38b5d27d7","ref":"{{pushedRef}}"}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.AwaitingInput, issueNumber)]);
    }

    [Theory]
    [InlineData("refs/heads/main")]
    [InlineData("refs/heads/feat/20-thing")]
    public void WhenPushMovesABranchFoundryDoesNotTrack_NudgesTheReviewConflictCheck(string pushedRef)
    {
        MapEvent($$"""{"object_kind":"push","event_name":"push","ref":"{{pushedRef}}"}""")
            .ShouldBe([new NudgeKey(RepoId, NudgePass.ReviewConflict)]);
    }

    [Fact]
    public void WhenPushIsATag_IsDropped()
    {
        string pushedRef = "refs/tags/feat/70-continue";

        MapEvent($$"""{"object_kind":"push","event_name":"push","ref":"{{pushedRef}}"}""")
            .ShouldBeEmpty();
    }

    [Fact]
    public void NeedsTrackingContext_IsTrueForAPush()
    {
        GitLabWebhookEventMapper.NeedsTrackingContext("push").ShouldBeTrue();
    }
}
