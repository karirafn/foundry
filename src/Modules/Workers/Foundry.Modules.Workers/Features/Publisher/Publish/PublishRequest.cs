using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Publisher.Publish;

/// <summary>
/// What Publish pushes (ADR 0100): the Run bundle on the run's Hand-off volume, checked against the base Foundry
/// persisted at Prepare (never read from the volume), rewritten to <paramref name="Identity"/>, onto
/// <paramref name="RunBranch"/> only. The scan suppresses exactly <paramref name="ConfirmedFindings"/>, the findings an
/// operator confirmed as false positives (#899).
/// </summary>
internal sealed record PublishRequest(
    WorkerRunId RunId,
    IssueId IssueId,
    Uri CloneUrl,
    string GitPat,
    BranchName RunBranch,
    RunBase Base,
    CommitIdentity Identity,
    WorkerResourceLimitsSnapshot Limits,
    IReadOnlyList<SecretFinding> ConfirmedFindings)
{
    /// <summary>
    /// The screenshots to upload after a published result (ADR 0136), whose attached files Publish then keeps in the
    /// issue's screenshot volume; <see langword="null"/> when the run lists none.
    /// </summary>
    public ScreenshotUploads? Screenshots { get; init; }
}

/// <summary>
/// The screenshots Publish uploads (ADR 0136), and where: the repository's REST URL on <paramref name="Provider"/>
/// (GitHub <c>&lt;api&gt;/repos/&lt;owner&gt;/&lt;repo&gt;</c>, GitLab <c>&lt;api&gt;/projects/&lt;url-encoded path&gt;</c>).
/// Captions stay with Foundry; only the names reach the container.
/// </summary>
internal sealed record ScreenshotUploads(WorkerProvider Provider, string RepositoryApiUrl, IReadOnlyList<ScreenshotFile> Files)
{
    private const string IssuesSuffix = "/issues";

    /// <summary>
    /// The uploads for <paramref name="listed"/> in the repository whose issue URL base is <paramref name="issueApiUrlBase"/>,
    /// or <see langword="null"/> when nothing is listed.
    /// </summary>
    public static ScreenshotUploads? For(WorkerProvider provider, string issueApiUrlBase, IReadOnlyList<ListedScreenshot> listed)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(issueApiUrlBase);
        ArgumentNullException.ThrowIfNull(listed);

        if (listed.Count == 0)
        {
            return null;
        }

        string repositoryApiUrl = issueApiUrlBase.EndsWith(IssuesSuffix, StringComparison.Ordinal)
            ? issueApiUrlBase[..^IssuesSuffix.Length]
            : issueApiUrlBase;

        return new ScreenshotUploads(provider, repositoryApiUrl, [.. listed.Select(entry => entry.File)]);
    }
}
