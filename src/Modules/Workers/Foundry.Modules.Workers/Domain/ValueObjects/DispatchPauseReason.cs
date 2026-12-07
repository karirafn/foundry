namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>Why a <see cref="Entities.DispatchPauseInterval"/> held dispatch: one per pause reason on the Dispatch Pause.</summary>
public enum DispatchPauseReason
{
    /// <summary>The operator's manual pause; it holds all dispatch.</summary>
    Operator,

    /// <summary>The usage-limit pause; it holds all dispatch.</summary>
    UsageLimit,

    /// <summary>A Host Pause; it holds only its provider host.</summary>
    Host,

    /// <summary>The Package Proxy Pause; it holds only repositories that declare Package Sources.</summary>
    PackageProxy,
}

internal static class DispatchPauseReasonTokens
{
    public const string Operator = "operator";
    public const string UsageLimit = "usage_limit";
    public const string Host = "host";
    public const string PackageProxy = "package_proxy";

    public static string ToToken(DispatchPauseReason reason) => reason switch
    {
        DispatchPauseReason.Operator => Operator,
        DispatchPauseReason.UsageLimit => UsageLimit,
        DispatchPauseReason.Host => Host,
        DispatchPauseReason.PackageProxy => PackageProxy,
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, null),
    };

    public static DispatchPauseReason FromToken(string token) => token switch
    {
        Operator => DispatchPauseReason.Operator,
        UsageLimit => DispatchPauseReason.UsageLimit,
        Host => DispatchPauseReason.Host,
        PackageProxy => DispatchPauseReason.PackageProxy,
        _ => throw new InvalidOperationException($"Unknown stored dispatch pause reason: {token}"),
    };
}
