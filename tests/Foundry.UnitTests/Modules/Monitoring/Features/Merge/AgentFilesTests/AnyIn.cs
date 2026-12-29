using Foundry.Modules.Monitoring.Features.Merge;
using Foundry.Modules.Monitoring.Features.Providers.Merge;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Merge.AgentFilesTests;

public sealed class AnyIn
{
    private const string Head = "1111111111111111111111111111111111111111";

    [Fact]
    public void WhenOnePathIsAnAgentFile_IsTrue() =>
        AgentFiles.AnyIn(new ChangedPaths(Head, ["src/a.cs", "CLAUDE.md"], IsComplete: true)).ShouldBeTrue();

    [Fact]
    public void WhenNoPathIsAnAgentFile_IsFalse() =>
        AgentFiles.AnyIn(new ChangedPaths(Head, ["src/a.cs", "README.md"], IsComplete: true)).ShouldBeFalse();
}
