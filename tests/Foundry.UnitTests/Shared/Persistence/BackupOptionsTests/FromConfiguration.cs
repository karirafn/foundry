using Foundry.WebApi.Persistence;

using Microsoft.Extensions.Configuration;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Persistence.BackupOptionsTests;

public sealed class FromConfiguration
{
    [Fact]
    public void WhenNothingIsConfigured_HasNoDirectoryAndDoesNotSkip()
    {
        // Act
        BackupOptions options = BackupOptions.FromConfiguration(Configuration());

        // Assert
        options.Directory.ShouldBeNull();
        options.SkipBeforeMigration.ShouldBeFalse();
        options.AllowSameDisk.ShouldBeFalse();
    }

    [Fact]
    public void WhenTheDirectoryIsFullyQualified_KeepsIt()
    {
        // Arrange
        string directory = Path.Combine(Path.GetTempPath(), "foundry-backups");

        // Act
        BackupOptions options = BackupOptions.FromConfiguration(Configuration(("Backup:Directory", directory)));

        // Assert
        options.Directory.ShouldBe(directory);
    }

    [Theory]
    [InlineData("backups")]
    [InlineData("data/backups")]
    public void WhenTheDirectoryIsNotFullyQualified_ThrowsNamingTheKeyAndTheValue(string value)
    {
        // Act
        InvalidOperationException thrown = Should.Throw<InvalidOperationException>(
            () => BackupOptions.FromConfiguration(Configuration(("Backup:Directory", value))));

        // Assert
        thrown.Message.ShouldBe($"Backup:Directory must be a fully qualified path, but is '{value}'.");
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData("false", false)]
    public void WhenSkipBeforeMigrationIsABoolean_ReadsIt(string value, bool expected)
    {
        // Act
        BackupOptions options = BackupOptions.FromConfiguration(Configuration(("Backup:SkipBeforeMigration", value)));

        // Assert
        options.SkipBeforeMigration.ShouldBe(expected);
    }

    [Fact]
    public void WhenSkipBeforeMigrationIsNotABoolean_ThrowsNamingTheKeyAndTheValue()
    {
        // Act
        InvalidOperationException thrown = Should.Throw<InvalidOperationException>(
            () => BackupOptions.FromConfiguration(Configuration(("Backup:SkipBeforeMigration", "yes"))));

        // Assert
        thrown.Message.ShouldBe("Backup:SkipBeforeMigration must be 'true' or 'false', but is 'yes'.");
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("True", true)]
    [InlineData("false", false)]
    public void WhenAllowSameDiskIsABoolean_ReadsIt(string value, bool expected)
    {
        // Act
        BackupOptions options = BackupOptions.FromConfiguration(Configuration(("Backup:AllowSameDisk", value)));

        // Assert
        options.AllowSameDisk.ShouldBe(expected);
    }

    [Fact]
    public void WhenAllowSameDiskIsNotABoolean_ThrowsNamingTheKeyAndTheValue()
    {
        // Act
        InvalidOperationException thrown = Should.Throw<InvalidOperationException>(
            () => BackupOptions.FromConfiguration(Configuration(("Backup:AllowSameDisk", "yes"))));

        // Assert
        thrown.Message.ShouldBe("Backup:AllowSameDisk must be 'true' or 'false', but is 'yes'.");
    }

    private static IConfiguration Configuration(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(value => new KeyValuePair<string, string?>(value.Key, value.Value)))
            .Build();
}
