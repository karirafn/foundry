namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>Why a Dependency Scan tool failed.</summary>
public enum ScanFailureReason
{
    Restore,
    ToolError,
    MalformedOutput,
    Timeout,
}

/// <summary>
/// The <b>Scan Status</b> of one Dependency Scan tool, or of one commit it scanned: it scanned, nothing it audits
/// changed, there was nothing of its ecosystem to scan, or it failed for a <see cref="ScanFailureReason"/>.
/// </summary>
public abstract record ScanStatus
{
    private ScanStatus()
    {
    }

    public static ScanStatus Scanned { get; } = new ScannedStatus();

    public static ScanStatus Unchanged { get; } = new UnchangedStatus();

    public static ScanStatus NotApplicable { get; } = new NotApplicableStatus();

    public static ScanStatus Failed(ScanFailureReason reason) => new FailedStatus(reason);

    public sealed record ScannedStatus : ScanStatus;

    public sealed record UnchangedStatus : ScanStatus;

    public sealed record NotApplicableStatus : ScanStatus;

    public sealed record FailedStatus : ScanStatus
    {
        public FailedStatus(ScanFailureReason reason)
        {
            if (!Enum.IsDefined(reason))
            {
                throw new ArgumentOutOfRangeException(nameof(reason), reason, "Unknown scan failure reason.");
            }

            Reason = reason;
        }

        public ScanFailureReason Reason { get; }
    }
}
