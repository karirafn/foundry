namespace Foundry.Modules.Improvement.Domain.ValueObjects;

/// <summary>Where the operator's request to file a suggestion as an issue stands.</summary>
internal enum FilingStatus
{
    Requested,
    Filed,

    /// <summary>The issue exists, but the provider dropped the trigger label, so Foundry does not pick it up yet.</summary>
    FiledWithoutTriggerLabel,

    /// <summary>The provider refused the issue; the suggestion stays open and may be filed again.</summary>
    Failed,
}

internal static class FilingStatusTokens
{
    public static TokenTable<FilingStatus> Table { get; } = new(
        ("requested", FilingStatus.Requested),
        ("filed", FilingStatus.Filed),
        ("filed_without_trigger_label", FilingStatus.FiledWithoutTriggerLabel),
        ("failed", FilingStatus.Failed));
}
