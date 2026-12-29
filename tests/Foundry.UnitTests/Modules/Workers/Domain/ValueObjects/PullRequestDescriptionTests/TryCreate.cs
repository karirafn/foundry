using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.PullRequestDescriptionTests;

public sealed class TryCreate
{
    private static RunPullRequestDescription Draft(
        string[]? changes = null,
        string[]? verification = null,
        string? cause = null,
        string[]? attention = null,
        string? notes = null,
        string? screenshotsSkipped = null) =>
        new(cause, changes ?? ["Adds retry."], verification ?? ["dotnet test: 3 passed."], attention ?? [], notes, screenshotsSkipped);

    [Fact]
    public void WhenEveryFieldIsWithinItsLimits_KeepsThemAll()
    {
        // Act
        PullRequestDescription? description = PullRequestDescription.TryCreate(Draft(
            changes: ["Adds retry.", "Logs each attempt."],
            verification: ["dotnet test: 3 passed."],
            cause: "The first attempt timed out.",
            attention: ["Not run against staging."],
            notes: "## Migration\n\nNone."));

        // Assert
        description.ShouldNotBeNull().ShouldSatisfyAllConditions(
            () => description!.Changes.ShouldBe(["Adds retry.", "Logs each attempt."]),
            () => description!.Verification.ShouldBe(["dotnet test: 3 passed."]),
            () => description!.Cause.ShouldBe("The first attempt timed out."),
            () => description!.Attention.ShouldBe(["Not run against staging."]),
            () => description!.Notes.ShouldBe("## Migration\n\nNone."));
    }

    [Theory]
    [InlineData("🤖 Generated with [Claude Code](https://claude.com/claude-code)")]
    [InlineData("Generated with [Claude Code](https://claude.ai/code)")]
    [InlineData("🤖Generated with [Claude Code](https://claude.com/claude-code)  ")]
    public void WhenTheNotesEndWithTheClaudeCodeFooter_RemovesItAndKeepsTheRestIntact(string footer)
    {
        // Act
        PullRequestDescription? description = PullRequestDescription.TryCreate(
            Draft(notes: $"## Summary\n\n- Adds retry.\n- Logs each attempt.\n\n{footer}\n"));

        // Assert
        description.ShouldNotBeNull().Notes.ShouldBe("## Summary\n\n- Adds retry.\n- Logs each attempt.");
    }

    [Fact]
    public void WhenALineMentionsClaudeCodeWithoutBeingTheFooter_KeepsIt()
    {
        // Arrange
        const string notes = "Generated with [Claude Code](https://claude.com/claude-code) and reviewed by hand.";

        // Act
        PullRequestDescription? description = PullRequestDescription.TryCreate(Draft(notes: notes));

        // Assert
        description.ShouldNotBeNull().Notes.ShouldBe(notes);
    }

    [Theory]
    [InlineData("Co-Authored-By: Jane Doe <jane@example.com>")]
    [InlineData("co-authored-by: Claude <noreply@anthropic.com>")]
    [InlineData("CO-AUTHORED-BY: Claude <noreply@anthropic.com>")]
    public void WhenTheCauseCarriesATrailerInAnyCase_RemovesTheTrailer(string trailer)
    {
        // Act
        PullRequestDescription? description = PullRequestDescription.TryCreate(Draft(cause: $"The loop spun.\n\n{trailer}"));

        // Assert
        description.ShouldNotBeNull().Cause.ShouldBe("The loop spun.");
    }

    [Fact]
    public void WhenAListItemIsAttribution_RemovesTheItem()
    {
        // Act
        PullRequestDescription? description = PullRequestDescription.TryCreate(Draft(
            changes: ["Adds retry.", "🤖 Generated with [Claude Code](https://claude.com/claude-code)"],
            verification: ["dotnet test: 3 passed.", "Co-Authored-By: Claude <noreply@anthropic.com>"],
            attention: ["co-authored-by: Claude <noreply@anthropic.com>"]));

        // Assert
        description.ShouldNotBeNull().ShouldSatisfyAllConditions(
            () => description!.Changes.ShouldBe(["Adds retry."]),
            () => description!.Verification.ShouldBe(["dotnet test: 3 passed."]),
            () => description!.Attention.ShouldBeEmpty());
    }

