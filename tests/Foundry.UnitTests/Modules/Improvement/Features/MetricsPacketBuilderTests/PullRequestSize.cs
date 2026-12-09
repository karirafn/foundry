using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class PullRequestSize : MetricsPacketBuilderFixture
{
    private readonly MonitoredRepositoryId _repositoryId = MonitoredRepositoryId.New();
    private readonly IssueId _issueId = IssueId.New();

    public PullRequestSize()
    {
        Issues.Merged.Add(new MergedIssue(_issueId, _repositoryId, Now.AddHours(-1), Kind: null));
        Workers.ReviewedChanges.Add(new ReviewedChange(
            _issueId.Value,
            WorkerRunId.New(),
            Now.AddHours(-2),
            [],
            [new ReviewedLineRange("src/a.cs", 1, 7, ReviewedPathClass.Production)]));
    }

    [Fact]
    public async Task ThePacketComposesTheFiguresFromTheMergedIssuesAndTheirLatestReviewedChanges()
    {
        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry size = Entry(packet, "improvement.pull_request_size.p50");
        (size.Value, size.Denominator).ShouldBe((7m, 1m));
        MetricEntry noTests = Entry(packet, $"improvement.no_test_lines.{_repositoryId.Value}");
        (noTests.Value, noTests.Denominator).ShouldBe((1m, 1m));
    }
}
