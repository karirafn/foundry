namespace Foundry.Modules.Monitoring.Features.Providers.IssueFiling;

/// <summary>An issue as the provider reports it after filing: its number, web URL and the labels it actually carries.</summary>
internal sealed record FiledIssue(int Number, string Url, IReadOnlyList<string> Labels);

/// <summary>The outcome of searching a repository's recent open issues for a body marker.</summary>
internal abstract record MarkerSearch
{
    private MarkerSearch()
    {
    }

    public sealed record Found(FiledIssue Issue) : MarkerSearch;

    public sealed record NotFound : MarkerSearch;
}
