namespace Foundry.Modules.Monitoring.Domain.ValueObjects;

/// <summary>
/// A feed-and-credential pair whose checks have come back Unreachable since <see cref="Since"/>, the latest for
/// <see cref="Reason"/>.
/// </summary>
internal sealed record PackageSourceUnreachable
{
    /// <summary>How long a pair may stay Unreachable before its next Unreachable result is stored as Unreadable.</summary>
    internal static readonly TimeSpan GracePeriod = TimeSpan.FromMinutes(60);

    internal PackageSourceUnreachable(DateTimeOffset since, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Since = since;
        Reason = reason;
    }

    public DateTimeOffset Since { get; }

    public string Reason { get; }

    /// <summary>When the grace ends: an Unreachable result from then on blocks dispatch.</summary>
    public DateTimeOffset BlocksAt => Since + GracePeriod;

    public bool HasExpiredAt(DateTimeOffset now) => now >= BlocksAt;
}
