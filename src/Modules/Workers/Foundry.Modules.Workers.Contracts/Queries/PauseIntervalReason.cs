namespace Foundry.Modules.Workers.Contracts.Queries;

/// <summary>Why a pause interval held dispatch, and so which issues it held.</summary>
public enum PauseIntervalReason
{
    /// <summary>The operator's manual pause; it holds all dispatch.</summary>
    Operator,

    /// <summary>The usage-limit pause; it holds all dispatch.</summary>
    UsageLimit,

    /// <summary>A provider host found unreachable; it holds only the repositories on that host.</summary>
    Host,

    /// <summary>The Package Source Proxy found unreachable; it holds only repositories that declare Package Sources.</summary>
    PackageProxy,
}
