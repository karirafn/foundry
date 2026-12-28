using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Workers.Features.Outcome;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.ContainerOutputParserTests;

public sealed class ParseClaudeSignaled
{
    private readonly IContainerOutputParser _sut = new ContainerOutputParser(NullLogger<ContainerOutputParser>.Instance, new PlanUsageWindowReader(), TimeProvider.System);

    [Fact]
    public void WhenTheLogEndsWithTheMarker_ReadsIt()
    {
        // Arrange — the entrypoint prints the marker on stderr after claude dies of a signal
        string log = """2026-12-03T10:00:01.000000000Z {"type":"system","subtype":"init","model":"claude-opus-5-5"}""" + "\n"
            + "2026-12-03T10:00:03.000000000Z FOUNDRY_CLAUDE_SIGNALED signal=15 status=143 pids_current=3 pids_peak=40 "
            + "pids_max=4096 pids_refused=0 mem_current=1 mem_peak=2 mem_max=max oom_kill=0\n";

        // Act
        ClaudeSignaled? marker = _sut.ParseClaudeSignaled(log);

        // Assert
        marker.ShouldBe(new ClaudeSignaled(15, 0));
    }
}
