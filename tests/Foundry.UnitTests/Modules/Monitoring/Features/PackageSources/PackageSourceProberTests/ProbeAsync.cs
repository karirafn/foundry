using System.Net;
using System.Text;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.PackageSources;
using Foundry.Modules.Monitoring.Features.PackageSources.Probing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.PackageSources.PackageSourceProberTests;

public sealed class ProbeAsync
{
    private const string IndexUrl = "https://feed.example/packages/index.json";
    private const string RegistrationsUrl = "https://feed.example/packages/registration";
    private const string LookupUrl = RegistrationsUrl + "/foundry.probe.nonexistent/index.json";

    private static readonly UpstreamCredential Credential = new("deploy-bot", "secret-token");

    private static readonly string ExpectedAuthorization =
        "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("deploy-bot:secret-token"));

    private static async Task<PackageSourceCheckResult> RunProbeAsync(
        FakeUpstream upstream,
        UpstreamCredential? credential = null,
        string indexUrl = IndexUrl,
        TimeProvider? timeProvider = null)
    {
        using HttpClient httpClient = new(upstream);
        PackageSourceProber sut = new(new PackageSourceUpstreamClient(httpClient), timeProvider ?? TimeProvider.System);
        return await sut.ProbeAsync(new Uri(indexUrl), credential, TestContext.Current.CancellationToken);
    }

    private static FakeUpstream FeedWith(HttpStatusCode lookupStatus) =>
        new FakeUpstream()
            .Json(IndexUrl, FakeUpstream.ServiceIndex(RegistrationsUrl))
            .Status(LookupUrl, lookupStatus);

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task WhenTheLookupAnswers2xxOr404_IsReadable(HttpStatusCode status)
    {
        // Arrange
        FakeUpstream upstream = FeedWith(status);

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, Credential);

        // Assert
        verdict.ShouldBe(new PackageSourceCheckResult.Answered(new PackageSourceVerdict.Readable()));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task WhenTheLookupAnswers5xxOr429_IsUnreachableWithThatStatusAndNoRetry(HttpStatusCode status)
    {
        // Arrange
        FakeUpstream upstream = FeedWith(status);

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, Credential);

