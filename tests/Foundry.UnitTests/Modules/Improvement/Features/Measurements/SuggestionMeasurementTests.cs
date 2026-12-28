using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.Measurements;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Measurements;
using Foundry.Modules.Improvement.Features.Packet;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;
using Foundry.Shared.Infrastructure.Outbox;
using Foundry.Testing;
using Foundry.UnitTests.Modules.Improvement.Features.Retrospectives;
using Foundry.UnitTests.Modules.Improvement.Features.Suggestions;
using Foundry.WebApi.Persistence;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Features.Measurements;

/// <summary>
/// Measures stored merged suggestions with a fixed clock, run failures that the stubbed Workers metrics answer per
/// window, run commits from a stub, and fake provider compare results.
/// </summary>
public sealed class SuggestionMeasurementTests : RetrospectiveDatabase
{
    private const string Cited = "workers.failures.implement.timeout";

    private static readonly DateTimeOffset MergedAt = OpenedAt.AddDays(-60);
    private static readonly MonitoredRepositoryId FoundryRepository = MonitoredRepositoryId.New();
    private static readonly CommitSha MergeCommit = CommitSha.From("ca8061f07b5114e99b114023e6bf6e0b97a5ad06");
    private static readonly CommitSha Before = CommitSha.From("f13731c44acf96f2e5d6f0080f54e09215e36248");
    private static readonly CommitSha Carrying = CommitSha.From("83fd4339c00a39d702dcb283c11caee60a87416e");

    private readonly WindowedFailures _failures = new();
    private readonly StubRunCommits _runs = new();
    private readonly StubCommitAncestryQueries _ancestry = new();
    private FoundryRepositorySetting _foundryRepository = new FoundryRepositorySetting.Monitored(FoundryRepository.Value);

    [Fact]
    public async Task WhenAnotherRepositorysWindowReachesThirtyDays_ComparesRatesOverItAndAnEqualWindowBefore()
    {
        // Arrange
        await StoreMergedAsync(MonitoredRepositoryId.New());
        _failures.Set(MergedAt, MergedAt.AddDays(30), value: 2, denominator: 30);
        _failures.Set(MergedAt.AddDays(-30), MergedAt, value: 10, denominator: 30);

        // Act
        await MeasureAsync(MergedAt.AddDays(31));

        // Assert
        Suggestion stored = await ReadAsync();
        MeasuredEntry entry = stored.MeasuredEntries.ShouldHaveSingleItem();
        stored.ShouldSatisfyAllConditions(
            () => stored.State.ShouldBe(SuggestionState.Measured),
            () => stored.Outcome.ShouldBe(MeasurementOutcome.Helped),
            () => (stored.AfterWindowStart, stored.AfterWindowEnd).ShouldBe((MergedAt, MergedAt.AddDays(30))),
            () => (entry.EntryId, entry.Decides).ShouldBe((Cited, true)),
            () => (entry.BeforeValue, entry.BeforeDenominator, entry.Before.Rate).ShouldBe((10m, 30m, 10m / 30m)),
            () => (entry.AfterValue, entry.AfterDenominator, entry.After.Rate).ShouldBe((2m, 30m, 2m / 30m)));
    }

    [Fact]
    public async Task WhenTheAfterWindowCountedFortyRunsEarly_EndsItThenWithABeforeWindowOfTheSameLength()
    {
        // Arrange
        await StoreMergedAsync(MonitoredRepositoryId.New());
        DateTimeOffset now = MergedAt.AddDays(3);
        _failures.Set(MergedAt, now, value: 8, denominator: 40);
        _failures.Set(MergedAt.AddDays(-3), MergedAt, value: 4, denominator: 40);

        // Act
        await MeasureAsync(now);

        // Assert
        Suggestion stored = await ReadAsync();
        (stored.State, stored.AfterWindowEnd, stored.Outcome).ShouldBe(
            (SuggestionState.Measured, now, MeasurementOutcome.NoImprovement));
        _failures.Windows.ShouldContain((MergedAt.AddDays(-3), MergedAt));
    }

