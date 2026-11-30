namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// Why a run's publish waits without spending an attempt (a Publish Hold). Read from the repository's state on every
/// publishing tick, never raised as an event: a host pause first, then Monitoring's publish readiness.
/// </summary>
public enum PublishHeldBy
{
    HostPaused = 0,
    TokenUnusable = 1,
    WriteAccessRefused = 2,
    WriteAccessDenied = 3,
}

internal static class PublishHeldByText
{
    public static string Describe(this PublishHeldBy cause) => cause switch
    {
        PublishHeldBy.HostPaused => "host paused",
        PublishHeldBy.TokenUnusable => "token unusable",
        PublishHeldBy.WriteAccessRefused => "write access refused",
        PublishHeldBy.WriteAccessDenied => "write access denied",
        _ => throw new ArgumentOutOfRangeException(nameof(cause), cause, "Unknown publish hold cause."),
    };
}
