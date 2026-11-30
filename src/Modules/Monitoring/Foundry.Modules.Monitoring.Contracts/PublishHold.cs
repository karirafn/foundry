namespace Foundry.Modules.Monitoring.Contracts;

/// <summary>Why a repository cannot publish a run's work right now, so its publish waits without spending an attempt.</summary>
public enum PublishHold
{
    None = 0,

    /// <summary>The covering account's token is Invalid, Unreadable or Absent, or no account covers the repository.</summary>
    TokenUnusable = 1,

    /// <summary>The provider refused the token when a run used it, and the write probe has not confirmed it since.</summary>
    WriteAccessRefused = 2,

    /// <summary>The write probe found the token lacking a permission Foundry needs, or holding one it must not.</summary>
    WriteAccessDenied = 3,
}
