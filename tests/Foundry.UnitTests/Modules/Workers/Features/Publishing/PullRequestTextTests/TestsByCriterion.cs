using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Publishing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Publishing.PullRequestTextTests;

public sealed class TestsByCriterion
{
    private static readonly RunCriterionTests[] Entries =
    [
        new("AC4", [], "A person checks the dashboard."),
        new("AC3", [new RunCriterionTest("tests/RetryTests.cs", "Retries_BackOff"), new RunCriterionTest("tests/LogTests.cs", "Logs_EachAttempt")], null),
    ];

    private static Screenshot.Attached Attached(string file) =>
        new(ScreenshotFile.TryCreate(file)!, ScreenshotCaption.TryCreate("After the change")!, ScreenshotUrl.TryCreate("https://github.com/user-attachments/assets/1")!);

    private static string Body(PullRequestDescription? description, IReadOnlyList<Screenshot>? screenshots = null) =>
        PullRequestText.Build(PullRequestKind.Feature, null, description, "Demo", 42, ["Add retry"], [], [], screenshots: screenshots).Body;

    [Fact]
    public void Entries_AreShownCollapsedInIdOrderAfterTheScreenshotsAndBeforeTheNotes()
    {
        // Act
        string body = Body(Descriptions.Create(notes: "Notes.", criterionTests: Entries), [Attached("after.png")]);

        // Assert
        body.ShouldContain(
            "![after.png](https://github.com/user-attachments/assets/1)\n\n"
            + "<details><summary>Tests by criterion (2)</summary>\n\n"
            + "- AC3: `Retries_BackOff` in `tests/RetryTests.cs`; `Logs_EachAttempt` in `tests/LogTests.cs`\n"
            + "- AC4: no test — A person checks the dashboard.\n\n"
            + "</details>\n\n"
            + "<details><summary>Implementation notes</summary>");
    }

    [Fact]
    public void WithNoEntries_TheBlockIsLeftOut() =>
        Body(Descriptions.Create(notes: "Notes.")).ShouldNotContain("Tests by criterion");

    [Fact]
    public void ModelTextInAnEntry_IsNeutralized()
    {
        // Act
        string body = Body(Descriptions.Create(criterionTests:
        [
            new("AC1", [new RunCriterionTest("tests/a`b.cs", "@octocat <b>")], null),
            new("AC2", [], "Ask @octocat <i>first</i>"),
        ]));

        // Assert
        body.ShouldSatisfyAllConditions(
            () => body.ShouldContain("- AC1: `@octocat <b>` in ``tests/a`b.cs``"),
            () => body.ShouldContain("- AC2: no test — Ask @​octocat &lt;i&gt;first&lt;/i&gt;"));
    }

    [Fact]
    public void ASummaryComment_ShowsTheEntriesToo()
    {
        // Act
        string comment = PullRequestText.SummaryComment(null, Descriptions.Create(criterionTests: Entries), [], [], []);

        // Assert
        comment.ShouldContain("<details><summary>Tests by criterion (2)</summary>\n\n- AC3: ");
    }
}
