using System.Text.Json.Nodes;

using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Verdicts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Verdicts.RetrospectiveVerdictTests;

public sealed class Parse
{
    private const string Suggestion =
        """
        {"target": "foundry", "title": "Drop a check", "summary": "s", "change": "c",
         "acceptanceCriteria": ["Given a, when b, then c"], "type": "refactor", "benefit": 3,
         "effort": "S", "confidence": "high", "evidence": ["failures.by_role"], "files": ["src/A.cs"]}
        """;

    private readonly RetrospectiveVerdictParser _sut = new();

    private static JsonObject Json(string json) => JsonNode.Parse(json)!.AsObject();

    private static string Verdict(string suggestions = "[]", string sightings = "[]", string withdrawals = "[]", string reverts = "[]") =>
        $$"""
        {"summary": "Quiet week.", "friction": [], "suggestions": {{suggestions}}, "sightings": {{sightings}},
         "withdrawals": {{withdrawals}}, "reverts": {{reverts}}}
        """;

    [Fact]
    public void Role_IsRetrospective()
    {
        // Assert
        _sut.Role.ShouldBe(WorkerRole.Retrospective);
    }

    [Fact]
    public void WhenEveryArrayIsEmpty_TheVerdictIsDone()
    {
        // Act
        RetrospectiveVerdict? verdict = RetrospectiveVerdict.TryParse(Json(Verdict()));

        // Assert
        verdict.ShouldNotBeNull();
        verdict.Summary.ShouldBe("Quiet week.");
        verdict.Suggestions.ShouldBeEmpty();
        _sut.Parse(Json(Verdict())).Status.ShouldBe(RunVerdictStatus.Done);
    }

    [Fact]
    public void WhenTheVerdictCarriesEveryArray_ReadsEach()
    {
        // Arrange
        string revert = Suggestion.TrimEnd().TrimEnd('}') + """, "revertOf": "6d1f0a4e-9a51-4c0f-9a3c-111111111111"}""";

        // Act
        RetrospectiveVerdict? verdict = RetrospectiveVerdict.TryParse(Json(Verdict(
            suggestions: $"[{Suggestion}]",
            sightings: """[{"suggestionId": "s1", "evidence": ["e1"], "reRaiseReason": "It returned."}]""",
            withdrawals: """[{"suggestionId": "s2", "kind": "superseded", "supersededBy": "s3"}]""",
            reverts: $"[{revert}]")));

        // Assert
        verdict.ShouldNotBeNull();
        verdict.Suggestions.ShouldHaveSingleItem().Files.ShouldBe(["src/A.cs"]);
        verdict.Suggestions[0].RevertOf.ShouldBeNull();
        verdict.Sightings.ShouldHaveSingleItem().ReRaiseReason.ShouldBe("It returned.");
        verdict.Withdrawals.ShouldHaveSingleItem().Kind.ShouldBe("superseded");
        verdict.Reverts.ShouldHaveSingleItem().RevertOf.ShouldBe("6d1f0a4e-9a51-4c0f-9a3c-111111111111");
    }

    [Fact]
    public void WhenARevertNamesNoSuggestion_TheVerdictIsInvalid()
    {
        // Act
        RetrospectiveVerdict? verdict = RetrospectiveVerdict.TryParse(Json(Verdict(reverts: $"[{Suggestion}]")));

        // Assert
        verdict.ShouldBeNull();
    }

    [Fact]
    public void WhenASuggestionCitesNoEvidence_TheVerdictIsInvalid()
    {
        // Arrange
        string uncited = Suggestion.Replace("""["failures.by_role"]""", "[]", StringComparison.Ordinal);

        // Act
        RetrospectiveVerdict? verdict = RetrospectiveVerdict.TryParse(Json(Verdict(suggestions: $"[{uncited}]")));

        // Assert
        verdict.ShouldBeNull();
    }

    [Fact]
    public void WhenTheSummaryIsLongerThanFiveHundredCharacters_TheVerdictIsInvalid()
    {
        // Arrange
        JsonObject output = Json(Verdict());
        output["summary"] = new string('a', 501);

        // Act
        RunVerdict verdict = _sut.Parse(output);

        // Assert
        verdict.Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Fact]
    public void WhenAnArrayIsMissing_TheVerdictIsInvalid()
    {
        // Arrange
        JsonObject output = Json(Verdict());
        output.Remove("reverts");

        // Act
        RetrospectiveVerdict? verdict = RetrospectiveVerdict.TryParse(output);

        // Assert
        verdict.ShouldBeNull();
    }

