using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Shared;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Domain.ValueObjects.PersonMergedPathsTests;

public sealed class Matches
{
    private static PersonMergedPaths Of(params string[] entries) => PersonMergedPaths.Create(entries).ValueOrThrow();

    [Theory]
    [InlineData("workers/roles/review.md")]
    [InlineData("workers/roles/nested/deeper/file.txt")]
    public void WhenAnEntryEndsInASlash_MatchesEveryFileBelowThatDirectory(string path)
    {
        // Act
        bool matches = Of("workers/roles/").Matches(path);

        // Assert
        matches.ShouldBeTrue();
    }

    [Theory]
    [InlineData("workers/roles")]
    [InlineData("workers/roles-old/review.md")]
    [InlineData("other/workers/roles/review.md")]
    public void WhenAnEntryEndsInASlash_DoesNotMatchPathsOutsideThatDirectory(string path)
    {
        // Act
        bool matches = Of("workers/roles/").Matches(path);

        // Assert
        matches.ShouldBeFalse();
    }

    [Fact]
    public void WhenAnEntryIsAFile_MatchesExactlyThatFile()
    {
        // Act
        bool matches = Of("workers/entrypoint.sh").Matches("workers/entrypoint.sh");

        // Assert
        matches.ShouldBeTrue();
    }

    [Theory]
    [InlineData("workers/entrypoint.sh.bak")]
    [InlineData("workers/entrypoint.sh/inner")]
    [InlineData("other/workers/entrypoint.sh")]
    public void WhenAnEntryIsAFile_DoesNotMatchOtherPaths(string path)
    {
        // Act
        bool matches = Of("workers/entrypoint.sh").Matches(path);

        // Assert
        matches.ShouldBeFalse();
    }

    [Theory]
    [InlineData("WORKERS/ROLES/review.md")]
    [InlineData("Workers/Entrypoint.SH")]
    public void ComparesWithoutRegardToCase(string path)
    {
        // Act
        bool matches = Of("workers/roles/", "workers/entrypoint.sh").Matches(path);

        // Assert
        matches.ShouldBeTrue();
    }

    [Fact]
    public void WhenTheListIsEmpty_MatchesNothing()
    {
        // Act
        bool matches = PersonMergedPaths.Empty.Matches("workers/entrypoint.sh");

        // Assert
        matches.ShouldBeFalse();
    }

    [Fact]
    public void AnyIn_WhenOnePathMatches_IsTrue()
    {
        // Act
        bool any = Of("LICENSE").AnyIn(["src/a.cs", "LICENSE"]);

        // Assert
        any.ShouldBeTrue();
    }

    [Fact]
    public void AnyIn_WhenNoPathMatches_IsFalse()
    {
        // Act
        bool any = Of("LICENSE").AnyIn(["src/a.cs", "README.md"]);

        // Assert
        any.ShouldBeFalse();
    }
}
