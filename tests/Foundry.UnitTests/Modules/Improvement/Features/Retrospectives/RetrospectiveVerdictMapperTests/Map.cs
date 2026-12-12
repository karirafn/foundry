using Foundry.Modules.Improvement.Domain.Audits;
using Foundry.Modules.Improvement.Domain.Intake;
using Foundry.Modules.Improvement.Features.Retrospectives;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Features.Retrospectives.RetrospectiveVerdictMapperTests;

public sealed class Map
{
    private static readonly Guid RepositoryId = Guid.NewGuid();
    private static readonly AuditInput Input = new("{}", "[]", null, null, [], [RepositoryId], null, "repository_unset");

    [Fact]
    public void WhenTheTargetIsFoundry_ProposesWithNoRepository()
    {
        // Act
        MappedVerdict mapped = RetrospectiveVerdictMapper.Map(Completed(suggestions: [Suggested("foundry")]), Input);

        // Assert
        mapped.Verdict.Proposals.ShouldHaveSingleItem().TargetRepositoryId.ShouldBeNull();
        mapped.Drops.ShouldBeEmpty();
    }

    [Fact]
    public void WhenTheTargetIsAGivenRepository_ProposesForIt()
    {
        // Act
        MappedVerdict mapped = RetrospectiveVerdictMapper.Map(Completed(suggestions: [Suggested(RepositoryId.ToString())]), Input);

        // Assert
        mapped.Verdict.Proposals.ShouldHaveSingleItem().TargetRepositoryId.ShouldBe(MonitoredRepositoryId.From(RepositoryId));
    }

    [Theory]
    [InlineData("Foundry")]
    [InlineData("owner/name")]
    [InlineData("8f0e1c9a-0000-4000-8000-000000000001")]
    public void WhenTheTargetIsNeitherFoundryNorAGivenRepository_DropsItAsSchemaInvalid(string target)
    {
        // Act
        MappedVerdict mapped = RetrospectiveVerdictMapper.Map(Completed(suggestions: [Suggested(target)]), Input);

        // Assert
        mapped.Verdict.Proposals.ShouldBeEmpty();
        mapped.Drops.ShouldHaveSingleItem().ShouldBe(new IntakeDrop(IntakeDropReason.SchemaInvalid, "suggestion 1", "target"));
    }

    [Fact]
    public void WhenARevertNamesASuggestionId_ProposesItAsARevert()
    {
        // Arrange
        Guid reverted = Guid.NewGuid();

        // Act
        MappedVerdict mapped = RetrospectiveVerdictMapper.Map(
            Completed(reverts: [Suggested("foundry", reverted.ToString())]),
            Input);

        // Assert
        mapped.Verdict.Proposals.ShouldHaveSingleItem().RevertOf!.Value.Value.ShouldBe(reverted);
    }

    [Fact]
    public void WhenARevertNamesNoReadableId_DropsItAsUnknownSuggestionId()
    {
        // Act
        MappedVerdict mapped = RetrospectiveVerdictMapper.Map(Completed(reverts: [Suggested("foundry", "s-1")]), Input);

        // Assert
        mapped.Verdict.Proposals.ShouldBeEmpty();
        mapped.Drops.ShouldHaveSingleItem().ShouldBe(new IntakeDrop(IntakeDropReason.UnknownSuggestionId, "revert 1", "s-1"));
    }

    [Fact]
    public void WhenAWithdrawalIsSuperseded_CarriesTheSuccessor()
    {
        // Arrange
        Guid withdrawn = Guid.NewGuid();
        Guid successor = Guid.NewGuid();

        // Act
        MappedVerdict mapped = RetrospectiveVerdictMapper.Map(
            Completed(withdrawals: [new RetrospectiveWithdrawal(withdrawn.ToString(), "superseded", [], successor.ToString(), [], null)]),
            Input);

        // Assert
        mapped.Verdict.Withdrawals.ShouldHaveSingleItem()
            .ShouldBe(new SuggestionWithdrawalRequest(withdrawn, WithdrawalKind.Superseded, [], successor), new WithdrawalComparer());
    }

    [Fact]
    public void WhenAWithdrawalIsImplemented_CarriesTheNoteWithoutEntriesOrSuccessor()
    {
        // Arrange
        Guid withdrawn = Guid.NewGuid();

        // Act
        MappedVerdict mapped = RetrospectiveVerdictMapper.Map(
            Completed(withdrawals:
            [
                new RetrospectiveWithdrawal(withdrawn.ToString(), "implemented", [], null, ["src/A.cs"], "A.cs retries the clone."),
            ]),
            Input);

        // Assert
        mapped.Drops.ShouldBeEmpty();
        mapped.Verdict.Withdrawals.ShouldHaveSingleItem().ShouldBe(
            new SuggestionWithdrawalRequest(withdrawn, WithdrawalKind.Implemented, [], null, "A.cs retries the clone."),
            new WithdrawalComparer());
    }

    [Fact]
    public void WhenAWithdrawalHasAnUnknownKind_DropsItAsSchemaInvalid()
    {
        // Arrange
        Guid withdrawn = Guid.NewGuid();

        // Act
        MappedVerdict mapped = RetrospectiveVerdictMapper.Map(
            Completed(withdrawals: [new RetrospectiveWithdrawal(withdrawn.ToString(), "obsolete", ["e1"], null, [], null)]),
            Input);

        // Assert
        mapped.Verdict.Withdrawals.ShouldBeEmpty();
        mapped.Drops.ShouldHaveSingleItem().ShouldBe(
            new IntakeDrop(IntakeDropReason.SchemaInvalid, $"withdrawal of {withdrawn}", "kind"));
    }

    [Fact]
    public void WhenASightingNamesNoReadableId_DropsItAsUnknownSuggestionId()
    {
        // Act
        MappedVerdict mapped = RetrospectiveVerdictMapper.Map(
            Completed(sightings: [new RetrospectiveSighting("s-2", ["e1"], null)]),
            Input);

        // Assert
        mapped.Verdict.Citations.ShouldBeEmpty();
        mapped.Drops.ShouldHaveSingleItem().Reason.ShouldBe(IntakeDropReason.UnknownSuggestionId);
    }

    private static RetrospectiveRunCompleted Completed(
        IReadOnlyList<RetrospectiveSuggestion>? suggestions = null,
        IReadOnlyList<RetrospectiveSighting>? sightings = null,
        IReadOnlyList<RetrospectiveWithdrawal>? withdrawals = null,
        IReadOnlyList<RetrospectiveSuggestion>? reverts = null) =>
        new(
            Guid.NewGuid(),
            WorkerRunId.New(),
            null,
            "summary",
            [],
            suggestions ?? [],
            sightings ?? [],
            withdrawals ?? [],
            reverts ?? [],
            0,
            DateTimeOffset.UnixEpoch);

    private static RetrospectiveSuggestion Suggested(string target, string? revertOf = null) =>
        new(target, "Title", "Summary", "Change", ["Criterion"], "feature", 4, "S", "medium", ["e1"], [], revertOf);

    private sealed class WithdrawalComparer : IEqualityComparer<SuggestionWithdrawalRequest>
    {
        public bool Equals(SuggestionWithdrawalRequest? x, SuggestionWithdrawalRequest? y) =>
            x is not null && y is not null
            && x.SuggestionId == y.SuggestionId
            && x.Kind == y.Kind
            && x.EntryIds.SequenceEqual(y.EntryIds)
            && x.SupersededBy == y.SupersededBy
            && x.Note == y.Note;

        public int GetHashCode(SuggestionWithdrawalRequest obj) => obj.SuggestionId.GetHashCode();
    }
}
