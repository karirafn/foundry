using System.Diagnostics;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.ValueObjects;

namespace Foundry.Modules.Monitoring.Domain.Entities;

/// <summary>
/// The last probe of a <see cref="PackageSource"/> with one credential. Changed only through <see cref="PackageSource"/>.
/// </summary>
internal sealed class PackageSourceProbe
{
    internal const string ReadableOutcome = "readable";
    internal const string UnreadableOutcome = "unreadable";

    /// <summary>A pair with no verdict yet whose checks so far came back Unreachable.</summary>
    internal const string UncheckedOutcome = "unchecked";

    // The Unreadable reason a check stores; the column holds 500.
    private const int MaxReasonLength = 300;

    // Persisted as outcome / http_status / reason; read through Verdict.
    private string _outcome = ReadableOutcome;
    private int? _httpStatus;
    private string? _reason;

    // Persisted as unreachable_since / unreachable_reason; read through Unreachable.
    private DateTimeOffset? _unreachableSince;
    private string? _unreachableReason;

    // Private parameterless constructor for EF Core materialization.
    private PackageSourceProbe()
    {
    }

    private PackageSourceProbe(PackageSourceId packageSourceId, string credentialKey)
    {
        PackageSourceId = packageSourceId;
        CredentialKey = credentialKey;
    }

    public PackageSourceId PackageSourceId { get; private set; }

    /// <summary>The <see cref="ProbeCredential.Key"/> of the credential the probe used.</summary>
    public string CredentialKey { get; private set; } = string.Empty;

    /// <summary>
    /// The account's <see cref="Credential.TokenVersion"/> the probe used, the source's
    /// <see cref="PackageSource.CredentialVersion"/> for a registered credential, or 0 without a credential.
    /// </summary>
    public int TokenVersion { get; private set; }

    public DateTimeOffset CheckedAt { get; private set; }

    public PackageSourceVerdict Verdict => _outcome switch
    {
        ReadableOutcome => new PackageSourceVerdict.Readable(),
        UnreadableOutcome => new PackageSourceVerdict.Unreadable(_httpStatus, _reason ?? "unreadable"),
        UncheckedOutcome => new PackageSourceVerdict.Unchecked(),
        _ => throw new UnreachableException($"Unhandled package source probe outcome: {_outcome}"),
    };

    /// <summary>
    /// Since when the pair's checks have come back Unreachable after its last answer, or null when the last check was
    /// answered.
    /// </summary>
    public PackageSourceUnreachable? Unreachable =>
        _unreachableSince is { } since ? new PackageSourceUnreachable(since, _unreachableReason ?? "unreachable") : null;

    internal static PackageSourceProbe Create(PackageSourceId packageSourceId, ProbeCredential credential) =>
        new(packageSourceId, credential.Key);

    internal void Record(PackageSourceVerdict.Probed verdict, int tokenVersion, DateTimeOffset checkedAt)
    {
        switch (verdict)
        {
            case PackageSourceVerdict.Readable:
                _outcome = ReadableOutcome;
                _httpStatus = null;
                _reason = null;
                break;
            case PackageSourceVerdict.Unreadable unreadable:
                _outcome = UnreadableOutcome;
                _httpStatus = unreadable.HttpStatus;
                _reason = unreadable.Reason;
                break;
            default:
                throw new UnreachableException($"Unhandled probe verdict: {verdict.GetType().Name}");
        }

        ForgetUnreachable();
        TokenVersion = tokenVersion;
        CheckedAt = checkedAt;
    }

    /// <summary>
    /// Records an Unreachable check, given <paramref name="effective"/>, the verdict that applied before it. Starts
    /// or continues <see cref="Unreachable"/>. The verdict stays as it was until the pair has been Unreachable for
    /// <see cref="PackageSourceUnreachable.GracePeriod"/>; from then on a Readable or Unreadable verdict is replaced
    /// by Unreadable naming since when. An Unchecked verdict stays Unchecked: there is no last result to keep.
    /// </summary>
    internal void RecordUnreachable(
        PackageSourceVerdict effective,
        PackageSourceCheckResult.Unreachable result,
        int tokenVersion,
        DateTimeOffset checkedAt)
    {
        DateTimeOffset since = _unreachableSince ?? checkedAt;
        _unreachableSince = since;
        _unreachableReason = Truncated(result.Reason);
        TokenVersion = tokenVersion;
        CheckedAt = checkedAt;

        if (effective is PackageSourceVerdict.Unchecked)
        {
            _outcome = UncheckedOutcome;
            _httpStatus = null;
            _reason = null;
            return;
        }

        if (!Unreachable!.HasExpiredAt(checkedAt))
        {
            return;
        }

        _outcome = UnreadableOutcome;
        _httpStatus = result.HttpStatus;
        _reason = Truncated(
            $"unreachable since {since.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss'Z'}: {result.Reason}");
    }

    internal void ForgetUnreachable()
    {
        _unreachableSince = null;
        _unreachableReason = null;
    }

    private static string Truncated(string reason) =>
        reason.Length <= MaxReasonLength ? reason : reason[..MaxReasonLength];
}