    [Fact]
    public void WhenAnOptionalFieldIsOnlyAttributionOrBlank_DropsIt()
    {
        // Act
        PullRequestDescription? description = PullRequestDescription.TryCreate(Draft(
            cause: " \n\t",
            notes: "\n🤖 Generated with [Claude Code](https://claude.com/claude-code)\n\nCo-Authored-By: Claude <noreply@anthropic.com>\n"));

        // Assert
        description.ShouldNotBeNull().ShouldSatisfyAllConditions(
            () => description!.Cause.ShouldBeNull(),
            () => description!.Notes.ShouldBeNull());
    }

    [Fact]
    public void WhenNoChangeIsLeftOnceAttributionIsRemoved_ReturnsNull()
    {
        // Act
        PullRequestDescription? description =
            PullRequestDescription.TryCreate(Draft(changes: ["Co-Authored-By: Claude <noreply@anthropic.com>", "  "]));

        // Assert
        description.ShouldBeNull();
    }

    [Fact]
    public void WhenTheNotesUseCrLfLineEndings_NormalisesThemAndTrimsSurroundingBlankLines()
    {
        // Arrange — two trailing spaces are a Markdown hard line break, so inner lines keep them.
        const string notes = "\r\n\r\nFirst line.  \r\nSecond line.  \r\n\r\n";

        // Act
        PullRequestDescription? description = PullRequestDescription.TryCreate(Draft(notes: notes));

        // Assert
        description.ShouldNotBeNull().Notes.ShouldBe("First line.  \nSecond line.");
    }

    [Fact]
    public void WhenTheDraftIsMissing_ReturnsNull()
    {
        // Act
        PullRequestDescription? description = PullRequestDescription.TryCreate(null);

        // Assert
        description.ShouldBeNull();
    }

    public static TheoryData<RunPullRequestDescription> DraftsBreakingALimit() =>
    [
        Draft(changes: []),
        Draft(changes: [.. Enumerable.Repeat("Adds retry.", PullRequestDescription.MaxChanges + 1)]),
        Draft(changes: [new string('a', PullRequestDescription.ItemMaxLength + 1)]),
        Draft(changes: ["Adds\nretry."]),
        Draft(verification: []),
        Draft(verification: [.. Enumerable.Repeat("Ran it.", PullRequestDescription.MaxVerification + 1)]),
        Draft(verification: ["Ran\r\nit."]),
        Draft(attention: [.. Enumerable.Repeat("Check it.", PullRequestDescription.MaxAttention + 1)]),
        Draft(attention: [new string('a', PullRequestDescription.AttentionItemMaxLength + 1)]),
        Draft(cause: new string('a', PullRequestDescription.CauseMaxLength + 1)),
        Draft(notes: new string('a', PullRequestDescription.NotesMaxLength + 1)),
    ];

    [Theory]
    [MemberData(nameof(DraftsBreakingALimit))]
    public void WhenAFieldBreaksItsLimit_ReturnsNull(RunPullRequestDescription draft)
    {
        // Act
        PullRequestDescription? description = PullRequestDescription.TryCreate(draft);

        // Assert
        description.ShouldBeNull();
    }

    [Fact]
    public void LimitsCountCharactersNotUtf16Units()
    {
        // Act
        PullRequestDescription? description = PullRequestDescription.TryCreate(
            Draft(changes: [string.Concat(Enumerable.Repeat("🤖", PullRequestDescription.ItemMaxLength))]));

        // Assert
        description.ShouldNotBeNull();
    }

    [Fact]
    public void WhenTheScreenshotsSkippedReasonIsWithinItsLimit_KeepsItTrimmed()
    {
        // Act
        PullRequestDescription? description = PullRequestDescription.TryCreate(
            Draft(screenshotsSkipped: new string('a', PullRequestDescription.ScreenshotsSkippedMaxLength - 1) + " "));

        // Assert
        description.ShouldNotBeNull().ScreenshotsSkipped.ShouldBe(new string('a', PullRequestDescription.ScreenshotsSkippedMaxLength - 1));
    }

    [Fact]
    public void WhenNoScreenshotsSkippedReasonIsGiven_HasNone() =>
        PullRequestDescription.TryCreate(Draft()).ShouldNotBeNull().ScreenshotsSkipped.ShouldBeNull();

    [Theory]
    [InlineData("Chromium failed\nto start")]
    [InlineData("Chromium failed\rto start")]
    public void WhenTheScreenshotsSkippedReasonSpansLines_ReturnsNull(string reason) =>
        PullRequestDescription.TryCreate(Draft(screenshotsSkipped: reason)).ShouldBeNull();

