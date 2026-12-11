using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Improvement.Features.Packet.ReadyWait;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.ReadyWaitTests;

public sealed class Compose
{
    private static readonly DateTimeOffset Ten = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset WindowEnd = Ten.AddHours(6);
    private static readonly DateTimeOffset RecordedSince = Ten.AddDays(-1);
    private static readonly string[] Queues = ["triage", "implement", "review"];

    private readonly MonitoredRepositoryId _github = MonitoredRepositoryId.New();
    private readonly MonitoredRepositoryId _gitlab = MonitoredRepositoryId.New();
    private readonly List<ReadyStay> _stays = [];
    private readonly List<PauseInterval> _intervals = [];
    private readonly List<RepositoryWaitFacts> _repositories = [];
    private readonly List<DowntimeInterval> _downtime = [];
    private DateTimeOffset _sessionsRecordedSince = RecordedSince;

    public Compose()
    {
        _repositories.Add(new RepositoryWaitFacts(_github, "github.com", DeclaresPackageSources: false));
        _repositories.Add(new RepositoryWaitFacts(_gitlab, "gitlab.com", DeclaresPackageSources: true));
    }

    [Fact]
    public void AnotherHostsPauseIsLeftOutAndAGlobalPauseCounts()
    {
        // Arrange
        Stay(_github, Ten, Ten.AddHours(1));
        Interval(PauseIntervalReason.Host, "gitlab.com", Ten.AddMinutes(15), Ten.AddMinutes(45));
        Interval(PauseIntervalReason.UsageLimit, null, Ten.AddMinutes(30), Ten.AddMinutes(50));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Value(entries, "paused", "p50", "implement").ShouldBe(1200m);
        Value(entries, "unpaused", "p50", "implement").ShouldBe(2400m);
    }

    [Fact]
    public void OverlappingApplicableIntervalsAreCountedOnce()
    {
        // Arrange
        Stay(_github, Ten, Ten.AddHours(1));
        Interval(PauseIntervalReason.Operator, null, Ten.AddMinutes(30), Ten.AddMinutes(50));
        Interval(PauseIntervalReason.UsageLimit, null, Ten.AddMinutes(40), Ten.AddHours(1));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Value(entries, "paused", "p50", "implement").ShouldBe(1800m);
        Value(entries, "unpaused", "p50", "implement").ShouldBe(1800m);
    }

    [Fact]
    public void AnIntervalReachingPastTheStayIsClippedToIt()
    {
        // Arrange
        Stay(_github, Ten, Ten.AddHours(1));
        Interval(PauseIntervalReason.Operator, null, Ten.AddMinutes(-30), Ten.AddMinutes(10));
        Interval(PauseIntervalReason.Operator, null, Ten.AddMinutes(50), Ten.AddHours(2));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Value(entries, "paused", "p50", "implement").ShouldBe(1200m);
    }

    [Fact]
    public void AStayClaimedAtOnceHasNoWait()
    {
        // Arrange
        Stay(_github, Ten, Ten);
        Interval(PauseIntervalReason.Operator, null, Ten.AddMinutes(-5), null);

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        (Value(entries, "paused", "p50", "implement"), Value(entries, "unpaused", "p50", "implement")).ShouldBe((0m, 0m));
    }

    [Fact]
    public void AnOpenIntervalEndsAtTheWindowsEnd()
    {
        // Arrange
        Stay(_github, Ten, Ten.AddHours(1));
        Interval(PauseIntervalReason.Operator, null, Ten.AddMinutes(30), null);

        // Act
        IReadOnlyList<MetricEntry> entries = ReadyWaitComposer.Compose(
            Ten.AddMinutes(40),
            _stays,
            new DispatchPauseHistory(RecordedSince, _intervals),
            new DowntimeHistory(_sessionsRecordedSince, _downtime),
            _repositories);

        // Assert
        Value(entries, "paused", "p50", "implement").ShouldBe(600m);
    }

    [Fact]
    public void AHostPauseMatchesTheRepositoryHostIgnoringCaseAndSpace()
    {
        // Arrange
        _repositories[0] = new RepositoryWaitFacts(_github, " GitHub.com ", DeclaresPackageSources: false);
        Stay(_github, Ten, Ten.AddHours(1));
        Interval(PauseIntervalReason.Host, "github.com", Ten, Ten.AddMinutes(10));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Value(entries, "paused", "p50", "implement").ShouldBe(600m);
    }

    [Fact]
    public void APackageProxyPauseHoldsOnlyRepositoriesDeclaringPackageSources()
    {
        // Arrange
        Stay(_github, Ten, Ten.AddHours(1), ReadyQueue.Triage);
        Stay(_gitlab, Ten, Ten.AddHours(1), ReadyQueue.Review);
        Interval(PauseIntervalReason.PackageProxy, null, Ten, Ten.AddMinutes(20));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        (Value(entries, "paused", "p50", "triage"), Value(entries, "paused", "p50", "review")).ShouldBe((0m, 1200m));
    }

    [Fact]
    public void AStayStartedBeforeRecordingBeganIsUnknownOnEveryEntryOfItsQueue()
    {
        // Arrange
        Stay(_github, RecordedSince.AddMinutes(-1), Ten);
        Stay(_github, Ten, Ten.AddMinutes(5));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        entries.Where(e => e.Id.Value.EndsWith(".implement", StringComparison.Ordinal))
            .Select(e => (e.Value, e.Denominator, e.UnknownCount))
            .ShouldBe([(0m, 1m, 1), (0m, 1m, 1), (300m, 1m, 1), (300m, 1m, 1)]);
    }

