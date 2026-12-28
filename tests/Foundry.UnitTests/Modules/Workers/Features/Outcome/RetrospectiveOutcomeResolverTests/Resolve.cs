using System.Text.Json.Nodes;

using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.Entities.States;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Orchestration;
using Foundry.Modules.Workers.Features.Outcome;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.RetrospectiveOutcomeResolverTests;

public sealed class Resolve
{
    private const string ValidVerdict =
        """{"summary": "Quiet week.", "friction": [], "suggestions": [], "sightings": [], "withdrawals": [], "reverts": []}""";

    private readonly RetrospectiveOutcomeResolver _sut =
        new(new ContainerOutputParser(NullLogger<ContainerOutputParser>.Instance, new PlanUsageWindowReader(), TimeProvider.System));

    private static ActiveRun CreateRetrospectiveRun()
    {
        StartingRun starting = StartingRun.BeginWithoutIssue(
            Guid.NewGuid(),
            WorkerRunId.New(),
            WorkerRole.Retrospective,
            "image:tag",
            new RunModel(demand: null, string.Empty, string.Empty),
            foundryCommit: null);
        return starting.Activate(ContainerId.From("container-retrospective"), branchName: null, monitoredRepositoryId: null);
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

    private static WorkerStatus Exited(int exitCode) =>
        new(IsRunning: false, ExitCode: exitCode, FinishedAt: DateTimeOffset.UtcNow);

    [Fact]
    public void WhenAVerdictIsFollowedByAVerdictLessSuccessfulResult_ResolvesAsTheVerdict()
    {
        // Arrange
        string output = ResultLine(ValidVerdict) + "\n"
            + """{"type":"result","subtype":"success","is_error":false,"result":"Background task finished."}""";

        // Act
        WorkerOutcome outcome = _sut.Resolve(CreateRetrospectiveRun(), Exited(0), output);

        // Assert
        outcome.ShouldBeOfType<WorkerOutcome.RetrospectiveCompleted>().Verdict.Summary.ShouldBe("Quiet week.");
    }
}
