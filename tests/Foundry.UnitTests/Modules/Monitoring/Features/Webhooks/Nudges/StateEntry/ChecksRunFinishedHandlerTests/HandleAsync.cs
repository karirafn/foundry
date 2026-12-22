using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges.StateEntry;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Events;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Webhooks.Nudges.StateEntry.ChecksRunFinishedHandlerTests;

public sealed class HandleAsync
{
    [Fact]
    public async Task WhenAChecksRunFinishes_NudgesTheIssuesChecksAndReviewPassesAtOnce()
    {
        // Arrange
        WebhookNudgeQueue queue = new(NullLogger<WebhookNudgeQueue>.Instance);
        ChecksRunFinishedHandler handler = new(queue);
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();

        // Act
        await handler.HandleAsync(
            new ChecksRunFinished(
                Guid.NewGuid(),
                repositoryId.Value,
                42,
                "abcdefabcdefabcdefabcdefabcdefabcdefabcd",
                new ChecksRunResult.Passed(),
                new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero)),
            TestContext.Current.CancellationToken);

        // Assert
        List<Nudge> nudges = [];
        while (queue.Reader.TryRead(out Nudge nudge))
        {
            nudges.Add(nudge);
        }

        nudges.ShouldBe([
            new Nudge(new NudgeKey(repositoryId, NudgePass.Checks, 42)),
            new Nudge(new NudgeKey(repositoryId, NudgePass.Review, 42)),
        ]);
    }
}
