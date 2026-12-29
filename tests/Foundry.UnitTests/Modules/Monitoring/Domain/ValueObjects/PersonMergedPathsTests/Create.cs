using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Domain.ValueObjects.PersonMergedPathsTests;

public sealed class Create
{
    private static PersonMergedPaths Valid(params string[] entries) =>
        PersonMergedPaths.Create(entries).ShouldBeOfType<Result<PersonMergedPaths>.Success>().Value;

    private static Error Refused(params string[] entries) =>
        PersonMergedPaths.Create(entries).ShouldBeOfType<Result<PersonMergedPaths>.Failure>().Error;

    [Fact]
    public void WhenEntriesAreGiven_KeepsThemInTheGivenOrder()
    {
        // Act
        PersonMergedPaths paths = Valid("workers/roles/", "LICENSE", "src/Merge/");

        // Assert
        paths.Entries.ShouldBe(["workers/roles/", "LICENSE", "src/Merge/"]);
    }

    [Fact]
    public void WhenEntriesHaveSurroundingWhitespace_StoresThemTrimmed()
    {
        // Act
        PersonMergedPaths paths = Valid("  workers/roles/ ", "\tLICENSE\r");

        // Assert
        paths.Entries.ShouldBe(["workers/roles/", "LICENSE"]);
    }

    [Fact]
    public void WhenEntriesAreBlank_DropsThem()
    {
        // Act
        PersonMergedPaths paths = Valid("", "   ", "LICENSE", "\t");

        // Assert
        paths.Entries.ShouldBe(["LICENSE"]);
    }

    [Fact]
    public void WhenEntriesDifferOnlyInCase_KeepsTheFirstInItsPosition()
    {
        // Act
        PersonMergedPaths paths = Valid("Workers/Roles/", "LICENSE", "workers/roles/");

        // Assert
        paths.Entries.ShouldBe(["Workers/Roles/", "LICENSE"]);
    }

    [Fact]
    public void WhenNoEntriesAreGiven_IsEmpty()
    {
        // Act
        PersonMergedPaths paths = Valid();

        // Assert
        paths.Entries.ShouldBeEmpty();
    }

    [Fact]
    public void WhenThereAreFiftyEntries_Accepts()
    {
        // Act
        PersonMergedPaths paths = Valid(Enumerable.Range(0, 50).Select(i => $"dir{i}/").ToArray());

        // Assert
        paths.Entries.Count.ShouldBe(50);
    }

    [Fact]
    public void WhenThereAreMoreThanFiftyEntries_RefusesWithTooMany()
    {
        // Act
        Error error = Refused(Enumerable.Range(0, 51).Select(i => $"dir{i}/").ToArray());

        // Assert
        error.Code.ShouldBe(MonitoredRepositoryErrors.PersonMergedPathsTooManyCode);
        error.Message.ShouldContain("51");
        error.Message.ShouldContain("50");
    }

    [Fact]
    public void WhenDuplicatesBringTheCountToFifty_Accepts()
    {
        // Arrange
        string[] entries = Enumerable.Range(0, 50).Select(i => $"dir{i}/").Append("DIR0/").ToArray();

        // Act
        PersonMergedPaths paths = Valid(entries);

        // Assert
        paths.Entries.Count.ShouldBe(50);
    }

    [Fact]
    public void WhenAnEntryIsThreeHundredCharacters_Accepts()
    {
        // Act
        PersonMergedPaths paths = Valid(new string('a', 300));

        // Assert
        paths.Entries.ShouldHaveSingleItem().Length.ShouldBe(300);
    }

    [Fact]
    public void WhenAnEntryIsLongerThanThreeHundredCharacters_RefusesNamingTheEntry()
    {
        // Arrange
        string entry = new('a', 301);

        // Act
        Error error = Refused("LICENSE", entry);

        // Assert
        error.Code.ShouldBe(MonitoredRepositoryErrors.PersonMergedPathTooLongCode);
        error.Message.ShouldContain(entry);
        error.Message.ShouldContain("300");
    }

    [Fact]
    public void WhenAnEntryStartsWithASlash_RefusesNamingTheEntry()
    {
        // Act
        Error error = Refused("/workers/roles/");

        // Assert
        error.Code.ShouldBe(MonitoredRepositoryErrors.PersonMergedPathAbsoluteCode);
        error.Message.ShouldContain("'/workers/roles/'");
    }

    [Theory]
    [InlineData("workers\\roles\\")]
    [InlineData("workers/*.sh")]
    [InlineData("workers/role?/")]
    public void WhenAnEntryContainsAnInvalidCharacter_RefusesNamingTheEntry(string entry)
    {
        // Act
        Error error = Refused(entry);

        // Assert
        error.Code.ShouldBe(MonitoredRepositoryErrors.PersonMergedPathInvalidCharacterCode);
        error.Message.ShouldContain($"'{entry}'");
    }

    [Theory]
    [InlineData(".")]
    [InlineData("..")]
    [InlineData("./workers/")]
    [InlineData("workers/../src/")]
    [InlineData("workers/.")]
    [InlineData("workers/./roles/")]
    public void WhenAnEntryHasADotSegment_RefusesNamingTheEntry(string entry)
    {
        // Act
        Error error = Refused(entry);

        // Assert
        error.Code.ShouldBe(MonitoredRepositoryErrors.PersonMergedPathRelativeSegmentCode);
        error.Message.ShouldContain($"'{entry}'");
    }

    [Theory]
    [InlineData(".github/CODEOWNERS")]
    [InlineData("workers/.config/")]
    [InlineData("docs/v1..2.md")]
    public void WhenAnEntryHasADotOnlyInsideASegment_Accepts(string entry)
    {
        // Act
        PersonMergedPaths paths = Valid(entry);

        // Assert
        paths.Entries.ShouldBe([entry]);
    }

    [Fact]
    public void WhenAnEntryIsInvalidAfterTrimming_NamesTheTrimmedEntry()
    {
        // Act
        Error error = Refused("  /LICENSE  ");

        // Assert
        error.Message.ShouldContain("'/LICENSE'");
    }
}
