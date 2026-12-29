using Foundry.WebApi.Persistence;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Shared.Persistence.VolumeResolverTests;

public sealed class Compare
{
    [Fact]
    public void WhenOnlyTheRootIsMounted_BothPathsAreOnTheSameVolume()
    {
        // Arrange
        VolumeResolver resolver = Unix("/");

        // Act
        VolumeComparison result = resolver.Compare("/srv/foundry/data/foundry.db", "/srv/foundry/data/backups");

        // Assert
        result.ShouldBe(VolumeComparison.Same);
    }

    [Fact]
    public void WhenTheBackupDirectoryIsUnderALongerMountPoint_ThePathsAreOnDifferentVolumes()
    {
        // Arrange
        VolumeResolver resolver = Unix("/", "/mnt/backup");

        // Act
        VolumeComparison result = resolver.Compare("/srv/foundry/data/foundry.db", "/mnt/backup/foundry");

        // Assert
        result.ShouldBe(VolumeComparison.Different);
    }

    [Fact]
    public void WhenTheBackupDirectoryIsTheMountPointItself_ThePathsAreOnDifferentVolumes()
    {
        // Arrange
        VolumeResolver resolver = Unix("/", "/mnt/backup/");

        // Act
        VolumeComparison result = resolver.Compare("/srv/foundry/data/foundry.db", "/mnt/backup");

        // Assert
        result.ShouldBe(VolumeComparison.Different);
    }

    [Fact]
    public void WhenAMountPointSharesOnlyAPrefixOfASegment_ItDoesNotContainThePath()
    {
        // Arrange
        VolumeResolver resolver = Unix("/", "/mnt/back");

        // Act
        VolumeComparison result = resolver.Compare("/srv/foundry/data/foundry.db", "/mnt/backup/foundry");

        // Assert
        result.ShouldBe(VolumeComparison.Same);
    }

    [Fact]
    public void WhenTheDatabaseIsUnderTheLongestMountPoint_ItIsCompared()
    {
        // Arrange
        VolumeResolver resolver = Unix("/", "/srv", "/srv/foundry");

        // Act
        VolumeComparison result = resolver.Compare("/srv/foundry/data/foundry.db", "/srv/backups");

        // Assert
        result.ShouldBe(VolumeComparison.Different);
    }

    [Fact]
    public void WhenNoMountPointContainsAPath_TheVolumeIsUndetermined()
    {
        // Arrange
        VolumeResolver resolver = Unix("/srv");

        // Act
        VolumeComparison result = resolver.Compare("/srv/foundry/data/foundry.db", "/mnt/backup");

        // Assert
        result.ShouldBe(VolumeComparison.Undetermined);
    }

    [Theory]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public void WhenTheMountPointsCannotBeRead_TheVolumeIsUndetermined(Type exceptionType)
    {
        // Arrange
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Mount points decide the volume only on Linux and macOS.");
        VolumeResolver resolver = new(() => throw (Exception)Activator.CreateInstance(exceptionType)!);

        // Act
        VolumeComparison result = resolver.Compare("/srv/foundry/data/foundry.db", "/srv/foundry/data/backups");

        // Assert
        result.ShouldBe(VolumeComparison.Undetermined);
    }

    private static VolumeResolver Unix(params string[] mountPoints)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Mount points decide the volume only on Linux and macOS.");
        return new VolumeResolver(() => mountPoints);
    }
}
