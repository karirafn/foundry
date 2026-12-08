using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.MetricsPacketBuilderTests;

public sealed class ReadyWait : MetricsPacketBuilderFixture
{
    private readonly MonitoredRepositoryId _gitlab = MonitoredRepositoryId.New();

    public ReadyWait()
    {
        Repositories.WaitFacts.Add(new RepositoryWaitFacts(_gitlab, "gitlab.com", DeclaresPackageSources: false));
        Issues.Stays.Add(new ReadyStay(IssueId.New(), _gitlab, ReadyQueue.Triage, Now.AddHours(-2), Now.AddHours(-1)));
        Workers.PauseIntervals.Add(new PauseInterval(PauseIntervalReason.Host, "gitlab.com", Now.AddHours(-2), Now.AddMinutes(-90)));
    }

    [Fact]
    public async Task ThePacketComposesTheWaitFromTheThreeSources()
    {
        // Act
        MetricsPacket packet = await BuildAsync();

        // Assert
        (Entry(packet, "improvement.ready_wait.paused.p50.triage").Value, Entry(packet, "improvement.ready_wait.unpaused.p50.triage").Value)
            .ShouldBe((1800m, 1800m));
    }

    [Fact]
    public async Task ARecomputeOverAnotherWindowComposesTheWaitAgain()
    {
        // Act
        Result<MetricEntry> result = await RecomputeAsync("improvement.ready_wait.paused.p90.triage", Now.AddHours(-1), Now);

        // Assert
        MetricEntry entry = result.ShouldBeOfType<Result<MetricEntry>.Success>().Value;
        (entry.Value, entry.Denominator).ShouldBe((null, 0m));
    }
}
