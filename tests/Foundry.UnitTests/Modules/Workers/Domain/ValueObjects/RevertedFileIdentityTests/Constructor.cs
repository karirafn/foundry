using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.RevertedFileIdentityTests;

public sealed class Constructor
{
    private const string Blob = "1111111111111111111111111111111111111111";
    private const string Restored = "2222222222222222222222222222222222222222";
    private const string Sha256 = "3333333333333333333333333333333333333333333333333333333333333333";
    private static readonly CommitSha Commit = CommitSha.From("4444444444444444444444444444444444444444");

    [Fact]
    public void WhenEveryFieldIsWellFormed_KeepsThem()
    {
        // Act
        RevertedFileIdentity identity = new(Blob, Sha256, "100755", Restored, Commit);

        // Assert
        identity.ShouldSatisfyAllConditions(
            () => identity.BlobId.ShouldBe(Blob),
            () => identity.Sha256.ShouldBe(Sha256),
            () => identity.Mode.ShouldBe("100755"),
            () => identity.RestoredBlobId.ShouldBe(Restored),
            () => identity.Commit.ShouldBe(Commit));
    }

    [Fact]
    public void WhenThePathDidNotExistBeforeTheRun_HasNoRestoredBlob()
    {
        // Act
        RevertedFileIdentity identity = new(Blob, Sha256, "100644", restoredBlobId: null, Commit);

        // Assert
        identity.RestoredBlobId.ShouldBeNull();
    }

    [Fact]
    public void WhenObjectNamesAreSha256_KeepsThem()
    {
        // Arrange
        string blob = new('a', 64);

        // Act
        RevertedFileIdentity identity = new(blob, Sha256, "100644", blob, Commit);

        // Assert
        identity.BlobId.ShouldBe(blob);
    }

    [Theory]
    [InlineData("")]
    [InlineData("111111")]
    [InlineData("ABCDEF1111111111111111111111111111111111")]
    [InlineData("1111111111111111111111111111111111111111 ")]
    public void WhenTheBlobIdIsNotAnObjectName_Throws(string blobId)
    {
        // Act / Assert
        Should.Throw<ArgumentException>(() => new RevertedFileIdentity(blobId, Sha256, "100644", Restored, Commit));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("222")]
    public void WhenTheRestoredBlobIdIsNotAnObjectName_Throws(string restoredBlobId)
    {
        // Act / Assert
        Should.Throw<ArgumentException>(() => new RevertedFileIdentity(Blob, Sha256, "100644", restoredBlobId, Commit));
    }

    [Theory]
    [InlineData("")]
    [InlineData("3333333333333333333333333333333333333333")]
    [InlineData("333333333333333333333333333333333333333333333333333333333333333G")]
    [InlineData("33333333333333333333333333333333333333333333333333333333333333333")]
    public void WhenTheSha256IsNot64LowercaseHexDigits_Throws(string sha256)
    {
        // Act / Assert
        Should.Throw<ArgumentException>(() => new RevertedFileIdentity(Blob, sha256, "100644", Restored, Commit));
    }

    [Theory]
    [InlineData("")]
    [InlineData("100648")]
    [InlineData("rw-r--r--")]
    [InlineData("1006440")]
    public void WhenTheModeIsNotSixOctalDigits_Throws(string mode)
    {
        // Act / Assert
        Should.Throw<ArgumentException>(() => new RevertedFileIdentity(Blob, Sha256, mode, Restored, Commit));
    }
}
