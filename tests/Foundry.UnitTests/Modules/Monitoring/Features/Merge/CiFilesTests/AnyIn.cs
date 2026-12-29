using Foundry.Modules.Monitoring.Features.Merge;
using Foundry.Modules.Monitoring.Features.Providers.Merge;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Merge.CiFilesTests;

public sealed class AnyIn
{
    private const string Head = "1111111111111111111111111111111111111111";

    [Fact]
    public void WhenOnePathIsACiFile_IsTrue() =>
        CiFiles.AnyIn(new ChangedPaths(Head, ["src/a.cs", ".github/workflows/ci.yml"], IsComplete: true)).ShouldBeTrue();

    [Fact]
    public void WhenNoPathIsACiFile_IsFalse() =>
        CiFiles.AnyIn(new ChangedPaths(Head, ["src/a.cs", "README.md"], IsComplete: true)).ShouldBeFalse();
}
