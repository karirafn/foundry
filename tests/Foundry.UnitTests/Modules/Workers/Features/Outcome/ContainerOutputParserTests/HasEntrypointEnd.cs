using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Workers.Features.Outcome;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.ContainerOutputParserTests;

public sealed class HasEntrypointEnd
{
    private readonly IContainerOutputParser _sut = new ContainerOutputParser(NullLogger<ContainerOutputParser>.Instance, new PlanUsageWindowReader(), TimeProvider.System);

    [Fact]
    public void WhenTheLogEndsWithTheEndLine_IsTrue()
    {
        // Arrange — the entrypoint's EXIT trap writes the line on stderr as its last output
        string log = """2026-12-03T10:00:01.000000000Z {"type":"system","subtype":"init","model":"claude-opus-5-5"}""" + "\n"
            + "2026-12-03T10:00:03.000000000Z FOUNDRY_ENTRYPOINT_END status=255\n";

        // Act / Assert
        _sut.HasEntrypointEnd(log).ShouldBeTrue();
    }

    [Fact]
    public void WhenTheLogHasNoEndLine_IsFalse()
    {
        // Arrange
        string log = """2026-12-03T10:00:01.000000000Z {"type":"system","subtype":"init","model":"claude-opus-5-5"}""" + "\n";

        // Act / Assert
        _sut.HasEntrypointEnd(log).ShouldBeFalse();
    }
}
