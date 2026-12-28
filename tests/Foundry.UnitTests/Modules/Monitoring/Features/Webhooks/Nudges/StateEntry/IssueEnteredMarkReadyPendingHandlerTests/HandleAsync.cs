using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges.StateEntry;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Webhooks.Nudges.StateEntry.IssueEnteredMarkReadyPendingHandlerTests;

public sealed class HandleAsync
{
    [Fact]
    public async Task WhenIssueEntersMarkReadyPending_EnqueuesAnImmediateMarkReadyNudge()
    {
        // Arrange
        WebhookNudgeQueue queue = new(NullLogger<WebhookNudgeQueue>.Instance);
        IssueEnteredMarkReadyPendingHandler handler = new(queue);
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();

        // Act
        await handler.HandleAsync(
            new IssueEnteredMarkReadyPending(repositoryId, 42),
            TestContext.Current.CancellationToken);

        // Assert
        queue.Reader.TryRead(out Nudge nudge).ShouldBeTrue();
        nudge.ShouldBe(new Nudge(new NudgeKey(repositoryId, NudgePass.MarkReady, 42)));
        queue.Reader.TryRead(out _).ShouldBeFalse();
    }
}
