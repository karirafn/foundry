using Foundry.Modules.Improvement.Domain.Audits;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Improvement.Domain.AuditFrictionTests;

public sealed class Create
{
    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void WithABlankCategory_Throws(string category) =>
        Should.Throw<ArgumentException>(() => new AuditFriction(category, "Slow clone"));

    [Fact]
    public void WithAnEmptyNote_Throws() =>
        Should.Throw<ArgumentException>(() => new AuditFriction("environment", ""));

    [Fact]
    public void WithAWhitespaceNote_KeepsIt()
    {
        // Act
        AuditFriction friction = new("environment", "  ");

        // Assert
        friction.Note.ShouldBe("  ");
    }

    [Fact]
    public void WithACategoryAndANote_KeepsBoth()
    {
        // Act
        AuditFriction friction = new("environment", "Slow clone");

        // Assert
        friction.ShouldSatisfyAllConditions(
            () => friction.Category.ShouldBe("environment"),
            () => friction.Note.ShouldBe("Slow clone"));
    }
}