    [Fact]
    public async Task WhenTheAfterWindowHasFewerThanFortyRunsBeforeThirtyDays_ItRunsOn()
    {
        // Arrange
        await StoreMergedAsync(MonitoredRepositoryId.New());
        DateTimeOffset now = MergedAt.AddDays(3);
        _failures.Set(MergedAt, now, value: 8, denominator: 39);

        // Act
        await MeasureAsync(now);

        // Assert
        (await ReadAsync()).State.ShouldBe(SuggestionState.Merged);
    }

    [Fact]
    public async Task WhenTheAfterWindowEndsWithFewerThanTenRuns_TheOutcomeIsInsufficientData()
    {
        // Arrange
        await StoreMergedAsync(MonitoredRepositoryId.New());
        _failures.Set(MergedAt, MergedAt.AddDays(30), value: 0, denominator: 9);
        _failures.Set(MergedAt.AddDays(-30), MergedAt, value: 5, denominator: 30);

        // Act
        await MeasureAsync(MergedAt.AddDays(30));

        // Assert
        Suggestion stored = await ReadAsync();
        (stored.State, stored.Outcome).ShouldBe((SuggestionState.Measured, MeasurementOutcome.InsufficientData));
    }

    [Fact]
    public async Task WhenAFoundryChangeMerged_TheWindowStartsAtTheFirstRunWhoseCommitContainsTheMergeCommit()
    {
        // Arrange
        await StoreMergedAsync(target: null);
        _ancestry.MergeCommit = Result<MergeCommitLookup>.Ok(new MergeCommitLookup.Landed(MergeCommit));
        _ancestry.Containing.Add(Carrying);
        _runs.Add(MergedAt.AddHours(1), commit: null);
        _runs.Add(MergedAt.AddHours(2), "not-a-commit");
        _runs.Add(MergedAt.AddHours(3), Before.Value);
        _runs.Add(MergedAt.AddHours(4), Carrying.Value);
        _runs.Add(MergedAt.AddHours(5), Carrying.Value);

        // Act
        await MeasureAsync(MergedAt.AddDays(1));

        // Assert
        Suggestion stored = await ReadAsync();
        stored.ShouldSatisfyAllConditions(
            () => stored.State.ShouldBe(SuggestionState.Merged),
            () => stored.MergeCommit.ShouldBe(MergeCommit),
            () => stored.AfterWindowStart.ShouldBe(MergedAt.AddHours(4)),
            () => _ancestry.Compares.ShouldBe([(FoundryRepository, MergeCommit, Before), (FoundryRepository, MergeCommit, Carrying)]));
    }

    [Fact]
    public async Task WhenTheCompareFails_TheWindowDoesNotStartAndTheRunIsComparedAgainNextTick()
    {
        // Arrange
        await StoreMergedAsync(target: null);
        _ancestry.MergeCommit = Result<MergeCommitLookup>.Ok(new MergeCommitLookup.Landed(MergeCommit));
        _ancestry.Failing.Add(Carrying);
        _runs.Add(MergedAt.AddHours(4), Carrying.Value);
        await MeasureAsync(MergedAt.AddDays(1));
        _ancestry.Failing.Clear();
        _ancestry.Containing.Add(Carrying);

        // Act
        await MeasureAsync(MergedAt.AddDays(1).AddMinutes(15));

        // Assert
        (await ReadAsync()).AfterWindowStart.ShouldBe(MergedAt.AddHours(4));
        _ancestry.Compares.Count.ShouldBe(2);
    }

    [Fact]
    public async Task WhenNoRunCarriesAFoundryChangeWithinThirtyDays_ItIsMeasuredAsInsufficientData()
    {
        // Arrange
        await StoreMergedAsync(target: null);
        _ancestry.MergeCommit = Result<MergeCommitLookup>.Ok(new MergeCommitLookup.Landed(MergeCommit));
        _runs.Add(MergedAt.AddHours(3), Before.Value);

        // Act
        await MeasureAsync(MergedAt.AddDays(30));

        // Assert
        Suggestion stored = await ReadAsync();
        (stored.State, stored.Outcome, stored.AfterWindowStart).ShouldBe(
            (SuggestionState.Measured, MeasurementOutcome.InsufficientData, null));
    }

