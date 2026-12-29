using Foundry.WebApi.Persistence;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Persistence.SqliteDataDirectoryTests;

public sealed class ResolveDatabaseFile
{
    [Fact]
    public void WhenTheDataSourceIsAFile_ReturnsItsFullPath()
    {
        // Act
        string? file = SqliteDataDirectory.ResolveDatabaseFile("Data Source=data/foundry.db");

        // Assert
        file.ShouldBe(Path.GetFullPath("data/foundry.db"));
    }

    [Theory]
    [InlineData("Data Source=:memory:")]
    [InlineData("Data Source=foundry;Mode=Memory;Cache=Shared")]
    [InlineData("Data Source=file:foundry.db?mode=memory")]
    [InlineData("")]
    public void WhenNoFileApplies_ReturnsNull(string connectionString)
    {
        // Act
        string? file = SqliteDataDirectory.ResolveDatabaseFile(connectionString);

        // Assert
        file.ShouldBeNull();
    }
}
