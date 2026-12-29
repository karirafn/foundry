using Shouldly;

using Xunit;

namespace Foundry.IntegrationTests.Modules.Issues.Endpoints.GetIssuesTests;

public sealed class WhenResolvedFilteredByMerged : IAsyncDisposable
{
    private readonly ResolvedIssuesApi _api = new();

    ValueTask IAsyncDisposable.DisposeAsync() => _api.DisposeAsync();

    [Theory]
    [InlineData("true", new[] { 2 })]
    [InlineData("false", new[] { 1 })]
    public async Task ReturnsOnlyIssuesWithMatchingPullRequestOutcome(string merged, int[] expected)
    {
        await _api.SeedAsync(1, "Closed one", merged: false);
        await _api.SeedAsync(2, "Merged one", merged: true);

        (await ResolvedIssuesApi.NumbersAsync(await _api.GetAsync($"states=completed&merged={merged}"))).ShouldBe(expected);
    }
}
