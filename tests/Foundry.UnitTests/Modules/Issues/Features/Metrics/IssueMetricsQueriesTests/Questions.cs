using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Monitoring.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.Metrics.IssueMetricsQueriesTests;

public sealed class Questions : IssueMetricsQueriesFixture
{
    private async Task<AwaitingInputIssue> AskedAsync(DateTimeOffset askedAt)
    {
        AwaitingInputIssue awaiting = NewIssue(at: askedAt).AwaitingInputPosted(askedAt.AddMinutes(1));
        return await AddAsync(awaiting);
    }

    private async Task AnswerAsync(AwaitingInputIssue awaiting, string reply, DateTimeOffset answeredAt) =>
        await StepAsync(awaiting, awaiting.ProvideInput(ClarificationInput.FromComments(reply), answeredAt, answeredAt));

    [Fact]
    public async Task QuestionRoundsCountTheRoundsAskedInTheWindow()
    {
        // Arrange
        AwaitingInputIssue first = await AskedAsync(T0);
        AwaitingInputIssue second = await AskedAsync(T0.AddHours(1));
        AwaitingInputIssue beforeWindow = await AskedAsync(WindowStart.AddDays(-1));
        await AnswerAsync(beforeWindow, "ok", T0.AddHours(2));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric rounds = Metric(metrics, IssueMetricIds.QuestionRounds);
        (rounds.Value, rounds.Denominator).ShouldBe((2m, 3));
        rounds.IssueIds.ShouldBe([second.Id, first.Id]);
    }

    [Fact]
    public async Task ABareReplyIsOneShortCommentAnsweringARoundInTheWindow()
    {
        // Arrange
        AwaitingInputIssue bare = await AskedAsync(T0);
        await AnswerAsync(bare, " ok ", T0.AddHours(1));
        AwaitingInputIssue tenCharacters = await AskedAsync(T0);
        await AnswerAsync(tenCharacters, "0123456789", T0.AddHours(2));
        AwaitingInputIssue full = await AskedAsync(T0);
        await AnswerAsync(full, "Use the second option, please.", T0.AddHours(3));
        AwaitingInputIssue continued = await AskedAsync(T0);
        await StepAsync(continued, continued.ContinueWithoutAnswer(T0.AddHours(4)));
        AwaitingInputIssue askedEarlier = await AskedAsync(WindowStart.AddDays(-1));
        await AnswerAsync(askedEarlier, "yes", T0.AddHours(5));

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric bareReplies = Metric(metrics, IssueMetricIds.BareReplies);
        (bareReplies.Value, bareReplies.Denominator).ShouldBe((3m, 5));
        bareReplies.IssueIds.ShouldBe([askedEarlier.Id, tenCharacters.Id, bare.Id]);
    }

    [Fact]
    public async Task AnAnswerAfterTheWindowIsNotABareReplyInIt()
    {
        // Arrange
        AwaitingInputIssue awaiting = await AskedAsync(T0);
        await AnswerAsync(awaiting, "ok", WindowEnd);

        // Act
        IssueLifecycleMetrics metrics = await MetricsAsync();

        // Assert
        IssueMetric bareReplies = Metric(metrics, IssueMetricIds.BareReplies);
        (bareReplies.Value, bareReplies.Denominator).ShouldBe((0m, 0));
    }
}
