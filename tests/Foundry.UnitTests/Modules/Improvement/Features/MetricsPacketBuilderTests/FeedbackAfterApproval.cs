using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class FeedbackAfterApproval : MetricsPacketBuilderFixture
{
    private readonly IssueId _issueId = IssueId.New();
    private readonly WorkerRunId _runId = WorkerRunId.New();

    public FeedbackAfterApproval()
    {
        Workers.Approvals.Add(new ReviewApproval(_issueId.Value, _runId, Now.AddHours(-3), ReviewVerdictOutcome.Approved, null));
        Issues.ReviewHistories.Add(new PersonReviewHistory(
            _issueId,
            [new PersonReviewStay(Now.AddHours(-2), Now.AddHours(-1))],
            [Now.AddHours(-1)]));
    }

    [Fact]
    public async Task ThePacketComposesTheFeedbackFromTheApprovalsAndTheirIssuesReviewHistory()
    {
        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry approved = Entry(packet, "improvement.feedback_after_approval.approved");
        (approved.Value, approved.Denominator).ShouldBe((1m, 1m));
        approved.RunIds.ShouldBe([_runId.Value]);
    }
}
