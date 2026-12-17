using Foundry.Modules.Workers.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Contracts.RevertedFileRestoreFileTests;

public sealed class Create
{
    private const string Blob = "5555555555555555555555555555555555555555";
    private static readonly string Sha256 = new('a', 64);

    [Theory]
    [InlineData("100644", null)]
    [InlineData("100755", "7777777777777777777777777777777777777777")]
    public void AFileOfARegularOrExecutableMode_KeepsItsIdentity(string mode, string? restored)
    {
        RevertedFileRestoreFile file = new("fonts/a b.woff2", Blob, Sha256, mode, restored);

        file.ShouldSatisfyAllConditions(
            () => file.Path.ShouldBe("fonts/a b.woff2"),
            () => file.BlobId.ShouldBe(Blob),
            () => file.Sha256.ShouldBe(Sha256),
            () => file.Mode.ShouldBe(mode),
            () => file.RestoredBlobId.ShouldBe(restored));
    }

    [Theory]
    [InlineData("", Blob, "100644", null)]
    [InlineData("a\tb", Blob, "100644", null)]
    [InlineData("a\nb", Blob, "100644", null)]
    [InlineData("a", "abc", "100644", null)]
    [InlineData("a", Blob, "120000", null)]
    [InlineData("a", Blob, "100644", "none")]
    public void AFileThePublisherCouldNotReadOrRestore_IsRejected(string path, string blob, string mode, string? restored)
    {
        Should.Throw<ArgumentException>(() => new RevertedFileRestoreFile(path, blob, Sha256, mode, restored));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void AFileWhoseSha256IsNot64LowercaseHexDigits_IsRejected(string sha256)
    {
        Should.Throw<ArgumentException>(() => new RevertedFileRestoreFile("a", Blob, sha256, "100644", null));
    }
}
