using Foundry.Modules.Settings.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Features.Publisher.Audit;

/// <summary>
/// What the Publisher's audit mode writes to an issue-less run's Hand-off volume: the <paramref name="Input"/> documents
/// always, the Foundry source at <see cref="AuditSourceRequest.Commit"/> when <paramref name="Source"/> is set, and the
/// default branch of the repository a suggestion targets when <paramref name="Target"/> is set.
/// </summary>
internal sealed record AuditPrepareRequest(
    WorkerRunId RunId,
    AuditInputFiles Input,
    AuditSourceRequest? Source,
    AuditTargetRequest? Target,
    WorkerResourceLimitsSnapshot Limits);

/// <summary>The input documents an issue-less run reads from <c>in/audit/</c>, one set per role.</summary>
internal abstract record AuditInputFiles
{
    private AuditInputFiles()
    {
    }

    /// <summary>A retrospective's input: <c>packet.json</c>, <c>suggestions.json</c>, <c>repositories.json</c> and, when present, <c>track-record.json</c> and <c>friction.json</c>.</summary>
    public sealed record Retrospective(
        string PacketJson,
        string SuggestionsJson,
        string RepositoriesJson,
        string? TrackRecordJson,
        string? FrictionJson) : AuditInputFiles;

    /// <summary>A vetting run's input: <c>suggestion.json</c> and <c>dismissals.json</c>.</summary>
    public sealed record Vetting(string SuggestionJson, string DismissalsJson) : AuditInputFiles;
}

/// <summary>The Foundry repository to read the source from, with the token to fetch it, and the commit to bundle.</summary>
internal sealed record AuditSourceRequest(Uri CloneUrl, string GitPat, CommitSha Commit);

/// <summary>The repository whose default branch is bundled beside the Foundry source, with the token to fetch it.</summary>
internal sealed record AuditTargetRequest(Uri CloneUrl, string GitPat);