    [Fact]
    public void DowntimeInAStayIsInNeitherThePausedNorTheUnpausedPart()
    {
        // Arrange
        Stay(_github, Ten, Ten.AddHours(1));
        _downtime.Add(new DowntimeInterval(Ten.AddMinutes(40), Ten.AddMinutes(50)));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        (Value(entries, "paused", "p50", "implement"), Value(entries, "unpaused", "p50", "implement")).ShouldBe((0m, 3000m));
    }

    [Fact]
    public void APauseOverlappingDowntimeCountsOnlyItsRunningTimeAsPaused()
    {
        // Arrange
        Stay(_github, Ten, Ten.AddHours(1));
        Interval(PauseIntervalReason.Operator, null, Ten.AddMinutes(10), Ten.AddMinutes(40));
        _downtime.Add(new DowntimeInterval(Ten.AddMinutes(30), Ten.AddMinutes(50)));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        (Value(entries, "paused", "p50", "implement"), Value(entries, "unpaused", "p50", "implement")).ShouldBe((1200m, 1200m));
    }

    [Fact]
    public void AStayStartedBeforeHostSessionsWereRecordedIsUnknown()
    {
        // Arrange
        _sessionsRecordedSince = Ten.AddMinutes(1);
        Stay(_github, Ten, Ten.AddHours(1));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Entry(entries, "unpaused", "p50", "implement").UnknownCount.ShouldBe(1);
    }

    [Fact]
    public void AStayWhoseRepositoryIsNotKnownIsUnknown()
    {
        // Arrange
        Stay(MonitoredRepositoryId.New(), Ten, Ten.AddMinutes(5));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        MetricEntry entry = Entry(entries, "unpaused", "p90", "implement");
        (entry.Value, entry.Denominator, entry.UnknownCount).ShouldBe((null, 0m, 1));
    }

    [Fact]
    public void ThePercentilesAreNearestRankOverTheCountedStays()
    {
        // Arrange
        foreach (int minutes in new[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 })
        {
            Stay(_github, Ten.AddMinutes(minutes), Ten.AddMinutes(minutes * 2), ReadyQueue.Review);
        }

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        (Value(entries, "unpaused", "p50", "review"), Value(entries, "unpaused", "p90", "review")).ShouldBe((300m, 540m));
        Entry(entries, "unpaused", "p90", "review").Denominator.ShouldBe(10m);
    }

    [Fact]
    public void TheIssueIdsAreListedNewestStayFirst()
    {
        // Arrange
        ReadyStay older = Stay(_github, Ten, Ten.AddMinutes(1));
        ReadyStay newer = Stay(_github, Ten.AddMinutes(30), Ten.AddMinutes(31));

        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        Entry(entries, "paused", "p50", "implement").IssueIds.ShouldBe([newer.IssueId.Value, older.IssueId.Value]);
    }

    [Fact]
    public void EveryQueueHasAllFourEntriesEvenWithNoStays()
    {
        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        entries.Select(e => e.Id.Value).ShouldBe(
        [
            .. Queues.SelectMany(queue => new[]
            {
                $"improvement.ready_wait.paused.p50.{queue}",
                $"improvement.ready_wait.paused.p90.{queue}",
                $"improvement.ready_wait.unpaused.p50.{queue}",
                $"improvement.ready_wait.unpaused.p90.{queue}",
            }),
        ]);
        entries.ShouldAllBe(e => e.Value == null && e.Denominator == 0m && e.NoData && e.Direction == MetricDirection.LowerIsBetter);
    }

    [Fact]
    public void TheUnpausedDefinitionNamesWhatElseItContains()
    {
        // Act
        IReadOnlyList<MetricEntry> entries = Run();

        // Assert
        string definition = Entry(entries, "unpaused", "p50", "triage").Definition;
        definition.ShouldStartWith("(17) ");
        definition.ShouldContain("dispatcher tick latency");
        definition.ShouldContain("free Worker Slot");
    }

    [Fact]
    public void TheFamilyIsAGroupedFamilyWithATotal()
    {
        // Act & Assert
        ImprovementMetricIds.GroupedFamilies.ShouldContain(new SourceFamily("improvement.ready_wait", 17, HasTotal: true));
    }

    private IReadOnlyList<MetricEntry> Run() =>
        ReadyWaitComposer.Compose(
            WindowEnd,
            _stays,
            new DispatchPauseHistory(RecordedSince, _intervals),
            new DowntimeHistory(_sessionsRecordedSince, _downtime),
            _repositories);

    private ReadyStay Stay(
        MonitoredRepositoryId repositoryId,
        DateTimeOffset startedAt,
        DateTimeOffset claimedAt,
        ReadyQueue queue = ReadyQueue.Implement)
    {
        ReadyStay stay = new(IssueId.New(), repositoryId, queue, startedAt, claimedAt);
        _stays.Add(stay);
        return stay;
    }

    private void Interval(PauseIntervalReason reason, string? host, DateTimeOffset startedAt, DateTimeOffset? endedAt) =>
        _intervals.Add(new PauseInterval(reason, host, startedAt, endedAt));

    private static MetricEntry Entry(IReadOnlyList<MetricEntry> entries, string kind, string percentile, string queue) =>
        entries.Single(e => e.Id.Value == $"improvement.ready_wait.{kind}.{percentile}.{queue}");

    private static decimal? Value(IReadOnlyList<MetricEntry> entries, string kind, string percentile, string queue) =>
        Entry(entries, kind, percentile, queue).Value;
}
