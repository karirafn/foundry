using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

/// <summary>
/// A packet shaped like the live one: 242 entries plus 90 more of the same shape, grouped families sharing their
/// definitions, 5 ids each and never-used lists of live length.
/// </summary>
public sealed class LiveSize : MetricsPacketBuilderFixture
{
    private static readonly string[] Roles = ["implement", "review", "triage", "retrospective", "postmortem", "rebase"];

    [Fact]
    public async Task WhenAPacketHasLiveShapeAnd332Entries_NothingIsCutAndItsJsonIsUnder160KB()
    {
        // Arrange
        AddWorkerFamilies();
        AddIssueFamilies();
        AddNeverUsedLists();

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        packet.Entries.Count.ShouldBeGreaterThanOrEqualTo(332);
        packet.TruncatedLists.ShouldBeEmpty();
        packet.ToJson().Length.ShouldBeLessThan(160 * 1024);
    }

    [Fact]
    public async Task WhenEveryEntryWithADirectionOfALiveShapedPacketHasATrend_TheGroupCutKeepsItsJsonUnder160KB()
    {
        // Arrange: the latest finished week and the eight before it, each with every entry's value.
        AddWorkerFamilies();
        AddIssueFamilies();
        AddNeverUsedLists();
        DateTimeOffset latestWeek = new(2026, 11, 23, 0, 0, 0, TimeSpan.Zero);
        for (int week = 0; week <= 8; week++)
        {
            await StoreWeekSnapshotAsync(latestWeek.AddDays(-7 * week));
        }

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        packet.ToJson().Length.ShouldBeLessThan(160 * 1024);
        packet.Entries.Count(e => e.Trend is not null).ShouldBeGreaterThanOrEqualTo(200);
    }

    private void AddWorkerFamilies()
    {
        WorkerRunDimension[] splitDimensions =
            [WorkerRunDimension.Role, WorkerRunDimension.Demand, WorkerRunDimension.Model, WorkerRunDimension.Kind];
        foreach (WorkerTokenKind kind in Enum.GetValues<WorkerTokenKind>())
        {
            foreach (WorkerRunDimension dimension in splitDimensions)
            {
                AddWorker(Keys(6, "claude-opus-5"), key => WorkerMetricIds.Tokens(kind, dimension, key));
            }
        }

        foreach (WorkerRunDimension dimension in splitDimensions)
        {
            AddWorker(Keys(6, "claude-opus-5"), key => WorkerMetricIds.Cost(dimension, key));
            AddWorker(Keys(6, "claude-opus-5"), key => WorkerMetricIds.Turns(dimension, key));
        }

        foreach (MonitoredRepositoryId repositoryId in Enumerable.Range(0, 6).Select(_ => MonitoredRepositoryId.New()))
        {
            Workers.Metrics.Add(new WorkerMetric(
                WorkerMetricIds.Cost(WorkerRunDimension.Repository, repositoryId.Value.ToString()),
                123456.78m,
                40,
                [.. Enumerable.Range(0, WorkerMetric.MaxRunIds).Select(_ => WorkerRunId.New())],
                unknownCount: 2,
                repositoryId: repositoryId));
        }

        foreach (string role in Roles)
        {
            AddWorker(Keys(4, "non_zero_exit"), category => WorkerMetricIds.Failures(role, category));
            AddWorker(Keys(5, "needs_input"), status => WorkerMetricIds.Verdicts(role, status));
        }

        AddWorker(Keys(8, "tooling_gap"), WorkerMetricIds.Friction);
        AddWorker(Keys(8, "correctness"), WorkerMetricIds.ReviewFindingsByCategory);
        AddWorker(Keys(15, "testing_1"), WorkerMetricIds.ReviewFindingsByPrinciple);
        AddWorker(Keys(4, "important"), WorkerMetricIds.ReviewFindingsBySeverity);
        AddWorker(Keys(3, "approved"), WorkerMetricIds.ReviewOutcomes);
        AddWorker(Keys(5, "dotnet"), WorkerMetricIds.MissingBinaries);
        AddWorker(Keys(5, "Bash"), WorkerMetricIds.FailedToolCalls);
        AddWorker(Keys(5, "dotnet"), WorkerMetricIds.RunsWithMissingBinary);
        AddWorker(Keys(5, "Bash"), WorkerMetricIds.RunsWithFailedCall);
        AddWorker(Keys(10, "csharp-nullable"), WorkerMetricIds.LanguageRuleLoaded);
        AddWorker(Keys(6, "csharp-unions"), WorkerMetricIds.LanguageSkillLoaded);
    }

