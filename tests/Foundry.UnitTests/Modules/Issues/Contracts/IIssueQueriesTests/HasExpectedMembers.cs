using System.Reflection;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Issues.Contracts.IIssueQueriesTests;

public sealed class HasExpectedMembers
{
    [Fact]
    public void WhenInspected_HasSixQueryMethods()
    {
        // Arrange
        Type type = typeof(IIssueQueries);

        // Act
        MethodInfo[] methods = type.GetMethods();

        // Assert
        methods.Length.ShouldBe(6);
    }

    [Fact]
    public void WhenInspected_HasGetIssueSummariesAsync()
    {
        // Arrange
        Type type = typeof(IIssueQueries);

        // Act
        MethodInfo? method = type.GetMethod("GetIssueSummariesAsync");

        // Assert
        method.ShouldNotBeNull();
    }

    [Fact]
    public void WhenInspected_HasGetIssueSummaryAsync()
    {
        // Arrange
        Type type = typeof(IIssueQueries);

        // Act
        MethodInfo? method = type.GetMethod("GetIssueSummaryAsync");

        // Assert
        method.ShouldNotBeNull();
    }

    [Fact]
    public void WhenInspected_HasGetIssueDetailAsync()
    {
        // Arrange
        Type type = typeof(IIssueQueries);

        // Act
        MethodInfo? method = type.GetMethod("GetIssueDetailAsync");

        // Assert
        method.ShouldNotBeNull();
    }
}