    [Fact]
    public async Task WhenTheFoundryRepositoryIsUnset_AFoundryChangeIsMeasuredAsInsufficientDataAtThirtyDays()
    {
        // Arrange
        await StoreMergedAsync(target: null);
        _foundryRepository = new FoundryRepositorySetting.Unset();

        // Act
        await MeasureAsync(MergedAt.AddDays(29));
        SuggestionState before = (await ReadAsync()).State;
        await MeasureAsync(MergedAt.AddDays(30));

        // Assert
        (before, (await ReadAsync()).Outcome).ShouldBe((SuggestionState.Merged, MeasurementOutcome.InsufficientData));
    }

    [Fact]
    public async Task WhenACitedEntryIsNotARate_ItIsStoredWithItsValuesAndDoesNotDecide()
    {
        // Arrange
        await StoreMergedAsync(MonitoredRepositoryId.New(), cited: "settings.never_used.at_default");

        // Act
        await MeasureAsync(MergedAt.AddDays(30));

        // Assert
        Suggestion stored = await ReadAsync();
        MeasuredEntry entry = stored.MeasuredEntries.ShouldHaveSingleItem();
        (entry.Decides, entry.BeforeDenominator, entry.AfterDenominator, stored.Outcome).ShouldBe(
            (false, null, null, MeasurementOutcome.InsufficientData));
    }

    private async Task StoreMergedAsync(MonitoredRepositoryId? target, string cited = Cited)
    {
        Suggestion suggestion = RaiseOpen(Entry(cited), at: MergedAt.AddDays(-5), target: target);
        suggestion.RequestIssue(
            Foundry.Modules.Improvement.Domain.Filing.IssueText.Create("Title", "Body")
                .ShouldBeOfType<Result<Foundry.Modules.Improvement.Domain.Filing.IssueText>.Success>().Value,
            target ?? FoundryRepository,
            MergedAt.AddDays(-2)).IsSuccess.ShouldBeTrue();
        suggestion.MarkIssueCreated(7, "https://github.com/owner/repo/issues/7", triggerLabelApplied: true, MergedAt.AddDays(-1))
            .ShouldBeTrue();
        suggestion.MarkMerged(MergedAt, "https://github.com/owner/repo/pull/8").ShouldBeTrue();
        suggestion.ClearIntegrationEvents();
        await StoreAsync(suggestion);
    }

    private async Task MeasureAsync(DateTimeOffset now)
    {
        await using FoundryDbContext dbContext = CreateDbContext();
        NullGlobalSettingsQueries settings = new(foundryRepository: _foundryRepository);
        MetricsPacketBuilder builder = new(
            _failures,
            new StubWorkerRunQueries(),
            new EmptyIssueMetrics(),
            new EmptyWebhookMetrics(),
            new StubRepositoryDispatchQueries(info: null),
            settings,
            new NoOutboxDeadLetters(),
            dbContext);
        SuggestionMeasurement sut = new(dbContext, new RecordingSuggestionBroadcaster().UpdatesFor(dbContext), builder, _runs, _ancestry, settings);
        await sut.MeasureAsync(now, Ct);
    }

    private async Task<Suggestion> ReadAsync() => (await ReadSuggestionsAsync()).ShouldHaveSingleItem();

    /// <summary>Answers the cited failure figure for the windows a test set, and no row for any other window.</summary>
    private sealed class WindowedFailures : IWorkerMetricsQueries
    {
        private readonly Dictionary<(DateTimeOffset From, DateTimeOffset To), WorkerMetric> _figures = [];

        public List<(DateTimeOffset From, DateTimeOffset To)> Windows { get; } = [];

