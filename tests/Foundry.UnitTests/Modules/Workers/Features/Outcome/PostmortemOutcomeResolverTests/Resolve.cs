using System.Text.Json.Nodes;

using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Outcome;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.PostmortemOutcomeResolverTests;

public sealed class Resolve
{
    private const string ValidVerdict =
        """{"diagnosis": {"category": "unclear_spec", "summary": "The issue named the wrong file.", "evidence": ["i1"]}, "friction": []}""";

    private readonly PostmortemOutcomeResolver _sut =
        new(new ContainerOutputParser(NullLogger<ContainerOutputParser>.Instance, new PlanUsageWindowReader(), TimeProvider.System));

    internal static ActiveRun CreatePostmortemRun()
    {
        FinishedIssueDispatch finished = new(
            IssueId.New(),
            7,
            "Title",
            "owner/repo",
            new Uri("https://example.test/owner/repo.git"),
            MonitoredRepositoryId.New(),
            new WorkerProvider.GitHub(),
            "https://example.test/api/issues/7",
            [],
            [],
            false);
        StartingRun starting = StartingRun.BeginForFinishedIssue(
            finished,
            WorkerRunId.New(),
            WorkerRole.Postmortem,
            "image:tag",
            new RunModel(demand: null, string.Empty, string.Empty),
            foundryCommit: null);
        return starting.Activate(ContainerId.From("container-postmortem"), branchName: null, finished.MonitoredRepositoryId);
    }

    private static string ResultLine(string? structuredOutput)
    {
        JsonObject line = new()
        {
            ["type"] = "result",
            ["subtype"] = "success",
            ["is_error"] = false,
            ["result"] = "Done",
        };

        if (structuredOutput is not null)
        {
            line["structured_output"] = JsonNode.Parse(structuredOutput);
        }

        return line.ToJsonString();
    }

    private static WorkerStatus Exited(int exitCode) =>
        new(IsRunning: false, ExitCode: exitCode, FinishedAt: DateTimeOffset.UtcNow);

    [Fact]
    public void Role_IsPostmortem()
    {
        // Assert
        _sut.Role.ShouldBe(WorkerRole.Postmortem);
    }

    [Fact]
    public void WhenTheRunExitsZeroWithAValidVerdict_ReturnsPostmortemCompletedWithTheDiagnosis()
    {
        // Act
        WorkerOutcome outcome = _sut.Resolve(CreatePostmortemRun(), Exited(0), ResultLine(ValidVerdict));

        // Assert
        WorkerOutcome.PostmortemCompleted completed = outcome.ShouldBeOfType<WorkerOutcome.PostmortemCompleted>();
        completed.Verdict.Diagnosis.Category.ShouldBe("unclear_spec");
        completed.Verdict.Diagnosis.Evidence.ShouldBe(["i1"]);
    }

    [Fact]
    public void WhenAVerdictIsFollowedByAVerdictLessSuccessfulResult_ResolvesAsTheVerdict()
    {
        // Arrange
        string output = ResultLine(ValidVerdict) + "\n"
            + """{"type":"result","subtype":"success","is_error":false,"result":"Background task finished."}""";

        // Act
        WorkerOutcome outcome = _sut.Resolve(CreatePostmortemRun(), Exited(0), output);

        // Assert
        outcome.ShouldBeOfType<WorkerOutcome.PostmortemCompleted>().Verdict.Diagnosis.Category.ShouldBe("unclear_spec");
    }

    [Fact]
    public void WhenTheRunHasNoVerdict_FailsAsAMissingVerdict()
    {
        // Act
        WorkerOutcome outcome = _sut.Resolve(CreatePostmortemRun(), Exited(0), ResultLine(structuredOutput: null));

        // Assert
        outcome.ShouldBeOfType<WorkerOutcome.Failure>().FailureReason
            .ShouldBe(new FailureReason.VerdictInvalid(FailureReason.VerdictInvalid.MissingDetail));
    }

    [Fact]
    public void WhenTheVerdictBreaksTheSchema_FailsAsAnInvalidVerdict()
    {
        // Act
        WorkerOutcome outcome = _sut.Resolve(
            CreatePostmortemRun(),
            Exited(0),
            ResultLine("""{"diagnosis": {"category": "bad", "summary": "s", "evidence": ["i1"]}, "friction": []}"""));

        // Assert
        outcome.ShouldBeOfType<WorkerOutcome.Failure>().FailureReason
            .ShouldBe(new FailureReason.VerdictInvalid(FailureReason.VerdictInvalid.InvalidDetail));
    }

    [Fact]
    public void WhenTheRunExitsNonZero_FailsWithoutReadingTheVerdict()
    {
        // Act
        WorkerOutcome outcome = _sut.Resolve(CreatePostmortemRun(), Exited(1), ResultLine(ValidVerdict));

        // Assert
        outcome.ShouldBeOfType<WorkerOutcome.Failure>().FailureReason.ShouldNotBeOfType<FailureReason.VerdictInvalid>();
    }
}
