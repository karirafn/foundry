using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Contracts.FailureCategoryTests;

public sealed class All
{
    [Fact]
    public void ListsEveryDeclaredTokenOnce()
    {
        // Arrange
        string[] declared =
        [
            .. typeof(FailureCategory)
                .GetFields()
                .Where(field => field.IsLiteral && field.Name.EndsWith("Token", StringComparison.Ordinal))
                .Select(field => (string)field.GetRawConstantValue()!),
        ];

        // Act
        IReadOnlyCollection<FailureCategory> all = FailureCategory.All;

        // Assert
        all.Select(category => category.Value).ShouldBe(declared, ignoreOrder: true);
    }
}
