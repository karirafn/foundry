using Foundry.IntegrationTests.Smoke;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Access.OperatorSessionTests;

public sealed class WhenTheHostStarts
{
    [Fact]
    public async Task LogsTheKeyFilesFullPathAtInformationAndNeverTheKey()
    {
        // Arrange
        using CapturedLogs logs = new();
        await using FoundryWebAppFactory factory = FoundryWebAppFactory.WithOverrides(
            services => services.AddSingleton<ILoggerProvider>(logs));

        // Act
        using HttpClient client = factory.CreateClient();
        using HttpResponseMessage signIn = await OperatorSessionRequests.SignInAsync(
            client,
            OperatorSessionRequests.ReadAccessKey(factory));

        // Assert
        string key = OperatorSessionRequests.ReadAccessKey(factory);
        logs.Entries
            .Where(entry => entry.Level == LogLevel.Information)
            .ShouldContain(entry => entry.Message.Contains(factory.AccessKeyFile.FullName, StringComparison.Ordinal));
        logs.Entries
            .Where(entry => entry.Message.Contains(key, StringComparison.Ordinal)
                || (entry.Exception != null && entry.Exception.ToString().Contains(key, StringComparison.Ordinal)))
            .ShouldBeEmpty();
    }

    [Fact]
    public async Task WhenTheKeyFileIsTooShort_StartupFailsNamingTheFile()
    {
        // Arrange
        await using FoundryWebAppFactory factory = new();
        await File.WriteAllTextAsync(factory.AccessKeyFile.FullName, "too-short", TestContext.Current.CancellationToken);

        // Act
        InvalidOperationException failure = Should.Throw<InvalidOperationException>(() => factory.CreateClient());

        // Assert
        failure.Message.ShouldContain(factory.AccessKeyFile.FullName);
    }
}
