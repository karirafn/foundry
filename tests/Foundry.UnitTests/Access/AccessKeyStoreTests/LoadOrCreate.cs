using Foundry.WebApi.Access;

using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Access.AccessKeyStoreTests;

public sealed class LoadOrCreate : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("foundry-access-key-");

    private string KeyPath => Path.Combine(_root.FullName, "data", "access-key");

    public void Dispose()
    {
        _root.Delete(recursive: true);
    }

    [Fact]
    public void FileUnder_IsDataAccessKeyBelowTheContentRoot()
    {
        // Act
        FileInfo file = AccessKeyStore.FileUnder(_root.FullName);

        // Assert
        file.FullName.ShouldBe(KeyPath);
    }

    [Fact]
    public void WhenNoFileExists_WritesTheGeneratedKeyToTheFile()
    {
        // Arrange
        AccessKeyStore store = Store();

        // Act
        AccessKey key = store.LoadOrCreate();

        // Assert
        File.ReadAllText(KeyPath).ShouldBe(key.Value);
        key.Value.Length.ShouldBe(43);
    }

    [Fact]
    public void WhenNoFileExists_CreatesTheFileReadableOnlyByItsOwner()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Skip("File modes exist only on Linux and macOS.");
            return;
        }

        // Act
        Store().LoadOrCreate();

        // Assert
        File.GetUnixFileMode(KeyPath).ShouldBe(UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    [Fact]
    public void WhenNoFileExists_LeavesNoOtherFileBehind()
    {
        // Act
        Store().LoadOrCreate();

        // Assert
        Directory.GetFiles(Path.GetDirectoryName(KeyPath)!).ShouldBe([KeyPath]);
    }

    [Fact]
    public void WhenTheFileExists_UsesItsTrimmedValueUnchanged()
    {
        // Arrange
        const string Stored = "an-operator-provided-key-of-40-characters";
        WriteKeyFile($"\n  {Stored}  \r\n");

        // Act
        AccessKey key = Store().LoadOrCreate();

        // Assert
        key.Value.ShouldBe(Stored);
        File.ReadAllText(KeyPath).ShouldBe($"\n  {Stored}  \r\n");
    }

    [Fact]
    public void WhenCalledTwice_ReturnsTheSameKey()
    {
        // Arrange
        AccessKey first = Store().LoadOrCreate();

        // Act
        AccessKey second = Store().LoadOrCreate();

        // Assert
        second.Value.ShouldBe(first.Value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \n")]
    [InlineData("0123456789abcdefghijklmnopqrstu")]
    public void WhenTheFileIsEmptyOrTooShort_FailsNamingTheFile(string content)
    {
        // Arrange
        WriteKeyFile(content);

        // Act
        InvalidOperationException failure = Should.Throw<InvalidOperationException>(() => Store().LoadOrCreate());

        // Assert
        failure.Message.ShouldContain(KeyPath);
    }

    [Fact]
    public void WhenTheFileIsUnreadable_FailsNamingTheFile()
    {
        // Arrange
        Directory.CreateDirectory(KeyPath);

        // Act
        InvalidOperationException failure = Should.Throw<InvalidOperationException>(() => Store().LoadOrCreate());

        // Assert
        failure.Message.ShouldContain(KeyPath);
    }

    private AccessKeyStore Store() => new(new FileInfo(KeyPath), NullLogger<AccessKeyStore>.Instance);

    private void WriteKeyFile(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(KeyPath)!);
        File.WriteAllText(KeyPath, content);
    }
}
