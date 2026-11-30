using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Domain.Entities.States;

/// <summary>
/// A run whose last publish attempt failed (ADR 0100). Under the retry cap it waits for its next attempt; once exhausted it
/// waits for an operator's Retry publish, keeping its Hand-off volume until the time to live discards it. Either way it
/// holds no Worker Slot (<see cref="WorkerRun.HoldsSlot"/>): its <c>claude</c> container has stopped.
/// </summary>
public sealed class PublishFailedRun : UnpublishedRun, IDiscardableRun
{
    // Private parameterless constructor for EF Core materialization.
    private PublishFailedRun()
    {
    }

    private PublishFailedRun(PublishingRun source)
        : base(source)
    {
    }

    /// <summary>Why the last attempt failed, as the Publisher or the provider reported it (redacted).</summary>
    public string PublishFailureReason { get; private set; } = string.Empty;

    public DateTimeOffset PublishFailedAt { get; private set; }

    /// <summary>When Foundry retries on its own; <see langword="null"/> once the retries are exhausted.</summary>
    public DateTimeOffset? NextPublishAttemptAt { get; private set; }

    public bool IsExhausted => NextPublishAttemptAt is null;

    /// <summary>
    /// The cause a due retry waits on while its repository cannot publish (a Publish Hold); <see langword="null"/> when
    /// nothing holds it. A held retry spends no attempt, and is released through <see cref="RetryPublish"/>.
    /// </summary>
    public PublishHeldBy? PublishHeldBy { get; private set; }

    internal static PublishFailedRun FromPublishing(
        PublishingRun publishing,
        int failedAttempts,
        string reason,
        DateTimeOffset failedAt,
        DateTimeOffset? nextAttemptAt,
        PublishHeldBy? heldBy = null)
    {
        PublishFailedRun failed = new(publishing)
        {
            PublishFailureReason = reason,
            PublishFailedAt = failedAt,
            NextPublishAttemptAt = nextAttemptAt,
            PublishHeldBy = heldBy,
        };
        failed.FailedPublishAttempts = failedAttempts;
        return failed;
    }

    public bool IsRetryDue(DateTimeOffset now) => NextPublishAttemptAt is { } next && next <= now;

    /// <summary>Records the cause a due retry is held by; returns whether it changed, so an unchanged hold is not saved.</summary>
    /// <remarks>Never once the retries are exhausted: that run waits for an operator, not for its repository.</remarks>
    public bool HoldBy(PublishHeldBy cause)
    {
        if (IsExhausted)
        {
            throw new InvalidOperationException($"Worker run '{Id.Value}' has exhausted its publish retries and is not held.");
        }

        if (PublishHeldBy == cause)
        {
            return false;
        }

        PublishHeldBy = cause;
        return true;
    }

    /// <summary>The scheduled retry is due: publish again, counting toward the cap.</summary>
    public PublishingRun RetryPublish(DateTimeOffset now)
    {
        if (!IsRetryDue(now))
        {
            throw new InvalidOperationException($"Worker run '{Id.Value}' has no publish retry due.");
        }

        return PublishingRun.FromPublishFailed(this, resetAttempts: false);
    }

    /// <summary>An operator asked to publish again after the retries were exhausted: a fresh set of attempts.</summary>
    public PublishingRun RequestRetry()
    {
        if (!IsExhausted)
        {
            throw new InvalidOperationException($"Worker run '{Id.Value}' is still retrying its publish.");
        }

        return PublishingRun.FromPublishFailed(this, resetAttempts: true);
    }

    public FailedRun Discard() => DiscardWith(new FailureReason.PublishExpired());

    /// <remarks>
    /// Only once the retries are exhausted, or while a Publish Hold keeps it waiting: otherwise the run is still
    /// publishing on its own.
    /// </remarks>
    public FailedRun DiscardOnRequest()
    {
        if (!IsExhausted && PublishHeldBy is null)
        {
            throw new InvalidOperationException($"Worker run '{Id.Value}' is still retrying its publish.");
        }

        return DiscardWith(new FailureReason.RunDiscarded());
    }

    /// <remarks>Even while retries remain: once the issue is closed, a later attempt would publish work nobody wants.</remarks>
    public FailedRun DiscardOnIssueClosed() => DiscardWith(new FailureReason.IssueClosed());

    /// <remarks>Even while retries remain: once the repository is removed, a later attempt would publish work nobody wants.</remarks>
    public FailedRun DiscardOnRepositoryRemoved() => DiscardWith(new FailureReason.RepositoryRemoved());
}