        public void Set(DateTimeOffset from, DateTimeOffset to, int value, int denominator) =>
            _figures[(from, to)] = new WorkerMetric(WorkerMetricIds.Failures("implement", "timeout"), value, denominator, []);

        public Task<WorkerRunMetrics> GetRunMetricsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken)
        {
            Windows.Add((from, to));
            List<WorkerMetric> metrics = _figures.TryGetValue((from, to), out WorkerMetric? figure) ? [figure] : [];
            return Task.FromResult(new WorkerRunMetrics(from, to, metrics, []));
        }

        public Task<DispatchPauseHistory> GetDispatchPauseIntervalsAsync(
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken) =>
            Task.FromResult(new DispatchPauseHistory(from, []));

        public Task<DowntimeHistory> GetDowntimeIntervalsAsync(
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken) =>
            Task.FromResult(new DowntimeHistory(DateTimeOffset.MaxValue, []));

        public Task<SlotSpanHistory> GetSlotSpansAsync(
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken) =>
            Task.FromResult(new SlotSpanHistory([], 0));

        public Task<IReadOnlyList<ReviewApproval>> GetReviewApprovalsAsync(
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReviewApproval>>([]);

        public Task<IReadOnlyList<ReviewedChange>> GetLatestReviewedChangesAsync(
            IReadOnlyCollection<Guid> issueIds,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReviewedChange>>([]);

        public Task<DateTimeOffset?> GetFirstRunCreatedAtAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException("Measurement reads no first run.");

        public Task<IReadOnlyList<FrictionNote>> GetFrictionNotesAsync(
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException("Measurement reads no friction notes.");
    }

    private sealed class StubRunCommits : IRunCommitQueries
    {
        private readonly List<RunFoundryCommit> _runs = [];

        public void Add(DateTimeOffset createdAt, string? commit) => _runs.Add(new RunFoundryCommit(Guid.NewGuid(), createdAt, commit));

        public Task<IReadOnlyList<RunFoundryCommit>> GetRunsCreatedBetweenAsync(
            DateTimeOffset after,
            DateTimeOffset before,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<RunFoundryCommit>>(
                [.. _runs.Where(r => r.CreatedAt > after && r.CreatedAt < before).OrderBy(r => r.CreatedAt)]);
    }

    private sealed class EmptyIssueMetrics : IIssueMetricsQueries
    {
        public Task<IssueLifecycleMetrics> GetLifecycleMetricsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            Task.FromResult(new IssueLifecycleMetrics(from, to, [], []));

        public Task<IReadOnlyList<IssueId>> GetCompletedIssueIdsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IssueId>>([]);

        public Task<int> CountFinishedIssuesAsync(DateTimeOffset? since, CancellationToken cancellationToken) =>
            throw new NotSupportedException("Measurement counts no finished issues.");

        public Task<DateTimeOffset?> GetFirstTransitionAtAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException("Measurement reads no first transition.");

        public Task<IReadOnlyList<ReadyStay>> GetReadyStaysAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ReadyStay>>([]);

        public Task<IReadOnlyList<PersonReviewHistory>> GetPersonReviewHistoryAsync(
            IReadOnlyCollection<IssueId> issueIds,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<PersonReviewHistory>>([]);

        public Task<IReadOnlyList<MergedIssue>> GetMergedIssuesAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MergedIssue>>([]);

        public Task<IReadOnlyList<IssueFlowFacts>> GetFlowFactsAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<IssueFlowFacts>>([]);
    }

    private sealed class EmptyWebhookMetrics : IWebhookMetricsQueries
    {
        public Task<IReadOnlyList<MissedWebhookChangeCount>> GetMissedWebhookChangesAsync(
            DateTimeOffset from,
            DateTimeOffset to,
            CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MissedWebhookChangeCount>>([]);
    }

    private sealed class NoOutboxDeadLetters : IOutboxDeadLetterQueries
    {
        public Task<IReadOnlyList<OutboxDeadLetterCount>> GetDeadLetterCountsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<OutboxDeadLetterCount>>([]);
    }
}