    [Fact]
    public void WhenTheScreenshotsSkippedReasonIsOverItsLimit_ReturnsNull() =>
        PullRequestDescription.TryCreate(Draft(screenshotsSkipped: new string('a', PullRequestDescription.ScreenshotsSkippedMaxLength + 1)))
            .ShouldBeNull();

    [Fact]
    public void WhenTheScreenshotsSkippedReasonIsAnAttributionLine_DropsIt() =>
        PullRequestDescription.TryCreate(Draft(screenshotsSkipped: "Co-Authored-By: Claude <noreply@anthropic.com>"))
            .ShouldNotBeNull().ScreenshotsSkipped.ShouldBeNull();

    private static RunPullRequestDescription WithAnswers(params (string Id, string Text)[] answers) =>
        Draft() with { DescriptionItems = [.. answers.Select(answer => new RunDescriptionItemAnswer(answer.Id, answer.Text))] };

    private static (string Id, string Text)[] Kept(PullRequestDescription? description) =>
        [.. description.ShouldNotBeNull().DescriptionItems.Select(answer => (answer.Id.ToString(), answer.Text))];

    [Fact]
    public void WhenADraftHasNoAnswers_HasNone() =>
        Kept(PullRequestDescription.TryCreate(Draft())).ShouldBeEmpty();

    [Fact]
    public void WhenAnswersAreWithinTheirLimits_KeepsThemTrimmedInIdOrder()
    {
        // Act
        PullRequestDescription? description = PullRequestDescription.TryCreate(WithAnswers(
            ("D3", "Ran `make smoke`.\n\nIt passed.\n"),
            ("D1", new string('a', PullRequestDescription.DescriptionItemMaxLength))));

        // Assert
        Kept(description).ShouldBe([("D1", new string('a', PullRequestDescription.DescriptionItemMaxLength)), ("D3", "Ran `make smoke`.\n\nIt passed.")]);
    }

    [Theory]
    [InlineData("D0")]
    [InlineData("D9")]
    [InlineData("1")]
    public void WhenAnAnswerHasAnIdThatCannotBeListed_DropsIt(string id) =>
        Kept(PullRequestDescription.TryCreate(WithAnswers((id, "Done."), ("D1", "Kept.")))).ShouldBe([("D1", "Kept.")]);

    [Fact]
    public void WhenAnIdIsAnsweredTwice_KeepsTheFirstAnswer() =>
        Kept(PullRequestDescription.TryCreate(WithAnswers(("D1", "First."), ("D1", "Second.")))).ShouldBe([("D1", "First.")]);

    [Theory]
    [InlineData("  \n ")]
    [InlineData("Co-Authored-By: Claude <noreply@anthropic.com>")]
    public void WhenAnAnswerIsBlankOnceScrubbed_DropsIt(string text) =>
        Kept(PullRequestDescription.TryCreate(WithAnswers(("D1", text)))).ShouldBeEmpty();

    [Fact]
    public void WhenAnAnswerIsOverItsLimit_ReturnsNull() =>
        PullRequestDescription.TryCreate(WithAnswers(("D1", new string('a', PullRequestDescription.DescriptionItemMaxLength + 1)))).ShouldBeNull();

    [Fact]
    public void WhenThereAreMoreAnswersThanItems_ReturnsNull() =>
        PullRequestDescription.TryCreate(WithAnswers(
            [.. Enumerable.Range(1, PullRequestDescription.MaxDescriptionItems + 1).Select(number => ("D1", $"Answer {number}."))]))
            .ShouldBeNull();
    private static RunCriterionTests Entry(string id, string? noTest = null, params (string File, string Name)[] tests) =>
        new(id, [.. tests.Select(test => new RunCriterionTest(test.File, test.Name))], noTest);

    private static RunPullRequestDescription WithCriterionTests(params RunCriterionTests[] entries) =>
        Draft() with { CriterionTests = entries };

