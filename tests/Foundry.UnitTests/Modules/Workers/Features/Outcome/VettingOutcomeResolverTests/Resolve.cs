using System.Text.Json.Nodes;

using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Outcome;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.VettingOutcomeResolverTests;

public sealed class Resolve
{
    private readonly VettingOutcomeResolver _sut =
        new(new ContainerOutputParser(NullLogger<ContainerOutputParser>.Instance, new PlanUsageWindowReader(), TimeProvider.System));

    internal static ActiveRun CreateVettingRun(IReadOnlyList<string> suppliedEvidenceIds)
    {
        StartingRun starting = StartingRun.BeginVetting(
            Guid.NewGuid(),
            Guid.NewGuid(),
            WorkerRunId.New(),
            WorkerRole.Vetting,
            "image:tag",
            new RunModel(demand: null, string.Empty, string.Empty),
            foundryCommit: null);
        starting.RecordSuppliedEvidenceIds(suppliedEvidenceIds);
        return starting.Activate(ContainerId.From("container-vetting"), branchName: null, monitoredRepositoryId: null);
    }

    private static string ResultLine(string structuredOutput) =>
        new JsonObject
        {
            ["type"] = "result",
            ["subtype"] = "success",
            ["is_error"] = false,
            ["result"] = "Done",
            ["structured_output"] = JsonNode.Parse(structuredOutput),
        }.ToJsonString();

    private static string Rework(string evidence) =>
        $$$"""
        {"verdict": "rework", "reason": "Half holds.", "files": [], "friction": [],
         "reworked": {"title": "t", "summary": "s", "change": "c", "acceptanceCriteria": ["Given a, when b, then c"],
                      "target": "foundry", "evidence": {{{evidence}}}}}
        """;

    private static WorkerStatus Exited(int exitCode) =>
        new(IsRunning: false, ExitCode: exitCode, FinishedAt: DateTimeOffset.UtcNow);

    [Fact]
    public void Role_IsVetting()
    {
        // Assert
        _sut.Role.ShouldBe(WorkerRole.Vetting);
    }

    [Fact]
    public void WhenTheRunExitsWithAValidVerdict_CompletesWithIt()
    {
        // Act
        WorkerOutcome outcome = _sut.Resolve(
            CreateVettingRun([]),
            Exited(0),
            ResultLine("""{"verdict": "dismiss", "reason": "Already done.", "files": ["src/A.cs"], "friction": []}"""));

        // Assert
        outcome.ShouldBeOfType<WorkerOutcome.VettingCompleted>().Verdict.Verdict.ShouldBe(SuggestionVettingVerdicts.Dismiss);
    }

    [Fact]
    public void WhenAVerdictIsFollowedByAVerdictLessSuccessfulResult_ResolvesAsTheVerdict()
    {
        // Arrange
        string output = ResultLine("""{"verdict": "dismiss", "reason": "Already done.", "files": ["src/A.cs"], "friction": []}""") + "\n"
            + """{"type":"result","subtype":"success","is_error":false,"result":"Background task finished."}""";

        // Act
        WorkerOutcome outcome = _sut.Resolve(CreateVettingRun([]), Exited(0), output);

        // Assert
        outcome.ShouldBeOfType<WorkerOutcome.VettingCompleted>().Verdict.Verdict.ShouldBe(SuggestionVettingVerdicts.Dismiss);
    }

    [Fact]
    public void WhenAReworkCitesOnlySuppliedEvidence_CompletesWithIt()
    {
        // Act
        WorkerOutcome outcome = _sut.Resolve(CreateVettingRun(["e1", "e2"]), Exited(0), ResultLine(Rework("""["e2"]""")));

        // Assert
        outcome.ShouldBeOfType<WorkerOutcome.VettingCompleted>().Verdict.Reworked.ShouldNotBeNull().Evidence.ShouldBe(["e2"]);
    }

    [Fact]
    public void WhenAReworkCitesEvidenceTheRunWasNotSupplied_FailsAsAnInvalidVerdict()
    {
        // Act
        WorkerOutcome outcome = _sut.Resolve(CreateVettingRun(["e1"]), Exited(0), ResultLine(Rework("""["e1", "e9"]""")));

        // Assert
        WorkerOutcome.Failure failure = outcome.ShouldBeOfType<WorkerOutcome.Failure>();
        failure.FailureReason.ShouldBeOfType<FailureReason.VerdictInvalid>();
        failure.Verdict.ShouldNotBeNull().Status.ShouldBe(RunVerdictStatus.Invalid);
    }

    [Fact]
    public void WhenAReworkCarriesNoRewrittenSuggestion_FailsAsAnInvalidVerdict()
    {
        // Act
        WorkerOutcome outcome = _sut.Resolve(
            CreateVettingRun([]),
            Exited(0),
            ResultLine("""{"verdict": "rework", "reason": "Half holds.", "files": [], "friction": []}"""));

        // Assert
        outcome.ShouldBeOfType<WorkerOutcome.Failure>().FailureReason.ShouldBeOfType<FailureReason.VerdictInvalid>();
    }

    [Fact]
    public void WhenTheRunExitsNonZero_FailsWithoutReadingAVerdict()
    {
        // Act
        WorkerOutcome outcome = _sut.Resolve(CreateVettingRun([]), Exited(1), containerOutput: null);

        // Assert
        outcome.ShouldBeOfType<WorkerOutcome.Failure>().FailureReason.ShouldNotBeOfType<FailureReason.VerdictInvalid>();
    }

    [Fact]
    public void WhenTheRunExits255WithNoEntrypointEndLine_FailsAsHostInterrupted()
    {
        // Act
        WorkerOutcome outcome = _sut.Resolve(
            CreateVettingRun([]),
            Exited(255),
            """2026-11-01T10:00:01.000000001Z {"type":"system","subtype":"init"}""" + "\n");

        // Assert
        outcome.ShouldBeOfType<WorkerOutcome.Failure>().FailureReason.ShouldBe(new FailureReason.HostInterrupted());
    }
}
