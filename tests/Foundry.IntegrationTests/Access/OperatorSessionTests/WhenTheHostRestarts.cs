using Microsoft.AspNetCore.Authentication;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Access.OperatorSessionTests;

public sealed class WhenTheHostRestarts : IDisposable
{
    private readonly DirectoryInfo _dataProtectionKeys = Directory.CreateTempSubdirectory("foundry-dp-keys-");
    private readonly DirectoryInfo _accessKey = Directory.CreateTempSubdirectory("foundry-access-key-");

    public void Dispose()
    {
        _dataProtectionKeys.Delete(recursive: true);
        _accessKey.Delete(recursive: true);
    }

    [Fact]
    public async Task WithTheSameKeyFile_TheCookieStaysValid()
    {
        // Arrange
        string cookie = await SignInOnFirstHostAsync();
        await using FoundryWebAppFactory restarted = Host(_accessKey);

        // Act
        AuthenticateResult result = await OperatorSessionRequests.AuthenticateAsync(restarted, cookie);

        // Assert
        result.Succeeded.ShouldBeTrue();
    }

    [Fact]
    public async Task WithAReplacedKeyFile_TheCookieIsRejected()
    {
        // Arrange
        string cookie = await SignInOnFirstHostAsync();
        await File.WriteAllTextAsync(
            Path.Combine(_accessKey.FullName, "access-key"),
            "a-replacement-key-the-operator-wrote-themselves",
            TestContext.Current.CancellationToken);
        await using FoundryWebAppFactory restarted = Host(_accessKey);

        // Act
        AuthenticateResult result = await OperatorSessionRequests.AuthenticateAsync(restarted, cookie);

        // Assert
        result.Succeeded.ShouldBeFalse();
    }

    [Fact]
    public async Task WithADeletedKeyFile_TheCookieIsRejected()
    {
        // Arrange
        string cookie = await SignInOnFirstHostAsync();
        File.Delete(Path.Combine(_accessKey.FullName, "access-key"));
        await using FoundryWebAppFactory restarted = Host(_accessKey);

        // Act
        AuthenticateResult result = await OperatorSessionRequests.AuthenticateAsync(restarted, cookie);

        // Assert
        result.Succeeded.ShouldBeFalse();
    }

    private async Task<string> SignInOnFirstHostAsync()
    {
        await using FoundryWebAppFactory first = Host(_accessKey);
        return await OperatorSessionRequests.SignInForCookieAsync(first);
    }

    private FoundryWebAppFactory Host(DirectoryInfo accessKeyDirectory) =>
        FoundryWebAppFactory.WithPersistentDataProtection(_dataProtectionKeys, accessKeyDirectory: accessKeyDirectory);
}
