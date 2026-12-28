using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.IssueTests;

public sealed class DescriptionItemsByVerdict
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AReadyVerdictsItemsAreTheIssuesItemsInOrder()
    {
        // Arrange
        Issue issue = new IssueBuilder().TriageInProgress().MarkReady(
            new TriageVerdict.Ready(IssueKind.Feature, Now, descriptionItems: ["The post-merge steps under Notes.", "The commands run (AC 8)."]),
            [],
            Now);

        // Act
        IReadOnlyList<string> items = issue.DescriptionItems;

        // Assert
        items.ShouldBe(["The post-merge steps under Notes.", "The commands run (AC 8)."]);
    }

    [Fact]
    public void AnIssueWithoutAVerdictHasNoItems()
    {
        // Act
        IReadOnlyList<string> items = new IssueBuilder().FreshQueued().DescriptionItems;

        // Assert
        items.ShouldBeEmpty();
    }

    [Fact]
    public void ANeedsInputVerdictGivesNoItems()
    {
        // Arrange
        Issue issue = new IssueBuilder().TriageInProgress().MarkNeedsInput(
            new TriageVerdict.NeedsInput(IssueKind.Feature, IssueBuilder.DefaultQuestions, Now),
            [],
            Now);

        // Act
        IReadOnlyList<string> items = issue.DescriptionItems;

        // Assert
        items.ShouldBeEmpty();
    }

    [Fact]
    public void ABlockedVerdictGivesNoItems()
    {
        // Arrange
        Issue issue = new IssueBuilder().TriageInProgress().MarkBlocked(
            new TriageVerdict.Blocked(IssueKind.Feature, [new TriageBlocker(3, "Needs the API first.")], Now),
            Now);

        // Act
        IReadOnlyList<string> items = issue.DescriptionItems;

        // Assert
        items.ShouldBeEmpty();
    }
}
