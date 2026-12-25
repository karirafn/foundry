using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Issues.Features.StateChanges;
using Foundry.Modules.Monitoring.Features.Webhooks.Nudges;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Webhooks.Nudges.ClosureNudgesTests;

public sealed class ByState
{
    [Fact]
    public void MapsExactlyTheStatesWhoseProviderClosureCompletesThem()
    {
        string[] completing = [.. IssueStateRegistry.Active
            .Concat(IssueStateRegistry.Resolved)
            .Where(name => ((Issue)Activator.CreateInstance(IssueStateRegistry.GetEntityType(name)!, nonPublic: true)!)
                .IssueClosedReaction is IssueClosedReaction.Complete)];

        ClosureNudges.ByState.Keys.ShouldBe(completing, ignoreOrder: true);
    }

    [Fact]
    public void ExposesEachPassOnce()
    {
        ClosureNudges.Passes.ShouldBe(
            [NudgePass.IssueListing, NudgePass.Review, NudgePass.Checks, NudgePass.Rebase, NudgePass.Merge, NudgePass.AwaitingInput],
            ignoreOrder: true);
    }
}
