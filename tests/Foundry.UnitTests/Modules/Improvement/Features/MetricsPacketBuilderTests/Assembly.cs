using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Domain.Entities;
using Foundry.Modules.Workers.Contracts;
using Foundry.WebApi.Persistence;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class Assembly : MetricsPacketBuilderFixture
{
    [Fact]
    public async Task WhenBuilt_CoversTheLast30DaysAndAsksTheSourcesOverThem()
    {
        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        packet.WindowFrom.ShouldBe(Now.AddDays(-30));
        packet.WindowTo.ShouldBe(Now);
        Workers.Windows.ShouldBe([(Now.AddDays(-30), Now)]);
    }

    [Fact]
    public async Task WhenARunFigureIsReturned_CarriesItsIdDefinitionValueDenominatorAndRuns()
    {
        // Arrange
        WorkerRunId newer = WorkerRunId.New();
        WorkerRunId older = WorkerRunId.New();
        WorkerMetricDefinition definition = WorkerMetricIds.Failures("implement", "timeout");
        Workers.Metrics.Add(new WorkerMetric(definition, 2m, 8, [newer, older]));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry entry = Entry(packet, "workers.failures.implement.timeout");
        entry.Definition.ShouldBe(definition.Definition);
        entry.Value.ShouldBe(2m);
        entry.Denominator.ShouldBe(8m);
        entry.RunIds.ShouldBe([newer.Value, older.Value]);
        entry.NoData.ShouldBeFalse();
    }

    [Fact]
    public async Task WhenASourceFigureIsUnknown_ReportsItAsUnknownWithItsUnknownCount()
    {
        // Arrange
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Cost(WorkerRunDimension.Role, "review"), null, 0, [], unknownCount: 3));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry entry = Entry(packet, "workers.cost.by_role.review");
        entry.Value.ShouldBeNull();
        entry.UnknownCount.ShouldBe(3);
    }

    [Fact]
    public async Task WhenAnIssueFigureIsRepositoryScoped_ItsEntryCarriesTheRepositoryId()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        IssueId issueId = IssueId.New();
        Issues.Metrics.Add(new IssueMetric(IssueMetricIds.FlakyChecks, 1m, 2, [issueId]));
        Issues.Metrics.Add(new IssueMetric(IssueMetricIds.FlakyChecks, 1m, 1, [issueId], repositoryId));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry scoped = Entry(packet, $"issues.flaky_checks.{repositoryId.Value}");
        scoped.RepositoryId.ShouldBe(repositoryId);
        scoped.IssueIds.ShouldBe([issueId.Value]);
        Entry(packet, "issues.flaky_checks").RepositoryId.ShouldBeNull();
    }

    [Fact]
    public async Task WhenARunFigureIsRepositoryScoped_ItsEntryIdEndsInTheRepositoryIdAndCarriesIt()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        WorkerRunId runId = WorkerRunId.New();
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.PrepareP90, 9m, 2, [runId]));
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.PrepareP90, 4m, 1, [runId], repositoryId: repositoryId));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry scoped = Entry(packet, $"workers.phases.prepare.p90.{repositoryId.Value}");
        MetricEntry total = Entry(packet, "workers.phases.prepare.p90");
        packet.ShouldSatisfyAllConditions(
            () => (scoped.Value, scoped.RepositoryId).ShouldBe((4m, repositoryId)),
            () => scoped.RunIds.ShouldBe([runId.Value]),
            () => (total.Value, total.RepositoryId).ShouldBe((9m, null)));
    }

    [Fact]
    public async Task WhenAKeyedRunFigureIsRepositoryScoped_ItsEntryIdKeepsItsKeyOnceAndCarriesTheRepository()
    {
        // Arrange
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();
        Workers.Metrics.Add(new WorkerMetric(
            WorkerMetricIds.Cost(WorkerRunDimension.Repository, repositoryId.Value.ToString()),
            3m,
            1,
            [WorkerRunId.New()],
            repositoryId: repositoryId));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry cost = Entry(packet, $"workers.cost.by_repository.{repositoryId.Value}");
        (cost.Value, cost.RepositoryId).ShouldBe((3m, repositoryId));
    }

    [Fact]
    public async Task WhenAFigureHasNothingToCount_IsMarkedNoData()
    {
        // Arrange
        Issues.Metrics.Add(new IssueMetric(IssueMetricIds.BareReplies, 0m, 0, []));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry entry = Entry(packet, "issues.questions.bare_replies");
        entry.Value.ShouldBe(0m);
        entry.Denominator.ShouldBe(0m);
        entry.NoData.ShouldBeTrue();
    }

    [Fact]
    public async Task WhenASourceReturnsNoGroupedFigures_EachFamilyIsPresentAsNoData()
    {
        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        string[] families =
        [
            "workers.failures", "workers.verdicts", "workers.tokens", "workers.cost", "workers.turns",
            "workers.tool_errors", "workers.friction", "workers.review", "issues.revisions.by_trigger",
            "issues.rounds.distribution", "issues.time_in_step",
        ];
        foreach (string family in families)
        {
            MetricEntry entry = Entry(packet, family);
            (entry.Value, entry.Denominator, entry.NoData).ShouldBe((0m, 0m, true), family);
        }
    }

    [Fact]
    public async Task WhenAFamilyHasFigures_NoStandInIsAdded()
    {
        // Arrange
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.Friction("tooling"), 1m, 4, []));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        packet.Entries.ShouldNotContain(e => e.Id.Value == "workers.friction");
    }

    [Fact]
    public async Task WhenSpendPerIssueIsReturned_ItIsNotAnEntryOfItsOwn()
    {
        // Arrange
        Workers.Metrics.Add(new WorkerMetric(WorkerMetricIds.SpendByIssue, 3m, 2, [], Guid.NewGuid()));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        packet.Entries.ShouldNotContain(e => e.Id.Value == WorkerMetricIds.SpendByIssue.Id);
    }

    [Fact]
    public async Task WhenSourcesListNeverUsedTokens_EachListIsAnEntryNamingThem()
    {
        // Arrange
        Workers.NeverUsed.Add(new WorkerNeverUsedTokens(WorkerMetricIds.NeverUsedFailureCategoriesEver, ["oom", "timeout"], 12));
        Issues.NeverUsed.Add(new IssueNeverUsedTokens(IssueMetricIds.NeverUsedStatesWindowBeyondEver, ["rebasing"], 20));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry categories = Entry(packet, "workers.never_used.failure_categories.ever");
        (categories.Value, categories.Denominator).ShouldBe((2m, 12m));
        categories.Items.ShouldBe(["oom", "timeout"]);
        Entry(packet, "issues.never_used.states.window_beyond_ever").Items.ShouldBe(["rebasing"]);
    }

    [Fact]
    public async Task WhenNoSettingWasChanged_ListsEverySettingAtItsDefault()
    {
        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry entry = Entry(packet, "settings.never_used.at_default");
        entry.Value.ShouldBe(14m);
        entry.Items.Count.ShouldBe(14);
        entry.Definition.ShouldContain("current values only");
    }

    [Fact]
    public async Task WhenASettingWasChanged_LeavesItOutOfTheAtDefaultList()
    {
        // Arrange
        await using (FoundryDbContext db = CreateDbContext())
        {
            GlobalSettings settings = GlobalSettings.Create();
            settings.UpdatePollInterval(90);
            db.Set<GlobalSettings>().Add(settings);
            await db.SaveChangesAsync(Ct);
        }

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry entry = Entry(packet, "settings.never_used.at_default");
        entry.Value.ShouldBe(13m);
        entry.Items.ShouldNotContain("poll_interval_seconds");
    }

    [Fact]
    public async Task WhenMissedWebhookChangesAreReturned_GivesATotalAndOneEntryPerRepository()
    {
        // Arrange
        MonitoredRepositoryId first = MonitoredRepositoryId.New();
        MonitoredRepositoryId second = MonitoredRepositoryId.New();
        Webhooks.Counts.Add(new MissedWebhookChangeCount(first, MissedChangeCategory.Checks, 3));
        Webhooks.Counts.Add(new MissedWebhookChangeCount(second, MissedChangeCategory.Checks, 2));

        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry total = Entry(packet, "monitoring.missed_webhook_changes.checks");
        (total.Value, total.NoData, total.RepositoryId).ShouldBe((5m, false, null));
        MetricEntry perRepository = Entry(packet, $"monitoring.missed_webhook_changes.checks.{first.Value}");
        (perRepository.Value, perRepository.RepositoryId).ShouldBe((3m, first));
    }

    [Fact]
    public async Task WhenACategoryHasNoMissedWebhookChange_GivesOnlyANoDataTotal()
    {
        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        MetricEntry total = Entry(packet, "monitoring.missed_webhook_changes.branch_rules");
        (total.Value, total.NoData).ShouldBe((0m, true));
        packet.Entries.ShouldNotContain(e => e.Id.Value.StartsWith("monitoring.missed_webhook_changes.branch_rules.", StringComparison.Ordinal));
    }
}
