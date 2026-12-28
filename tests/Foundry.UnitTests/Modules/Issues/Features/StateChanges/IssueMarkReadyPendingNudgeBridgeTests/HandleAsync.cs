using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Contracts.Events;
using Foundry.Modules.Issues.Domain.Events;
using Foundry.Modules.Issues.Features.StateChanges;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Features.StateChanges.IssueMarkReadyPendingNudgeBridgeTests;

public sealed class HandleAsync
{
    [Fact]
    public async Task WhenIssueMarkReadyPending_PublishesOneIssueEnteredMarkReadyPendingForItsRepositoryAndNumber()
    {
        // Arrange
        CapturingIntegrationEventDispatcher dispatcher = new();
        IssueMarkReadyPendingNudgeBridge sut = new(dispatcher);
        MonitoredRepositoryId repositoryId = MonitoredRepositoryId.New();

        // Act
        await sut.HandleAsync(new IssueMarkReadyPending(IssueId.New(), repositoryId, 42), TestContext.Current.CancellationToken);

        // Assert
        IssueEnteredMarkReadyPending published = dispatcher.DispatchedEvents
            .ShouldHaveSingleItem()
            .ShouldBeOfType<IssueEnteredMarkReadyPending>();
        published.ShouldBe(new IssueEnteredMarkReadyPending(repositoryId, 42));
    }
}
