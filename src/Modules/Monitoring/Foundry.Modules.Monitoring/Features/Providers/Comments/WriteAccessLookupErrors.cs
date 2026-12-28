using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Features.Providers.Comments;

internal static class WriteAccessLookupErrors
{
    public const string VisibilityLookup = "the repository's visibility";
    public const string PermissionLookup = "a comment author's write access";

    /// <summary>
    /// A failed visibility or permission lookup. A transient provider failure stays transient so callers retry it;
    /// every other one is <see cref="ErrorKind.Unknown"/>, because a missing permission is not fixed by waiting.
    /// </summary>
    public static Error LookupFailed(string lookup, Error providerError, string? permissionHint = null)
    {
        string message = $"Reading {lookup} failed: {providerError.Message}";

        if (providerError.Kind is ErrorKind.Transient)
        {
            return new Error("Monitoring.WriteAccessLookupFailed", message) { Kind = ErrorKind.Transient };
        }

        return new Error(
            "Monitoring.WriteAccessLookupFailed",
            permissionHint is null ? message : $"{message} {permissionHint}");
    }
}