    private void AddIssueFamilies()
    {
        AddIssue(Keys(12, "checks_pending"), IssueMetricIds.TimeInStepP50);
        AddIssue(Keys(12, "checks_pending"), IssueMetricIds.TimeInStepP90);
        AddIssue(Keys(5, "review_findings"), IssueMetricIds.RevisionsByTrigger);
        AddIssue(Keys(2, "failed_checks"), IssueMetricIds.DemandEscalationsByCause);
        AddIssue(Keys(6, "queued"), IssueMetricIds.OperatorInterventionsByState);
        AddIssue(
            [.. Enumerable.Range(1, 5).Select(round => round.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            round => IssueMetricIds.RoundsDistribution(int.Parse(round, System.Globalization.CultureInfo.InvariantCulture)));

        IssueMetricDefinition[] totals =
        [
            IssueMetricIds.RoundsMax,
            IssueMetricIds.QuestionRounds,
            IssueMetricIds.BareReplies,
            IssueMetricIds.DemandEscalations,
            IssueMetricIds.DemandingWithoutRevision,
            IssueMetricIds.OperatorInterventions,
            IssueMetricIds.FlakyChecks,
        ];
        foreach (IssueMetricDefinition total in totals)
        {
            Issues.Metrics.Add(new IssueMetric(total, 3m, 40, FiveIssues()));
        }
    }

    private void AddNeverUsedLists()
    {
        List<string> states = Keys(29, "rebase_pending");
        List<string> pairs = Keys(80, "rebase_pending:catch_up");
        List<string> categories = Keys(12, "non_zero_exit");
        Issues.NeverUsed.Add(new IssueNeverUsedTokens(IssueMetricIds.NeverUsedStatesEver, states[..10], 29));
        Issues.NeverUsed.Add(new IssueNeverUsedTokens(IssueMetricIds.NeverUsedStatesWindowBeyondEver, states[10..18], 29));
        Issues.NeverUsed.Add(new IssueNeverUsedTokens(IssueMetricIds.NeverUsedCausesEver, pairs[..50], 80));
        Issues.NeverUsed.Add(new IssueNeverUsedTokens(IssueMetricIds.NeverUsedCausesWindowBeyondEver, pairs[50..65], 80));
        Workers.NeverUsed.Add(new WorkerNeverUsedTokens(WorkerMetricIds.NeverUsedFailureCategoriesEver, categories[..4], 12));
        Workers.NeverUsed.Add(new WorkerNeverUsedTokens(WorkerMetricIds.NeverUsedFailureCategoriesWindowBeyondEver, categories[4..7], 12));
    }

    private void AddWorker(IEnumerable<string> keys, Func<string, WorkerMetricDefinition> definition)
    {
        foreach (string key in keys)
        {
            Workers.Metrics.Add(new WorkerMetric(
                definition(key),
                123456.78m,
                40,
                [.. Enumerable.Range(0, WorkerMetric.MaxRunIds).Select(_ => WorkerRunId.New())],
                unknownCount: 2));
        }
    }

    private void AddIssue(IEnumerable<string> keys, Func<string, IssueMetricDefinition> definition)
    {
        foreach (string key in keys)
        {
            Issues.Metrics.Add(new IssueMetric(definition(key), 98765.4m, 40, FiveIssues(), unknownCount: 1));
        }
    }

    private static List<IssueId> FiveIssues() => [.. Enumerable.Range(0, 5).Select(_ => IssueId.New())];

    private static List<string> Keys(int count, string stem) => [.. Enumerable.Range(1, count).Select(i => $"{stem}_{i}")];
}