        // Assert
        verdict.ShouldBe(new PackageSourceCheckResult.Unreachable((int)status, $"registration lookup returned {(int)status}"));
        upstream.Requests.Select(r => r.Url.AbsoluteUri).ShouldBe([IndexUrl, LookupUrl]);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Gone)]
    public async Task WhenTheLookupAnswersAnotherStatus_IsUnreadableWithThatStatusAndNoRetry(HttpStatusCode status)
    {
        // Arrange
        FakeUpstream upstream = FeedWith(status);

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, Credential);

        // Assert
        verdict.ShouldBe(new PackageSourceCheckResult.Answered(new PackageSourceVerdict.Unreadable((int)status, $"registration lookup returned {(int)status}")));
        upstream.Requests.Select(r => r.Url.AbsoluteUri).ShouldBe([IndexUrl, LookupUrl]);
    }

    [Fact]
    public async Task WhenTheLookupFailsInTransport_IsUnreachableWithoutAStatus()
    {
        // Arrange
        FakeUpstream upstream = new FakeUpstream()
            .Json(IndexUrl, FakeUpstream.ServiceIndex(RegistrationsUrl))
            .Throw(LookupUrl);

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, Credential);

        // Assert
        PackageSourceCheckResult.Unreachable unreachable = verdict.ShouldBeOfType<PackageSourceCheckResult.Unreachable>();
        unreachable.ShouldSatisfyAllConditions(
            () => unreachable.HttpStatus.ShouldBeNull(),
            () => unreachable.Reason.ShouldStartWith("registration lookup failed: "));
    }

    [Fact]
    public async Task WhenTheLookupNeverAnswers_IsUnreachableAsTimedOutAfterTheProbeTimeout()
    {
        // Arrange
        ManualTimeProvider time = new();
        FakeUpstream upstream = new FakeUpstream()
            .Json(IndexUrl, FakeUpstream.ServiceIndex(RegistrationsUrl))
            .Hang(LookupUrl);
        Task<PackageSourceCheckResult> probe = RunProbeAsync(upstream, Credential, timeProvider: time);

        // Act
        while (upstream.Requests.Count < 2)
        {
            await Task.Yield();
        }

        time.Advance(PackageSourceProber.ProbeTimeout);
        PackageSourceCheckResult verdict = await probe;

        // Assert
        verdict.ShouldBe(new PackageSourceCheckResult.Unreachable(null, "probe timed out"));
    }

    [Fact]
    public void TheProbeTimeout_IsFifteenSeconds() =>
        PackageSourceProber.ProbeTimeout.ShouldBe(TimeSpan.FromSeconds(15));

    [Fact]
    public async Task WithACredential_SendsItAsBasicAuthToBothRequests()
    {
        // Arrange
        FakeUpstream upstream = FeedWith(HttpStatusCode.NotFound);

        // Act
        await RunProbeAsync(upstream, Credential);

        // Assert
        upstream.Requests.Select(r => (r.Url.AbsoluteUri, r.Method, r.Authorization)).ShouldBe(
        [
            (IndexUrl, HttpMethod.Get, ExpectedAuthorization),
            (LookupUrl, HttpMethod.Get, ExpectedAuthorization),
        ]);
    }

    [Fact]
    public async Task WithoutACredential_SendsNoAuthorization()
    {
        // Arrange
        FakeUpstream upstream = FeedWith(HttpStatusCode.NotFound);

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, credential: null);

        // Assert
        verdict.ShouldBe(new PackageSourceCheckResult.Answered(new PackageSourceVerdict.Readable()));
        upstream.Requests.ShouldAllBe(r => r.Authorization == null);
    }

    [Fact]
    public async Task WhenTheRegistrationsIdEndsWithASlash_TrimsItBeforeAppendingThePath()
    {
        // Arrange
        FakeUpstream upstream = new FakeUpstream()
            .Json(IndexUrl, FakeUpstream.ServiceIndex(RegistrationsUrl + "/"))
            .Status(LookupUrl, HttpStatusCode.NotFound);

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, Credential);

        // Assert
        verdict.ShouldBe(new PackageSourceCheckResult.Answered(new PackageSourceVerdict.Readable()));
        upstream.Requests[1].Url.AbsoluteUri.ShouldBe(LookupUrl);
    }

    [Fact]
    public async Task WhenTheIndexAnswers401_IsUnreadableWithThatStatus()
    {
        // Arrange
        FakeUpstream upstream = new FakeUpstream().Status(IndexUrl, HttpStatusCode.Unauthorized);

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, Credential);

        // Assert
        verdict.ShouldBe(new PackageSourceCheckResult.Answered(new PackageSourceVerdict.Unreadable(401, "service index returned 401")));
    }

    [Fact]
    public async Task WhenTheIndexAnswers429_IsUnreachableWithThatStatus()
    {
        // Arrange
        FakeUpstream upstream = new FakeUpstream().Status(IndexUrl, HttpStatusCode.TooManyRequests);

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, Credential);

        // Assert
        verdict.ShouldBe(new PackageSourceCheckResult.Unreachable(429, "service index returned 429"));
        upstream.Requests.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task WhenTheIndexAnswers5xx_IsUnreachableWithThatStatus(HttpStatusCode status)
    {
        // Arrange
        FakeUpstream upstream = new FakeUpstream().Status(IndexUrl, status);

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, Credential);

        // Assert
        verdict.ShouldBe(new PackageSourceCheckResult.Unreachable((int)status, $"service index returned {(int)status}"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task WhenTheIndexAnswersAnother4xx_IsUnreadableWithThatStatus(HttpStatusCode status)
    {
        // Arrange
        FakeUpstream upstream = new FakeUpstream().Status(IndexUrl, status);

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, Credential);

        // Assert
        verdict.ShouldBe(new PackageSourceCheckResult.Answered(
            new PackageSourceVerdict.Unreadable((int)status, $"service index returned {(int)status}")));
    }

    [Fact]
    public async Task WhenTheIndexBodyIsNotJson_IsUnreadableAsNotAServiceIndex()
    {
        // Arrange
        FakeUpstream upstream = new FakeUpstream().Json(IndexUrl, "<html>Sign in</html>");

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, Credential);

        // Assert
        verdict.ShouldBe(new PackageSourceCheckResult.Answered(new PackageSourceVerdict.Unreadable(200, "not a NuGet v3 service index")));
    }

    [Fact]
    public async Task WhenTheIndexHasNoRegistrationsBaseUrl_IsUnreadableAsNotAServiceIndex()
    {
        // Arrange
        FakeUpstream upstream = new FakeUpstream().Json(
            IndexUrl,
            """{ "version": "3.0.0", "resources": [ { "@id": "https://feed.example/q", "@type": "SearchQueryService" } ] }""");

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, Credential);

        // Assert
        verdict.ShouldBe(new PackageSourceCheckResult.Answered(new PackageSourceVerdict.Unreadable(200, "not a NuGet v3 service index")));
        upstream.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task WhenTheIndexRequestFailsInTransport_IsUnreachableWithoutAStatus()
    {
        // Arrange
        FakeUpstream upstream = new FakeUpstream().Throw(IndexUrl);

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, Credential);

        // Assert
        PackageSourceCheckResult.Unreachable unreachable = verdict.ShouldBeOfType<PackageSourceCheckResult.Unreachable>();
        unreachable.ShouldSatisfyAllConditions(
            () => unreachable.HttpStatus.ShouldBeNull(),
            () => unreachable.Reason.ShouldStartWith("service index request failed: "));
    }

    [Fact]
    public async Task WhenTheIndexRedirectsToAnotherHost_DoesNotForwardTheCredential()
    {
        // Arrange
        const string MovedIndexUrl = "https://storage.example/feed/index.json";
        FakeUpstream upstream = new FakeUpstream()
            .Redirect(IndexUrl, MovedIndexUrl)
            .Json(MovedIndexUrl, FakeUpstream.ServiceIndex(RegistrationsUrl))
            .Status(LookupUrl, HttpStatusCode.NotFound);

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, Credential);

        // Assert
        verdict.ShouldBe(new PackageSourceCheckResult.Answered(new PackageSourceVerdict.Readable()));
        upstream.Requests.Select(r => (r.Url.AbsoluteUri, r.Authorization)).ShouldBe(
        [
            (IndexUrl, ExpectedAuthorization),
            (MovedIndexUrl, null),
            (LookupUrl, ExpectedAuthorization),
        ]);
    }

    [Fact]
    public async Task WhenTheIndexRedirectsWithinItsOrigin_KeepsTheCredential()
    {
        // Arrange
        const string MovedIndexUrl = "https://feed.example/v3/index.json";
        FakeUpstream upstream = new FakeUpstream()
            .Redirect(IndexUrl, "/v3/index.json")
            .Json(MovedIndexUrl, FakeUpstream.ServiceIndex(RegistrationsUrl))
            .Status(LookupUrl, HttpStatusCode.NotFound);

        // Act
        await RunProbeAsync(upstream, Credential);

        // Assert
        upstream.Requests[1].ShouldSatisfyAllConditions(
            request => request.Url.AbsoluteUri.ShouldBe(MovedIndexUrl),
            request => request.Authorization.ShouldBe(ExpectedAuthorization));
    }

    [Fact]
    public async Task WhenTheRegistrationsResourceIsOnAnotherHost_DoesNotSendItTheCredential()
    {
        // Arrange
        const string ForeignRegistrationsUrl = "https://registry.example/reg";
        FakeUpstream upstream = new FakeUpstream()
            .Json(IndexUrl, FakeUpstream.ServiceIndex(ForeignRegistrationsUrl))
            .Status(ForeignRegistrationsUrl + "/foundry.probe.nonexistent/index.json", HttpStatusCode.Unauthorized);

        // Act
        PackageSourceCheckResult verdict = await RunProbeAsync(upstream, Credential);

        // Assert
        upstream.Requests[1].Authorization.ShouldBeNull();
        verdict.ShouldBe(new PackageSourceCheckResult.Answered(new PackageSourceVerdict.Unreadable(401, "registration lookup returned 401")));
    }
}
