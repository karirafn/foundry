using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Workers.Domain.Entities;

/// <summary>
/// One run of the Foundry process, from <see cref="StartedAt"/> to <see cref="LastSeenAt"/>, which the process's
/// heartbeat moves once a minute. A session has no explicit end: its end is <see cref="LastSeenAt"/>, so a session left
/// by a crash ends at most one heartbeat late.
/// </summary>
public sealed class HostSession : Entity<HostSessionId>
{
    private HostSession() : base(default)
    {
    }

    private HostSession(DateTimeOffset at)
        : base(HostSessionId.New())
    {
        StartedAt = at;
        LastSeenAt = at;
    }

    public DateTimeOffset StartedAt { get; private set; }

    public DateTimeOffset LastSeenAt { get; private set; }

    public static HostSession Open(DateTimeOffset at) => new(at);

    public void Heartbeat(DateTimeOffset at)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(at, StartedAt);
        LastSeenAt = at;
    }
}
