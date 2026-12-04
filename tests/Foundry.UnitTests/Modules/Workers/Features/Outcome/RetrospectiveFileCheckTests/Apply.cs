using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Outcome;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.RetrospectiveFileCheckTests;

public sealed class Apply
{
    private static readonly RetrospectiveSourceFacts Source = RetrospectiveSourceFacts.From(
        CommitSha.From("abababababababababababababababababababab"),
        ["src/A.cs", "workers/entrypoint.sh"]);

    private static RetrospectiveSuggestion Suggestion(string target, params string[] files) =>
        new(target, "t", "s", "c", ["Given a, when b, then c"], "refactor", 3, "S", "high", ["e1"], files, RevertOf: null);

    [Fact]
    public void WhenEveryFileIsInTheTree_KeepsTheSuggestion()
    {
        // Act
        RetrospectiveFileCheck.Result result = RetrospectiveFileCheck.Apply([Suggestion("foundry", "src/A.cs")], Source);

        // Assert
        result.Kept.ShouldHaveSingleItem();
        result.Dropped.ShouldBeEmpty();
    }

    [Fact]
    public void WhenAFileIsNotInTheTree_DropsTheSuggestion()
    {
        // Act
        RetrospectiveFileCheck.Result result = RetrospectiveFileCheck.Apply([Suggestion("foundry", "src/A.cs", "src/Gone.cs")], Source);

        // Assert
        result.Kept.ShouldBeEmpty();
        result.Dropped.ShouldHaveSingleItem().Reason.ShouldContain("src/Gone.cs");
    }

    [Fact]
    public void WhenARepositorySuggestionNamesFiles_DropsIt()
    {
        // Act
        RetrospectiveFileCheck.Result result = RetrospectiveFileCheck.Apply(
            [Suggestion("6d1f0a4e-9a51-4c0f-9a3c-111111111111", "src/A.cs")],
            Source);

        // Assert
        result.Dropped.ShouldHaveSingleItem();
    }

    [Fact]
    public void WhenTheRunReadNoSource_DropsASuggestionWithFiles()
    {
        // Act
        RetrospectiveFileCheck.Result result = RetrospectiveFileCheck.Apply([Suggestion("foundry", "src/A.cs")], source: null);

        // Assert
        result.Dropped.ShouldHaveSingleItem();
    }

    [Fact]
    public void WhenTheRunReadNoSource_KeepsASuggestionWithoutFiles()
    {
        // Act
        RetrospectiveFileCheck.Result result = RetrospectiveFileCheck.Apply([Suggestion("foundry")], source: null);

        // Assert
        result.Kept.ShouldHaveSingleItem();
    }

    [Fact]
    public void WhenTheRunReadTheSource_DropsAFoundrySuggestionWithoutFiles()
    {
        // Act
        RetrospectiveFileCheck.Result result = RetrospectiveFileCheck.Apply([Suggestion("foundry")], Source);

        // Assert
        result.Kept.ShouldBeEmpty();
        result.Dropped.ShouldHaveSingleItem().Reason.ShouldContain("names no files");
    }

    [Fact]
    public void WhenAnImplementedWithdrawalNamesOnlyFilesInTheTree_KeepsIt()
    {
        // Act
        RetrospectiveFileCheck.WithdrawalResult result = RetrospectiveFileCheck.Apply(
            [Implemented("s1", "src/A.cs", "workers/entrypoint.sh")],
            Source);

        // Assert
        result.Kept.ShouldHaveSingleItem().SuggestionId.ShouldBe("s1");
        result.Dropped.ShouldBeEmpty();
    }

    [Fact]
    public void WhenAnImplementedWithdrawalNamesAFileNotInTheTree_DropsItNamingThePath()
    {
        // Act
        RetrospectiveFileCheck.WithdrawalResult result = RetrospectiveFileCheck.Apply(
            [Implemented("s1", "src/A.cs", "src/Gone.cs")],
            Source);

        // Assert
        result.Kept.ShouldBeEmpty();
        result.Dropped.ShouldHaveSingleItem().ShouldBe(new RetrospectiveFileCheck.WithdrawalDrop(
            "s1",
            "'src/Gone.cs' is not in the tree of commit abababababababababababababababababababab"));
    }

    [Fact]
    public void WhenTheRunReadNoSource_DropsAnImplementedWithdrawal()
    {
        // Act
        RetrospectiveFileCheck.WithdrawalResult result = RetrospectiveFileCheck.Apply([Implemented("s1", "src/A.cs")], source: null);

        // Assert
        result.Kept.ShouldBeEmpty();
        result.Dropped.ShouldHaveSingleItem().ShouldBe(
            new RetrospectiveFileCheck.WithdrawalDrop("s1", "it names files but the run read no source"));
    }

    [Fact]
    public void WhenTheRunReadNoSource_KeepsWithdrawalsOfOtherKinds()
    {
        // Arrange
        RetrospectiveWithdrawal resolved = new("s1", "resolved", ["e1"], null, [], null);
        RetrospectiveWithdrawal superseded = new("s2", "superseded", [], "s3", [], null);

        // Act
        RetrospectiveFileCheck.WithdrawalResult result = RetrospectiveFileCheck.Apply([resolved, superseded], source: null);

        // Assert
        result.Kept.ShouldBe([resolved, superseded]);
        result.Dropped.ShouldBeEmpty();
    }

    private static RetrospectiveWithdrawal Implemented(string suggestionId, params string[] files) =>
        new(suggestionId, "implemented", [], null, files, "The named files implement it.");

    [Fact]
    public void WhenTheRunReadTheSource_KeepsARepositorySuggestionWithoutFiles()
    {
        // Act
        RetrospectiveFileCheck.Result result = RetrospectiveFileCheck.Apply(
            [Suggestion("6d1f0a4e-9a51-4c0f-9a3c-111111111111")],
            Source);

        // Assert
        result.Kept.ShouldHaveSingleItem();
    }
}
