using Foundry.Modules.Issues.Contracts;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Contracts.IssueMetricIdsTests;

public sealed class Direction
{
    public static TheoryData<IssueMetricDefinition, MetricDirection> Definitions => new()
    {
        { IssueMetricIds.RevisionsByTrigger("checks"), MetricDirection.None },
        { IssueMetricIds.RoundsMax, MetricDirection.None },
        { IssueMetricIds.RoundsDistribution(2), MetricDirection.None },
        { IssueMetricIds.QuestionRounds, MetricDirection.LowerIsBetter },
        { IssueMetricIds.BareReplies, MetricDirection.LowerIsBetter },
        { IssueMetricIds.DemandEscalations, MetricDirection.LowerIsBetter },
        { IssueMetricIds.DemandEscalationsByCause("checks"), MetricDirection.None },
        { IssueMetricIds.DemandingWithoutRevision, MetricDirection.HigherIsBetter },
        { IssueMetricIds.TimeInStepP50("implement"), MetricDirection.None },
        { IssueMetricIds.TimeInStepP90("implement"), MetricDirection.None },
        { IssueMetricIds.OperatorInterventions, MetricDirection.LowerIsBetter },
        { IssueMetricIds.OperatorInterventionsByState("queued"), MetricDirection.LowerIsBetter },
        { IssueMetricIds.FlakyChecks, MetricDirection.LowerIsBetter },
        { IssueMetricIds.DetectionToClaimP50, MetricDirection.LowerIsBetter },
        { IssueMetricIds.DetectionToClaimP90, MetricDirection.LowerIsBetter },
        { IssueMetricIds.ChecksPassFirstPush, MetricDirection.HigherIsBetter },
        { IssueMetricIds.ChecksPassByRunKind("fresh"), MetricDirection.HigherIsBetter },
        { IssueMetricIds.OutsideCommits, MetricDirection.LowerIsBetter },
        { IssueMetricIds.NeverUsedStatesWindowBeyondEver, MetricDirection.None },
        { IssueMetricIds.NeverUsedStatesEver, MetricDirection.None },
        { IssueMetricIds.NeverUsedCausesWindowBeyondEver, MetricDirection.None },
        { IssueMetricIds.NeverUsedCausesEver, MetricDirection.None },
    };

    [Theory]
    [MemberData(nameof(Definitions))]
    public void EachFigureDeclaresWhichWayIsBetter(IssueMetricDefinition definition, MetricDirection expected)
    {
        // Assert
        definition.Direction.ShouldBe(expected);
    }

    [Fact]
    public void AMetricCarriesItsDefinitionsDirection()
    {
        // Act
        IssueMetric metric = new(IssueMetricIds.FlakyChecks, 1m, 2, []);

        // Assert
        metric.Direction.ShouldBe(MetricDirection.LowerIsBetter);
    }
}
