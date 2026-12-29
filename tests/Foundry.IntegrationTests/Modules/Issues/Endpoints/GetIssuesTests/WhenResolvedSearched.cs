using System.Net;
using System.Net.Http.Json;

using Foundry.Modules.Issues.Contracts;

using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Endpoints.GetIssuesTests;

public sealed class WhenResolvedSearched : IAsyncDisposable
{
    private readonly ResolvedIssuesApi _api = new();

    ValueTask IAsyncDisposable.DisposeAsync() => _api.DisposeAsync();

    [Fact]
    public async Task TitleMatchIgnoresAsciiCase()
    {
        await _api.SeedAsync(1, "Add Retry logic");
        await _api.SeedAsync(2, "Unrelated");

        (await ResolvedIssuesApi.NumbersAsync(await _api.GetAsync("states=completed&search=retry"))).ShouldBe([1]);
    }

    [Theory]
    [InlineData("42")]
    [InlineData("%2342")]
    public async Task NumberMatchesNumberAndTitle(string search)
    {
        await _api.SeedAsync(42, "Plain");
        await _api.SeedAsync(7, "Mentions 42 here");
        await _api.SeedAsync(8, "Other");

        (await ResolvedIssuesApi.NumbersAsync(await _api.GetAsync($"states=completed&search={search}"))).ShouldBe(search == "42" ? [7, 42] : [42]);
    }

    [Fact]
    public async Task HashPrefixedNumberAlsoMatchesTitlesContainingTheHash()
    {
        await _api.SeedAsync(42, "Plain");
        await _api.SeedAsync(7, "See #42 now");

        (await ResolvedIssuesApi.NumbersAsync(await _api.GetAsync("states=completed&search=%2342"))).ShouldBe([7, 42]);
    }

    [Fact]
    public async Task NonNumberWithDigitsMatchesTitlesOnly()
    {
        await _api.SeedAsync(42, "Plain");
        await _api.SeedAsync(7, "Has 42abc inside");

        (await ResolvedIssuesApi.NumbersAsync(await _api.GetAsync("states=completed&search=42abc"))).ShouldBe([7]);
    }

    [Fact]
    public async Task NumberAboveInt32MatchesTitlesOnly()
    {
        await _api.SeedAsync(1, "Plain");
        await _api.SeedAsync(2, "Id 99999999999 here");

        (await ResolvedIssuesApi.NumbersAsync(await _api.GetAsync("states=completed&search=99999999999"))).ShouldBe([2]);
    }

    [Theory]
    [InlineData("100%25", "100% done")]
    [InlineData("a_b", "a_b")]
    [InlineData("a%5Cb", "a\\b")]
    public async Task WildcardsAndBackslashMatchLiterally(string search, string title)
    {
        await _api.SeedAsync(1, title);
        await _api.SeedAsync(2, "100 done");
        await _api.SeedAsync(3, "axb");
        await _api.SeedAsync(4, "ab");

        (await ResolvedIssuesApi.NumbersAsync(await _api.GetAsync($"states=completed&search={search}"))).ShouldBe([1]);
    }

    [Fact]
    public async Task BlankSearchFiltersNothing()
    {
        await _api.SeedAsync(1, "One");
        await _api.SeedAsync(2, "Two");

        (await ResolvedIssuesApi.NumbersAsync(await _api.GetAsync("states=completed&search=%20%20"))).ShouldBe([1, 2]);
    }

    [Fact]
    public async Task SearchLongerThan200AfterTrimmingIsRejected()
    {
        HttpResponseMessage response = await _api.GetAsync("states=completed&search=" + new string('a', 201));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task SearchOf200WithSurroundingSpacesIsAccepted()
    {
        HttpResponseMessage response = await _api.GetAsync("states=completed&search=%20" + new string('a', 200) + "%20");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("search=retry")]
    [InlineData("merged=true")]
    [InlineData("states=queued&search=retry")]
    [InlineData("states=queued&merged=false")]
    public async Task FiltersWithoutResolvedStatesAreRejected(string query)
    {
        HttpResponseMessage response = await _api.GetAsync(query);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task FollowingPagesKeepFiltersWithoutOverlapOrGap()
    {
        await _api.SeedAsync(1, "retry a", hoursAgo: 5);
        await _api.SeedAsync(2, "skip", hoursAgo: 4);
        await _api.SeedAsync(3, "retry b", hoursAgo: 3);
        await _api.SeedAsync(4, "retry c", hoursAgo: 2);
        await _api.SeedAsync(5, "retry d", merged: true, hoursAgo: 1);

        HttpResponseMessage first = await _api.GetAsync("states=completed&search=retry&merged=false&limit=2");
        PagedIssues? firstPage = await first.Content.ReadFromJsonAsync<PagedIssues>(TestContext.Current.CancellationToken);
        firstPage.ShouldNotBeNull();
        firstPage.NextCursor.ShouldNotBeNull();

        HttpResponseMessage second = await _api.GetAsync(
            $"states=completed&search=retry&merged=false&limit=2&cursor={Uri.EscapeDataString(firstPage.NextCursor)}");
        PagedIssues? secondPage = await second.Content.ReadFromJsonAsync<PagedIssues>(TestContext.Current.CancellationToken);
        secondPage.ShouldNotBeNull();

        firstPage.Items.Select(i => i.IssueNumber).ShouldBe([4, 3]);
        secondPage.Items.Select(i => i.IssueNumber).ShouldBe([1]);
        secondPage.NextCursor.ShouldBeNull();
    }
}
