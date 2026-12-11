using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Features.PackageSourceProxy;
using Foundry.Modules.Monitoring.Features.PackageSources;
using Foundry.UnitTests.Modules.Monitoring.Features.PackageSources;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.PackageSourceProxy.GroupFeedDownloadConfirmationTests;

public sealed class ConfirmAsync
{
    private const string Origin = "https://gitlab.com";
    private const string Directory = "/api/v4/groups/42/-/packages/nuget/";
    private const string ServiceIndexUrl = Origin + Directory + "index.json";
    private const string RegistrationUrl = Origin + Directory + "metadata/contoso.common/index.json";

    private const string DownloadUrl =
        Origin + "/api/v4/projects/9/packages/nuget/download/Contoso.Common/1.0.0/contoso.common.1.0.0.nupkg";

    [Fact]
    public async Task WhenTheConnectionDropsWhileReadingTheRegistration_IsUnreadableNamingTheRead()
    {
        // Arrange
        FakeUpstream upstream = new FakeUpstream()
            .Json(ServiceIndexUrl, $$"""{"version":"3.0.0","resources":[{"@id":"{{Origin}}{{Directory}}metadata","@type":"RegistrationsBaseUrl"}]}""")
            .Answer(RegistrationUrl, _ => Task.FromResult(UpstreamBodies.Ok(new DroppingStream(), "application/json")));
        using HttpClient httpClient = new(upstream);
        ProxiedPackageSource proxied = new(
            PackageSourceId.New(),
            new Uri(ServiceIndexUrl),
            new Uri("http://host.docker.internal:5287/package-sources/"));

        // Act
        DownloadConfirmation confirmation = await GroupFeedDownloadConfirmation.ConfirmAsync(
            new PackageSourceUpstreamClient(httpClient),
            proxied,
            new Uri(ServiceIndexUrl),
            new ProxiedRequest.GroupFeedDownload(new Uri(DownloadUrl), "Contoso.Common"),
            credential: null,
            TestContext.Current.CancellationToken);

        // Assert
        confirmation.ShouldBe(new DownloadConfirmation.Unreadable(
            $"reading {RegistrationUrl} failed: The response ended prematurely."));
    }
}
