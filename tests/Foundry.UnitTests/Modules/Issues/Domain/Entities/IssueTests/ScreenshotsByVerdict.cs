using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Workers.Contracts;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Domain.Entities.IssueTests;

public sealed class ScreenshotsByVerdict
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 0, 0, TimeSpan.Zero);

    public enum Verdict
    {
        None,
        ReadyRequired,
        ReadyNone,
        ReadyWithoutScreenshots,
        NeedsInput,
        Blocked,
    }

    [Theory]
    [InlineData(Verdict.None, ScreenshotRequirement.None)]
    [InlineData(Verdict.ReadyRequired, ScreenshotRequirement.Required)]
    [InlineData(Verdict.ReadyNone, ScreenshotRequirement.None)]
    [InlineData(Verdict.ReadyWithoutScreenshots, ScreenshotRequirement.None)]
    [InlineData(Verdict.NeedsInput, ScreenshotRequirement.None)]
    [InlineData(Verdict.Blocked, ScreenshotRequirement.None)]
    public void TheScreenshotsFollowTheLatestReadyVerdict(Verdict verdict, ScreenshotRequirement expected)
    {
        // Arrange
        Issue issue = IssueWith(verdict);

        // Act
        ScreenshotRequirement screenshots = issue.Screenshots;

        // Assert
        screenshots.ShouldBe(expected);
    }

    private static Issue IssueWith(Verdict verdict)
    {
        if (verdict is Verdict.None)
        {
            return new IssueBuilder().FreshQueued();
        }

        TriageInProgressIssue triaging = new IssueBuilder().TriageInProgress();

        return verdict switch
        {
            Verdict.ReadyRequired => triaging.MarkReady(
                new TriageVerdict.Ready(IssueKind.Feature, Now, ImplementDemand.Routine, "none", ScreenshotRequirement.Required, "Adds a dialog."),
                [],
                Now),
            Verdict.ReadyNone => triaging.MarkReady(
                new TriageVerdict.Ready(IssueKind.Feature, Now, ImplementDemand.Routine, "none", ScreenshotRequirement.None, "Back-end only."),
                [],
                Now),
            Verdict.ReadyWithoutScreenshots => triaging.MarkReady(
                new TriageVerdict.Ready(IssueKind.Feature, Now, ImplementDemand.Routine, "none"),
                [],
                Now),
            Verdict.NeedsInput => triaging.MarkNeedsInput(
                new TriageVerdict.NeedsInput(IssueKind.Feature, IssueBuilder.DefaultQuestions, Now),
                [],
                Now),
            Verdict.Blocked => triaging.MarkBlocked(
                new TriageVerdict.Blocked(IssueKind.Feature, [new TriageBlocker(3, "Needs the API first.")], Now),
                Now),
            _ => throw new ArgumentOutOfRangeException(nameof(verdict)),
        };
    }
}
