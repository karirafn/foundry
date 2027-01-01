using Foundry.Modules.Improvement.Features.Postmortems;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.Postmortems.PostmortemFrictionRuleTests;

public sealed class NeedsJudgment
{
    private static FinishedIssueDispatch Issue(
        IReadOnlyList<string>? states = null,
        IReadOnlyList<Clarification>? clarifications = null,
        bool demandEscalated = false) =>
        new(
            IssueId.From(Guid.NewGuid()),
            7,
            "Title",
            "owner/repo",
            new Uri("https://example.test/owner/repo.git"),
            MonitoredRepositoryId.From(Guid.NewGuid()),
            null!,
            "https://example.test/api/issues/7",
            [.. (states ?? ["completed"]).Select(state => new IssueTransitionFact(state, null, 1, null, null, DateTimeOffset.UnixEpoch))],
            clarifications ?? [],
            demandEscalated);

    private static IssueRunFact Run(string? failureCategory = null, string? verdict = "done") =>
        new(
            Guid.NewGuid(),
            "implement",
            failureCategory is null ? IssueRunFact.CompletedOutcome : IssueRunFact.FailedOutcome,
            failureCategory,
            verdict,
            [],
            0,
            0.5m,
            DateTimeOffset.UnixEpoch,
            [],
            []);

    [Fact]
    public void WhenTheIssueRanCleanly_NeedsNoJudgment()
    {
        // Act / Assert
        PostmortemFrictionRule.NeedsJudgment(Issue(), [Run()]).ShouldBeFalse();
    }

    [Theory]
    [InlineData("non_zero_exit")]
    [InlineData("timed_out")]
    [InlineData("turn_limit")]
    [InlineData("container_error")]
    [InlineData("verdict_invalid")]
    public void WhenARunFailedWithACategoryCodeCannotExplain_NeedsJudgment(string category)
    {
        // Act / Assert
        PostmortemFrictionRule.NeedsJudgment(Issue(), [Run(category)]).ShouldBeTrue();
    }

    [Theory]
    [InlineData("publish_failed")]
    [InlineData("fetch_failed")]
    [InlineData("token_rejected")]
    [InlineData("credits_exhausted")]
    [InlineData("usage_limited")]
    [InlineData("cancelled")]
    [InlineData("pr_closed")]
    [InlineData("auth_invalid")]
    [InlineData("host_interrupted")]
    public void WhenARunFailedWithACategoryCodeAlreadyNames_NeedsNoJudgment(string category)
    {
        // Act / Assert
        PostmortemFrictionRule.NeedsJudgment(Issue(), [Run(category)]).ShouldBeFalse();
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("invalid")]
    public void WhenARunsVerdictWasMissingOrInvalid_NeedsJudgment(string verdict)
    {
        // Act / Assert
        PostmortemFrictionRule.NeedsJudgment(Issue(), [Run(verdict: verdict)]).ShouldBeTrue();
    }

    [Fact]
    public void WhenTheIssueHadARevisionRound_NeedsJudgment()
    {
        // Act / Assert
        PostmortemFrictionRule.NeedsJudgment(Issue(states: ["review_in_progress", "revision_queued", "completed"]), [Run()])
            .ShouldBeTrue();
    }

    [Fact]
    public void WhenTheIssueHadAQuestionRound_NeedsJudgment()
    {
        // Arrange
        Clarification asked = Clarification.Ask(
            [new InputQuestion.Legacy("Which?", "Context.", "This one.")],
            DateTimeOffset.UnixEpoch,
            WorkerRunId.New());

        // Act / Assert
        PostmortemFrictionRule.NeedsJudgment(Issue(clarifications: [asked]), [Run()]).ShouldBeTrue();
    }

    [Fact]
    public void WhenTheIssuesDemandEscalated_NeedsJudgment()
    {
        // Act / Assert
        PostmortemFrictionRule.NeedsJudgment(Issue(demandEscalated: true), [Run()]).ShouldBeTrue();
    }
}
