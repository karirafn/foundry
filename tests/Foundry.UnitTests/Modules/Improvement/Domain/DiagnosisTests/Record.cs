using Foundry.Modules.Improvement.Domain.Entities;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Shared;

using Shouldly;

using Xunit;

using static Foundry.UnitTests.Modules.Improvement.Domain.IntakeBuilder;

namespace Foundry.UnitTests.Modules.Improvement.Domain.DiagnosisTests;

public sealed class Record
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static Result<Diagnosis> RecordDiagnosis(
        string category = "unclear_spec",
        string summary = "The issue never named the test command.",
        IReadOnlyList<string>? evidence = null,
        IReadOnlyList<MetricEntry>? supplied = null) =>
        Diagnosis.Record(
            Guid.NewGuid(),
            Guid.NewGuid(),
            category,
            summary,
            evidence ?? ["i1"],
            supplied ?? [Entry("i1"), Entry("i2")],
            ["unclear_spec: the task was vague"],
            At);

    [Fact]
    public void WhenEveryCitedIdWasSupplied_KeepsASnapshotOfOnlyTheCitedEntries()
    {
        // Arrange
        Guid runId = Guid.NewGuid();

        // Act
        Diagnosis diagnosis = RecordDiagnosis(supplied: [Entry("i1", [runId], value: 2m), Entry("i2")])
            .ShouldBeOfType<Result<Diagnosis>.Success>().Value;

        // Assert
        EvidenceSnapshot snapshot = diagnosis.Evidence.ShouldHaveSingleItem();
        diagnosis.ShouldSatisfyAllConditions(
            () => diagnosis.Category.ShouldBe(DiagnosisCategory.UnclearSpec),
            () => snapshot.EntryId.ShouldBe("i1"),
            () => snapshot.Value.ShouldBe(2m),
            () => snapshot.RunIds.ShouldBe([runId]),
            () => diagnosis.DiagnosedAt.ShouldBe(At));
    }

    [Fact]
    public void WhenTheCategoryIsNotADiagnosisCategory_Fails()
    {
        // Act
        Result<Diagnosis> result = RecordDiagnosis(category: "bad_luck");

        // Assert
        result.ShouldBeOfType<Result<Diagnosis>.Failure>().Error.Code.ShouldBe("Improvement.UnknownDiagnosisCategory");
    }

    [Fact]
    public void WhenItCitesAnIdTheRunWasNotGiven_Fails()
    {
        // Act
        Result<Diagnosis> result = RecordDiagnosis(evidence: ["i1", "i9"]);

        // Assert
        result.ShouldBeOfType<Result<Diagnosis>.Failure>().Error.Code.ShouldBe("Improvement.UnknownDiagnosisEvidence");
    }

    [Fact]
    public void WhenItCitesNothing_Fails()
    {
        // Act
        Result<Diagnosis> result = RecordDiagnosis(evidence: []);

        // Assert
        result.ShouldBeOfType<Result<Diagnosis>.Failure>().Error.Code.ShouldBe("Improvement.UncitedDiagnosis");
    }

    [Fact]
    public void WhenTheSummaryIsLongerThanItsLimit_Fails()
    {
        // Act
        Result<Diagnosis> result = RecordDiagnosis(summary: new string('x', Diagnosis.SummaryMaxLength + 1));

        // Assert
        result.ShouldBeOfType<Result<Diagnosis>.Failure>().Error.Code.ShouldBe("Improvement.InvalidDiagnosisSummary");
    }
}
