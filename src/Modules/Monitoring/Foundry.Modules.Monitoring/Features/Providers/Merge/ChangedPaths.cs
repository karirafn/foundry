namespace Foundry.Modules.Monitoring.Features.Providers.Merge;

/// <summary>
/// The files a pull request changes, as the provider lists them for <see cref="HeadSha"/>. <see cref="Paths"/> holds
/// both the old and the new path of a renamed file. <see cref="IsComplete"/> is false when the provider listed fewer
/// files than it counts, or gave no plain count.
/// </summary>
internal sealed record ChangedPaths(string HeadSha, IReadOnlyList<string> Paths, bool IsComplete);
