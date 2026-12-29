using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Features.Providers.Comments;

/// <summary>Provider-neutral errors for <see cref="IIssueProvider.GetIssueContentAsync"/>.</summary>
internal static class IssueContentErrors
{
    public const string NotSupportedCode = "IssueContent.NotSupported";

    public static Error NotSupported() =>
        new(NotSupportedCode, "This provider does not support reading an issue's content.");

    public const string TextNotAcceptedCode = "IssueContent.TextNotAccepted";

    /// <summary>The issue's title and description were not written or accepted by someone with write access.</summary>
    public static Error TextNotAccepted() =>
        new(
            TextNotAcceptedCode,
            "The issue text was last written by someone without write access. Edit the issue as someone with write access, then retry.");
}
