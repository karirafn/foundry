using Foundry.Modules.Credentials.Features.Usage;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.Outcome;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Features.Outcome.ContainerOutputParserTests;

public sealed class ParseLanguageRules
{
    private readonly IContainerOutputParser _sut = new ContainerOutputParser(NullLogger<ContainerOutputParser>.Instance, new PlanUsageWindowReader(), TimeProvider.System);

    [Fact]
    public void WhenTheLineFollowsTheResultEvent_ReadsItFromTheFullLog()
    {
        // Arrange — the entrypoint prints the line on stderr after claude exits, so it follows the result event.
        string log = "2026-12-03T10:00:00.000000000Z Worker role: implement\n"
            + """2026-12-03T10:00:02.000000000Z {"type":"result","subtype":"success","is_error":false}""" + "\n"
            + "2026-12-03T10:00:03.000000000Z FOUNDRY_LANGUAGE_RULES loaded=csharp-unions skills= failed=\n";

        // Act
        LanguageLoads? loads = _sut.ParseLanguageRules(log);

        // Assert
        loads.ShouldNotBeNull();
        loads.Loaded.ShouldBe(["csharp-unions"]);
        loads.Skills.ShouldBeEmpty();
        loads.Failed.ShouldBeEmpty();
    }
}
