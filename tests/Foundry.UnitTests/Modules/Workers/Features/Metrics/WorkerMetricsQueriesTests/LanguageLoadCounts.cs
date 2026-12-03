using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Workers.Features.Verdicts.ReviewVerdictTests.ReviewVerdictSamples;

namespace Foundry.UnitTests.Modules.Workers.Features.Metrics.WorkerMetricsQueriesTests;

public sealed class LanguageLoadCounts : WorkerMetricsQueriesFixture
{
    [Fact]
    public async Task ARuleIsCountedOverTheRunsWithRecordedLoads_WithTheUnrecordedRunsAsUnknown()
    {
        // Arrange
        CompletedRun loading = await CompleteAsync(Active(languageLoads: Loads(loaded: ["csharp-unions"])), T0);
        await FailAsync(Active(languageLoads: Loads()), T0.AddHours(1));
        await CompleteAsync(Active(), T0.AddHours(2));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric rule = Metric(metrics, WorkerMetricIds.LanguageRuleLoaded("csharp-unions"));
        (rule.Value, rule.Denominator, rule.UnknownCount, rule.RunIds.Single()).ShouldBe((1m, 2, 1, loading.Id));
    }

    [Fact]
    public async Task ASkillIsCountedOverTheRunsWithRecordedLoads()
    {
        // Arrange
        await CompleteAsync(Active(languageLoads: Loads(skills: ["csharp-unions"])), T0);
        await CompleteAsync(Active(languageLoads: Loads(skills: ["csharp-unions"])), T0.AddHours(1));
        await CompleteAsync(Active(languageLoads: Loads()), T0.AddHours(2));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric skill = Metric(metrics, WorkerMetricIds.LanguageSkillLoaded("csharp-unions"));
        (skill.Value, skill.Denominator, skill.UnknownCount, skill.RunIds.Count).ShouldBe((2m, 3, 0, 2));
    }

    [Fact]
    public async Task ARuleThatOnlyFailedGetsAnEntryWithNoLoadingRun()
    {
        // Arrange
        await CompleteAsync(Active(languageLoads: Loads(failed: ["csharp-unions"])), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric rule = Metric(metrics, WorkerMetricIds.LanguageRuleLoaded("csharp-unions"));
        (rule.Value, rule.Denominator, rule.RunIds.Count).ShouldBe((0m, 1, 0));
    }

    [Fact]
    public async Task RunsOfRolesThatCarryNoLanguageRulesAreLeftOut()
    {
        // Arrange
        await CompleteAsync(Active(languageLoads: Loads(loaded: ["csharp-unions"])), T0);
        await CompleteAsync(Active(role: WorkerRole.Triage), T0.AddHours(1));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric rule = Metric(metrics, WorkerMetricIds.LanguageRuleLoaded("csharp-unions"));
        (rule.Denominator, rule.UnknownCount).ShouldBe((1, 0));
    }

    [Fact]
    public async Task ACarriedApprovalIsLeftOut()
    {
        // Arrange
        StartingRun starting = Starting(WorkerRole.Review);
        starting.RecordSuppliedReviewFacts(Facts());
        ActiveRun active = starting.Activate(ContainerId.From("container-review"), branchName: null, MonitoredRepositoryId.New());
        active.RecordLanguageLoads(Loads(loaded: ["csharp-unions"]));
        CompletedRun original = await CompleteAsync(active, T0, reviewVerdict: Approved());
        StartingRun next = Starting(WorkerRole.Review);
        next.RecordSuppliedReviewFacts(Facts());
        await CompleteCarriedAsync(next, original.ReviewVerdict!.CarryTo("fedcba9876543210fedcba9876543210fedcba98", original.Id), T0.AddHours(1));

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        WorkerMetric rule = Metric(metrics, WorkerMetricIds.LanguageRuleLoaded("csharp-unions"));
        (rule.Value, rule.Denominator, rule.UnknownCount).ShouldBe((1m, 1, 0));
    }

    [Fact]
    public async Task NoRunWithRecordedLoadsGivesNoEntry()
    {
        // Arrange
        await CompleteAsync(Active(), T0);

        // Act
        WorkerRunMetrics metrics = await MetricsAsync();

        // Assert
        metrics.Metrics.ShouldNotContain(metric => metric.Id.StartsWith("workers.language_", StringComparison.Ordinal));
    }

    private static LanguageLoads Loads(string[]? loaded = null, string[]? skills = null, string[]? failed = null) =>
        LanguageLoads.TryCreate(loaded ?? [], skills ?? [], failed ?? []).ShouldNotBeNull();

    private static RecordedReviewVerdict Approved() =>
        ReviewVerdict.TryParse(Verdict([], []))
            .ShouldNotBeNull()
            .CheckAgainst(Facts(), PrincipleIds)
            .ToRecorded();
}