    [Fact]
    public void WhenAWithdrawalHasAnUnknownKind_TheVerdictIsInvalid()
    {
        // Act
        RetrospectiveVerdict? verdict = RetrospectiveVerdict.TryParse(Json(Verdict(
            withdrawals: """[{"suggestionId": "s2", "kind": "forgotten"}]""")));

        // Assert
        verdict.ShouldBeNull();
    }

    [Fact]
    public void WhenAWithdrawalIsImplemented_ReadsItsFilesAndNote()
    {
        // Act
        RetrospectiveVerdict? verdict = RetrospectiveVerdict.TryParse(Json(Verdict(
            withdrawals: """[{"suggestionId": "s2", "kind": "implemented", "files": ["src/A.cs"], "note": "A.cs retries."}]""")));

        // Assert
        RetrospectiveWithdrawal withdrawal = verdict.ShouldNotBeNull().Withdrawals.ShouldHaveSingleItem();
        withdrawal.ShouldSatisfyAllConditions(
            () => withdrawal.Kind.ShouldBe("implemented"),
            () => withdrawal.Files.ShouldBe(["src/A.cs"]),
            () => withdrawal.Note.ShouldBe("A.cs retries."),
            () => withdrawal.Evidence.ShouldBeEmpty());
    }

    [Fact]
    public void WhenAWithdrawalIsSuperseded_CarriesNoFilesOrNote()
    {
        // Act
        RetrospectiveVerdict? verdict = RetrospectiveVerdict.TryParse(Json(Verdict(
            withdrawals: """[{"suggestionId": "s2", "kind": "superseded", "supersededBy": "s3"}]""")));

        // Assert
        RetrospectiveWithdrawal withdrawal = verdict.ShouldNotBeNull().Withdrawals.ShouldHaveSingleItem();
        withdrawal.Files.ShouldBeEmpty();
        withdrawal.Note.ShouldBeNull();
    }

    [Theory]
    [InlineData("""{"suggestionId": "s2", "kind": "implemented", "note": "A.cs retries."}""")]
    [InlineData("""{"suggestionId": "s2", "kind": "implemented", "files": [], "note": "A.cs retries."}""")]
    [InlineData("""{"suggestionId": "s2", "kind": "implemented", "files": ["src/A.cs"]}""")]
    [InlineData("""{"suggestionId": "s2", "kind": "implemented", "files": ["src/A.cs"], "note": " "}""")]
    [InlineData("""{"suggestionId": "s2", "kind": "implemented", "files": ["src/A.cs"], "note": "A.cs retries.", "evidence": ["e1"]}""")]
    [InlineData("""{"suggestionId": "s2", "kind": "resolved", "evidence": ["e1"], "files": ["src/A.cs"]}""")]
    [InlineData("""{"suggestionId": "s2", "kind": "superseded", "supersededBy": "s3", "note": "A.cs retries."}""")]
    public void WhenAWithdrawalBreaksTheImplementedRules_TheVerdictIsInvalid(string withdrawal)
    {
        // Act
        RetrospectiveVerdict? verdict = RetrospectiveVerdict.TryParse(Json(Verdict(withdrawals: $"[{withdrawal}]")));

        // Assert
        verdict.ShouldBeNull();
    }

    [Fact]
    public void WhenAnImplementedNoteIsLongerThanTwoHundredCharacters_TheVerdictIsInvalid()
    {
        // Arrange
        string note = new('n', 201);

        // Act
        RetrospectiveVerdict? verdict = RetrospectiveVerdict.TryParse(Json(Verdict(
            withdrawals: $$"""[{"suggestionId": "s2", "kind": "implemented", "files": ["src/A.cs"], "note": "{{note}}"}]""")));

        // Assert
        verdict.ShouldBeNull();
    }

    [Fact]
    public void WhenAWithdrawalCarriesAnEmptyEvidenceList_TheVerdictIsInvalid()
    {
        // Act
        RetrospectiveVerdict? verdict = RetrospectiveVerdict.TryParse(Json(Verdict(
            withdrawals: """[{"suggestionId": "s2", "kind": "superseded", "evidence": [], "supersededBy": "s3"}]""")));

        // Assert
        verdict.ShouldBeNull();
    }
}
