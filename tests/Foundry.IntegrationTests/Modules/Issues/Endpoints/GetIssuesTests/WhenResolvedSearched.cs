using System.Net;
using System.Net.Http.Json;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.Entities.States;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Endpoints.GetIssuesTests;

public sealed class WhenResolvedSearched : IAsyncDisposable
{
    private readonly FoundryWebAppFactory _factory;
    private readonly HttpClient _client;

    private static readonly DateTimeOffset BaseTime = new(2026, 6, 26, 12, 0, 0, TimeSpan.Zero);

    public WhenResolvedSearched()
    {
        _factory = new FoundryWebAppFactory();
        _client = _factory.CreateClient();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task SeedAsync(int issueNumber, string title, bool merged = false, int hoursAgo = 0)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        DbContext dbContext = scope.ServiceProvider.GetRequiredService<DbContext>();

        DateTimeOffset detectedAt = BaseTime.AddHours(-hoursAgo);
        IssueBuilder builder = new IssueBuilder()
            .WithMonitoredRepositoryId(MonitoredRepositoryId.New())
            .WithIssueNumber(issueNumber)
            .WithTitle(title)
            .WithLabels([])
            .WithDetectedAt(detectedAt)
            .WithBranchName($"feat/{issueNumber}-fix")
            .WithPullRequestUrl($"https://github.com/owner/repo/pull/{issueNumber}")
            .WithFeedbackCutoffAt(detectedAt.AddHours(1))
            .WithCompletedAt(detectedAt.AddHours(2));

        dbContext.Set<Issue>().Add(merged ? builder.Merged() : builder.Completed());
        await dbContext.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private async Task<HttpResponseMessage> GetAsync(string query) =>
        await _client.GetAsync(new Uri("/api/issues?" + query, UriKind.Relative), TestContext.Current.CancellationToken);

    private static async Task<int[]> NumbersAsync(HttpResponseMessage response)
    {
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        PagedIssues? page = await response.Content.ReadFromJsonAsync<PagedIssues>(TestContext.Current.CancellationToken);
        page.ShouldNotBeNull();
        return [.. page.Items.Select(i => i.IssueNumber).Order()];
    }

    [Fact]
    public async Task TitleMatchIgnoresAsciiCase()
    {
        await SeedAsync(1, "Add Retry logic");
        await SeedAsync(2, "Unrelated");

        (await NumbersAsync(await GetAsync("states=completed&search=retry"))).ShouldBe([1]);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("%2342")]
    public async Task NumberMatchesNumberAndTitle(string search)
    {
        await SeedAsync(42, "Plain");
        await SeedAsync(7, "Mentions 42 here");
        await SeedAsync(8, "Other");

        (await NumbersAsync(await GetAsync($"states=completed&search={search}"))).ShouldBe(search == "42" ? [7, 42] : [42]);
    }

    [Fact]
    public async Task HashPrefixedNumberAlsoMatchesTitlesContainingTheHash()
    {
        await SeedAsync(42, "Plain");
        await SeedAsync(7, "See #42 now");

        (await NumbersAsync(await GetAsync("states=completed&search=%2342"))).ShouldBe([7, 42]);
    }

    [Fact]
    public async Task NonNumberWithDigitsMatchesTitlesOnly()
    {
        await SeedAsync(42, "Plain");
        await SeedAsync(7, "Has 42abc inside");

        (await NumbersAsync(await GetAsync("states=completed&search=42abc"))).ShouldBe([7]);
    }

    [Fact]
    public async Task NumberAboveInt32MatchesTitlesOnly()
    {
        await SeedAsync(1, "Plain");
        await SeedAsync(2, "Id 99999999999 here");

        (await NumbersAsync(await GetAsync("states=completed&search=99999999999"))).ShouldBe([2]);
    }

    [Theory]
    [InlineData("100%25", "100% done")]
    [InlineData("a_b", "a_b")]
    [InlineData("a%5Cb", "a\\b")]
    public async Task WildcardsAndBackslashMatchLiterally(string search, string title)
    {
        await SeedAsync(1, title);
        await SeedAsync(2, "100 done");
        await SeedAsync(3, "axb");
        await SeedAsync(4, "ab");

        (await NumbersAsync(await GetAsync($"states=completed&search={search}"))).ShouldBe([1]);
    }

    [Fact]
    public async Task BlankSearchFiltersNothing()
    {
        await SeedAsync(1, "One");
        await SeedAsync(2, "Two");

        (await NumbersAsync(await GetAsync("states=completed&search=%20%20"))).ShouldBe([1, 2]);
    }

    [Fact]
    public async Task SearchLongerThan200AfterTrimmingIsRejected()
    {
        HttpResponseMessage response = await GetAsync("states=completed&search=" + new string('a', 201));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SearchOf200WithSurroundingSpacesIsAccepted()
    {
        HttpResponseMessage response = await GetAsync("states=completed&search=%20" + new string('a', 200) + "%20");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("search=retry")]
    [InlineData("merged=true")]
    [InlineData("states=queued&search=retry")]
    [InlineData("states=queued&merged=false")]
    public async Task FiltersWithoutResolvedStatesAreRejected(string query)
    {
        HttpResponseMessage response = await GetAsync(query);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task FollowingPagesKeepFiltersWithoutOverlapOrGap()
    {
        await SeedAsync(1, "retry a", hoursAgo: 5);
        await SeedAsync(2, "skip", hoursAgo: 4);
        await SeedAsync(3, "retry b", hoursAgo: 3);
        await SeedAsync(4, "retry c", hoursAgo: 2);
        await SeedAsync(5, "retry d", merged: true, hoursAgo: 1);

        HttpResponseMessage first = await GetAsync("states=completed&search=retry&merged=false&limit=2");
        PagedIssues? firstPage = await first.Content.ReadFromJsonAsync<PagedIssues>(TestContext.Current.CancellationToken);
        firstPage.ShouldNotBeNull();
        firstPage.NextCursor.ShouldNotBeNull();

        HttpResponseMessage second = await GetAsync(
            $"states=completed&search=retry&merged=false&limit=2&cursor={Uri.EscapeDataString(firstPage.NextCursor)}");
        PagedIssues? secondPage = await second.Content.ReadFromJsonAsync<PagedIssues>(TestContext.Current.CancellationToken);
        secondPage.ShouldNotBeNull();

        firstPage.Items.Select(i => i.IssueNumber).ShouldBe([4, 3]);
        secondPage.Items.Select(i => i.IssueNumber).ShouldBe([1]);
        secondPage.NextCursor.ShouldBeNull();
    }
}