    private static string[] KeptCriteria(PullRequestDescription? description) =>
        [.. description.ShouldNotBeNull().CriterionTests.Select(answer =>
            $"{answer.Id}|{string.Join(';', answer.Tests.Select(test => test.File + "#" + test.Name))}|{answer.NoTest}")];

    [Fact]
    public void WhenADraftHasNoCriterionTests_HasNone() =>
        KeptCriteria(PullRequestDescription.TryCreate(Draft())).ShouldBeEmpty();

    [Fact]
    public void WhenCriterionTestsAreWithinTheirLimits_KeepsThemTrimmedInIdOrder()
    {
        // Act
        PullRequestDescription? description = PullRequestDescription.TryCreate(WithCriterionTests(
            Entry("AC12", noTest: " A person checks the dashboard. "),
            Entry("AC2", null, (" tests/A.cs ", " Retries "), ("tests/B.cs", "Logs"))));

        // Assert
        KeptCriteria(description).ShouldBe(["AC2|tests/A.cs#Retries;tests/B.cs#Logs|", "AC12||A person checks the dashboard."]);
    }

    [Theory]
    [InlineData("AC0")]
    [InlineData("AC41")]
    [InlineData("D1")]
    public void WhenAnEntryHasAnUnknownId_DropsIt(string id) =>
        KeptCriteria(PullRequestDescription.TryCreate(WithCriterionTests(Entry(id, "No test."), Entry("AC1", "Kept."))))
            .ShouldBe(["AC1||Kept."]);

    [Fact]
    public void WhenAnIdIsRepeated_KeepsTheFirstEntry() =>
        KeptCriteria(PullRequestDescription.TryCreate(WithCriterionTests(Entry("AC1", "First."), Entry("AC1", "Second."))))
            .ShouldBe(["AC1||First."]);

    [Theory]
    [InlineData("  ")]
    [InlineData("Co-Authored-By: Claude <noreply@anthropic.com>")]
    public void WhenAnEntryHasNeitherATestNorAReasonOnceScrubbed_DropsIt(string blank) =>
        KeptCriteria(PullRequestDescription.TryCreate(WithCriterionTests(Entry("AC1", blank, (blank, "Name"), ("tests/A.cs", blank)))))
            .ShouldBeEmpty();

    [Fact]
    public void WhenAnEntryHasNoTestsAndNoReason_DropsIt() =>
        KeptCriteria(PullRequestDescription.TryCreate(WithCriterionTests(Entry("AC1")))).ShouldBeEmpty();

    [Fact]
    public void WhenThereAreMoreEntriesThanCriteria_ReturnsNull() =>
        PullRequestDescription.TryCreate(WithCriterionTests(
            [.. Enumerable.Range(1, PullRequestDescription.MaxCriterionTests + 1).Select(number => Entry("AC1", $"Reason {number}."))]))
            .ShouldBeNull();

    [Fact]
    public void WhenAnEntryNamesTooManyTests_ReturnsNull() =>
        PullRequestDescription.TryCreate(WithCriterionTests(Entry(
            "AC1",
            null,
            [.. Enumerable.Range(1, PullRequestDescription.MaxTestsPerCriterion + 1).Select(number => ("tests/A.cs", $"Test{number}"))])))
            .ShouldBeNull();

    [Theory]
    [InlineData(PullRequestDescription.TestFileMaxLength + 1, 1, 1)]
    [InlineData(1, PullRequestDescription.TestNameMaxLength + 1, 1)]
    [InlineData(1, 1, PullRequestDescription.NoTestMaxLength + 1)]
    public void WhenAValueIsOverItsLimit_ReturnsNull(int fileLength, int nameLength, int noTestLength) =>
        PullRequestDescription.TryCreate(WithCriterionTests(
            Entry("AC1", new string('r', noTestLength), (new string('f', fileLength), new string('n', nameLength)))))
            .ShouldBeNull();

    [Fact]
    public void WhenValuesAreAtTheirLimits_KeepsThem() =>
        KeptCriteria(PullRequestDescription.TryCreate(WithCriterionTests(Entry(
            "AC1",
            new string('r', PullRequestDescription.NoTestMaxLength),
            (new string('f', PullRequestDescription.TestFileMaxLength), new string('n', PullRequestDescription.TestNameMaxLength))))))
            .ShouldHaveSingleItem();

    [Theory]
    [InlineData("tests/A.cs\nmore", "Name", "Reason")]
    [InlineData("tests/A.cs", "Na\rme", "Reason")]
    [InlineData("tests/A.cs", "Name", "Two\nlines")]
    public void WhenAValueSpansLines_ReturnsNull(string file, string name, string noTest) =>
        PullRequestDescription.TryCreate(WithCriterionTests(
            Entry("AC1", noTest, (file, name))))
            .ShouldBeNull();
}
