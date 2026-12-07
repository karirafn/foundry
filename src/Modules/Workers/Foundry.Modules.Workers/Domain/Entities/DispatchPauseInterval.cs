using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Domain.Entities;

/// <summary>
/// One stretch of time a pause reason held dispatch, from <see cref="StartedAt"/> to <see cref="EndedAt"/>
/// (<see langword="null"/> while it still holds). Owned by <see cref="DispatchPause"/>, which opens and closes it in the
/// same change as the pause itself. <see cref="Host"/> is set exactly when <see cref="Reason"/> is
/// <see cref="DispatchPauseReason.Host"/>.
/// </summary>
public sealed class DispatchPauseInterval : Entity<DispatchPauseIntervalId>
{
    private DispatchPauseInterval() : base(default)
    {
    }

    private DispatchPauseInterval(DispatchPauseReason reason, string? host, DateTimeOffset startedAt)
        : base(DispatchPauseIntervalId.New())
    {
        Reason = reason;
        Host = host;
        StartedAt = startedAt;
    }

    public DispatchPauseReason Reason { get; private set; }

    /// <summary>The paused provider host, trimmed and lower-case; <see langword="null"/> for every other reason.</summary>
    public string? Host { get; private set; }

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset? EndedAt { get; private set; }

    public bool IsOpen => EndedAt is null;

    public static DispatchPauseInterval OpenOperator(DateTimeOffset at) => new(DispatchPauseReason.Operator, null, at);

    public static DispatchPauseInterval OpenUsageLimit(DateTimeOffset at) => new(DispatchPauseReason.UsageLimit, null, at);

    public static DispatchPauseInterval OpenHost(string host, DateTimeOffset at)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(host);
        return new DispatchPauseInterval(DispatchPauseReason.Host, host.Trim().ToLowerInvariant(), at);
    }

    public static DispatchPauseInterval OpenPackageProxy(DateTimeOffset at) => new(DispatchPauseReason.PackageProxy, null, at);

    public void Close(DateTimeOffset at)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, StartedAt);
        EndedAt = at;
    }

    /// <summary>Whether this interval is for <paramref name="host"/>, compared as hosts are: case-insensitively.</summary>
    internal bool IsForHost(string host) =>
        Reason == DispatchPauseReason.Host && string.Equals(Host, host?.Trim(), StringComparison.OrdinalIgnoreCase);
}
