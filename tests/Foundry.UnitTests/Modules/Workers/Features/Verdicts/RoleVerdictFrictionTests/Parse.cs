using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Verdicts.RoleVerdictFrictionTests;

/// <summary>Every role verdict requires the shared <c>friction</c> definition, read the same way by each role's parser.</summary>
public sealed class Parse
{
    private const string NeedsInputQuestions =
        """[{"question":"Which page?","problem":"Two are configured.","impact":"Migrations target the wrong one.","options":["SQLite","Postgres"],"recommendation":{"option":"b","reason":"Production runs it."},"evidence":["src/Db.cs:12 opens SQLite"]}]""";

    // Each sample is a verdict the role's parser accepts once it carries friction.
    public static TheoryData<string, string> Samples => new()
    {
        { "triage", """{"outcome":"ready","kind":"feature","demand":"routine","demandReason":"none","screenshots":"none","screenshotsReason":"none"}""" },
        { "triage", $$"""{"outcome":"needs_input","kind":"bug","questions":{{NeedsInputQuestions}}}""" },
        { "triage", """{"outcome":"blocked","kind":"feature","blockedBy":[{"issue":15,"reason":"Needs the auth module."}]}""" },
        { "implement", """{"outcome":"done","pullRequest":{"summary":"add retry","changes":["Adds retry."],"verification":["dotnet test: passed."]}}""" },
        { "implement", $$"""{"outcome":"needs_input","questions":{{NeedsInputQuestions}}}""" },
        { "review", ReviewSample },
    };

    private const string ReviewSample =
        """{"summary":"Adds retry.","findings":[],"dimensions":{"correctness":{"status":"checked","note":"Read it."},"criteria":{"status":"checked","note":"All met."},"tests":{"status":"checked","note":"Covered."},"security":{"status":"not_applicable","note":"No input."},"quality":{"status":"checked","note":"Fine."},"design":{"status":"checked","note":"Fine."},"conventions":{"status":"checked","note":"Fine."}},"criteria":[],"tests":{"assessment":"adequate","reason":"Covered.","coveringTests":["tests/a_test.go"]},"scanFindings":[]}""";

    private static IWorkerVerdictParser ParserFor(string role) => role switch
    {
        "triage" => new TriageVerdictParser(),
        "implement" => new ImplementVerdictParser(),
        _ => new ReviewVerdictParser(),
    };

    private static JsonObject WithFriction(string sample, string friction)
    {
        JsonObject output = JsonNode.Parse(sample)!.AsObject();
        output["friction"] = JsonNode.Parse(friction);
        return output;
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void WhenTheVerdictOmitsFriction_RecordsAnInvalidVerdict(string role, string sample)
    {
        // Act
        RunVerdict verdict = ParserFor(role).Parse(JsonNode.Parse(sample)!.AsObject());

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void WhenTheFrictionIsEmpty_RecordsAValidVerdictWithNoFriction(string role, string sample)
    {
        // Act
        RunVerdict verdict = ParserFor(role).Parse(WithFriction(sample, "[]"));

        // Assert
        verdict.ShouldSatisfyAllConditions(
            () => verdict.Status.ShouldBeOneOf(RunVerdictStatus.Done, RunVerdictStatus.NeedsInput),
            () => verdict.Friction.ShouldNotBeNull().ShouldBeEmpty());
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void WhenTheVerdictReportsFriction_RecordsItsItems(string role, string sample)
    {
        // Act
        RunVerdict verdict = ParserFor(role).Parse(WithFriction(
            sample,
            """[{"category":"missing_tool","note":"No jq in the image."},{"category":"unclear_spec","note":"The issue named a missing file."}]"""));

        // Assert
        verdict.Friction.ShouldNotBeNull().Select(item => (item.Category, item.Note)).ShouldBe(
        [
            (FrictionCategory.MissingTool, "No jq in the image."),
            (FrictionCategory.UnclearSpec, "The issue named a missing file."),
        ]);
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void WhenTheFrictionHasAFourthItem_RecordsAnInvalidVerdict(string role, string sample)
    {
        // Act
        RunVerdict verdict = ParserFor(role).Parse(WithFriction(
            sample,
            """[{"category":"other","note":"a"},{"category":"other","note":"b"},{"category":"other","note":"c"},{"category":"other","note":"d"}]"""));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void WhenAFrictionCategoryIsOutsideTheList_RecordsAnInvalidVerdict(string role, string sample)
    {
        // Act
        RunVerdict verdict = ParserFor(role).Parse(WithFriction(sample, """[{"category":"tooling","note":"a"}]"""));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void WhenAFrictionNoteIsOver200Characters_RecordsAnInvalidVerdict(string role, string sample)
    {
        // Arrange
        string note = new('a', 201);

        // Act
        RunVerdict verdict = ParserFor(role).Parse(WithFriction(sample, $$"""[{"category":"other","note":"{{note}}"}]"""));

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }
}
