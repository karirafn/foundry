using Foundry.WebApi.Access;

using Microsoft.Extensions.Configuration;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Access.DashboardOriginsTests;

public sealed class FromConfiguration
{
    private const string Key = "Access:AllowedOrigins";

    [Fact]
    public void WithoutTheKey_AllowsOnlyTheAngularDevServer()
    {
        // Act
        DashboardOrigins origins = DashboardOrigins.FromConfiguration(Configuration());

        // Assert
        origins.Origins.ShouldBe(["http://localhost:4200", "http://127.0.0.1:4200"], ignoreOrder: true);
    }

    [Theory]
    [InlineData("HTTPS://Foundry.LAN:8443/", "https://foundry.lan:8443")]
    [InlineData("https://foundry.lan:443", "https://foundry.lan")]
    [InlineData("http://foundry.lan", "http://foundry.lan")]
    [InlineData("http://[::1]:4300", "http://[::1]:4300")]
    public void AConfiguredOrigin_IsAddedInNormalisedForm(string configured, string expected)
    {
        // Act
        DashboardOrigins origins = DashboardOrigins.FromConfiguration(Configuration(configured));

        // Assert
        origins.Origins.ShouldContain(expected);
        origins.Origins.Count.ShouldBe(3);
    }

    [Theory]
    [InlineData("foundry.lan")]
    [InlineData("")]
    [InlineData("/dashboard")]
    [InlineData("ftp://foundry.lan")]
    [InlineData("https://foundry.lan/dashboard")]
    [InlineData("https://foundry.lan/?a=1")]
    [InlineData("https://foundry.lan/#top")]
    [InlineData("https://user@foundry.lan")]
    public void AnInvalidEntry_ThrowsNamingTheKeyAndTheEntry(string configured)
    {
        // Act
        InvalidOperationException failure = Should.Throw<InvalidOperationException>(
            () => DashboardOrigins.FromConfiguration(Configuration(configured)));

        // Assert
        failure.Message.ShouldContain(Key);
        failure.Message.ShouldContain($"'{configured}'");
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1")]
    [InlineData("[::1]")]
    [InlineData("FOUNDRY.lan")]
    public void AllowsHost_LoopbackAndConfiguredHosts(string host)
    {
        // Arrange
        DashboardOrigins origins = DashboardOrigins.FromConfiguration(Configuration("https://foundry.lan:8443"));

        // Act
        bool allowed = origins.AllowsHost(host);

        // Assert
        allowed.ShouldBeTrue();
    }

    [Theory]
    [InlineData("attacker.example")]
    [InlineData("")]
    [InlineData("localhost.attacker.example")]
    public void AllowsHost_RefusesOtherHosts(string host)
    {
        // Arrange
        DashboardOrigins origins = DashboardOrigins.FromConfiguration(Configuration("https://foundry.lan:8443"));

        // Act
        bool allowed = origins.AllowsHost(host);

        // Assert
        allowed.ShouldBeFalse();
    }

    private static IConfiguration Configuration(params string[] allowedOrigins) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(allowedOrigins.Select((origin, i) =>
                new KeyValuePair<string, string?>($"{Key}:{i}", origin)))
            .Build();
}
