using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.ToolErrorCountsTests;

public sealed class Create
{
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void ACountBelowOne_IsRejected(int count)
    {
        // Act
        Action act = () => ToolErrorCounts.Create(
            new Dictionary<string, int> { ["Bash"] = count },
            new Dictionary<string, int>(),
            new Dictionary<string, int>());

        // Assert
        act.ShouldThrow<ArgumentException>().ParamName.ShouldBe("failedToolCalls");
    }

    [Fact]
    public void AnEmptyName_IsRejected()
    {
        // Act
        Action act = () => ToolErrorCounts.Create(
            new Dictionary<string, int>(),
            new Dictionary<string, int> { [""] = 1 },
            new Dictionary<string, int>());

        // Assert
        act.ShouldThrow<ArgumentException>().ParamName.ShouldBe("missingBinaries");
    }

    [Fact]
    public void CountsFilledInADifferentOrder_AreEqual()
    {
        // Arrange
        ToolErrorCounts first = ToolErrorCounts.Create(
            new Dictionary<string, int> { ["Bash"] = 2, ["Read"] = 1 },
            new Dictionary<string, int>(),
            new Dictionary<string, int>());
        ToolErrorCounts second = ToolErrorCounts.Create(
            new Dictionary<string, int> { ["Read"] = 1, ["Bash"] = 2 },
            new Dictionary<string, int>(),
            new Dictionary<string, int>());

        // Act
        bool equal = first.Equals(second) && first.GetHashCode() == second.GetHashCode();

        // Assert
        equal.ShouldBeTrue();
    }

    [Fact]
    public void DifferentCounts_AreNotEqual()
    {
        // Arrange
        ToolErrorCounts first = ToolErrorCounts.Create(
            new Dictionary<string, int> { ["Bash"] = 2 },
            new Dictionary<string, int>(),
            new Dictionary<string, int>());
        ToolErrorCounts second = ToolErrorCounts.Create(
            new Dictionary<string, int> { ["Bash"] = 3 },
            new Dictionary<string, int>(),
            new Dictionary<string, int>());

        // Act
        bool equal = first.Equals(second);

        // Assert
        equal.ShouldBeFalse();
    }

    [Fact]
    public void AnEmptyStructuredOutputPath_IsRejected()
    {
        // Act
        Action act = () => ToolErrorCounts.Create(
            new Dictionary<string, int>(),
            new Dictionary<string, int>(),
            new Dictionary<string, int> { [""] = 1 });

        // Assert
        act.ShouldThrow<ArgumentException>().ParamName.ShouldBe("structuredOutputViolations");
    }

    [Fact]
    public void DifferentStructuredOutputViolations_AreNotEqual()
    {
        // Arrange
        Dictionary<string, int> failed = new() { ["StructuredOutput"] = 1 };
        ToolErrorCounts first = ToolErrorCounts.Create(failed, new Dictionary<string, int>(), new Dictionary<string, int> { ["/pullRequest/summary"] = 1 });
        ToolErrorCounts second = ToolErrorCounts.Create(failed, new Dictionary<string, int>(), new Dictionary<string, int> { ["/outcome"] = 1 });

        // Act
        bool equal = first.Equals(second);

        // Assert
        equal.ShouldBeFalse();
    }
}
