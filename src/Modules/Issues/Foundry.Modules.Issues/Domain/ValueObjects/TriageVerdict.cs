using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Issues.Domain.ValueObjects;

/// <summary>
/// The verdict a triage run returned for an issue (ADR 0097): <see cref="Ready"/> to implement as written, or
/// <see cref="NeedsInput"/> with the questions a person must answer first, or <see cref="Blocked"/> by the open issues
/// that must land first. Each carries the kind triage judged, which decides the issue's kind only when no label does.
/// </summary>
public abstract record TriageVerdict
{
    private TriageVerdict(IssueKind kind, DateTimeOffset decidedAt)
    {
        ArgumentNullException.ThrowIfNull(kind);

        Kind = kind;
        DecidedAt = decidedAt;
    }

    public IssueKind Kind { get; }

    public DateTimeOffset DecidedAt { get; }

    public sealed record Ready : TriageVerdict
    {
        /// <param name="demand">Triage's judgment of the implement work; a verdict that carries none is demanding.</param>
        /// <param name="demandReason">Triage's one-line reason; empty or whitespace is stored as none.</param>
        /// <param name="screenshots">Whether the implement run owes pull request screenshots; a verdict that carries none owes none.</param>
        /// <param name="screenshotsReason">Triage's one-line reason; empty or whitespace is stored as none.</param>
        /// <param name="descriptionItems">
        /// What the implement run's pull request description must record, in triage's order; a verdict that carries none
        /// lists none.
        /// </param>
        public Ready(
            IssueKind kind,
            DateTimeOffset decidedAt,
            ImplementDemand demand = ImplementDemand.Demanding,
            string? demandReason = null,
            ScreenshotRequirement screenshots = ScreenshotRequirement.None,
            string? screenshotsReason = null,
            IReadOnlyList<string>? descriptionItems = null)
            : base(kind, decidedAt)
        {
            if (!Enum.IsDefined(demand))
            {
                throw new ArgumentOutOfRangeException(nameof(demand), demand, "Unknown implement demand.");
            }

            string? reason = string.IsNullOrWhiteSpace(demandReason) ? null : demandReason;

            if (reason?.Length > DemandReasonMaxLength)
            {
                throw new ArgumentException(
                    $"A ready triage verdict's demand reason may be at most {DemandReasonMaxLength} characters.",
                    nameof(demandReason));
            }

            if (!Enum.IsDefined(screenshots))
            {
                throw new ArgumentOutOfRangeException(nameof(screenshots), screenshots, "Unknown screenshot requirement.");
            }

            string? screenshotsWhy = string.IsNullOrWhiteSpace(screenshotsReason) ? null : screenshotsReason;

            if (screenshotsWhy?.Length > ScreenshotsReasonMaxLength)
            {
                throw new ArgumentException(
                    $"A ready triage verdict's screenshots reason may be at most {ScreenshotsReasonMaxLength} characters.",
                    nameof(screenshotsReason));
            }

            IReadOnlyList<string> items = descriptionItems ?? [];

            if (DescriptionItemsRejection(items) is string rejection)
            {
                throw new ArgumentException(rejection, nameof(descriptionItems));
            }

            Demand = demand;
            DemandReason = reason;
            Screenshots = screenshots;
            ScreenshotsReason = screenshotsWhy;
            DescriptionItems = [.. items];
        }

        /// <summary>The producer enforces the same cap, so both modules read the contract's value.</summary>
        public const int DemandReasonMaxLength = TriageResult.Ready.DemandReasonMaxLength;

        public ImplementDemand Demand { get; }

        public string? DemandReason { get; }

        /// <summary>The producer enforces the same cap, so both modules read the contract's value.</summary>
        public const int ScreenshotsReasonMaxLength = TriageResult.Ready.ScreenshotsReasonMaxLength;

        public ScreenshotRequirement Screenshots { get; }

        public string? ScreenshotsReason { get; }

        /// <summary>The producer enforces the same cap, so both modules read the contract's value.</summary>
        public const int MaxDescriptionItems = TriageResult.Ready.MaxDescriptionItems;

        /// <summary>The producer enforces the same cap, so both modules read the contract's value.</summary>
        public const int DescriptionItemMaxLength = TriageResult.Ready.DescriptionItemMaxLength;

        public IReadOnlyList<string> DescriptionItems { get; }

        public bool Equals(Ready? other) =>
            other is not null
            && Kind == other.Kind
            && DecidedAt == other.DecidedAt
            && Demand == other.Demand
            && DemandReason == other.DemandReason
            && Screenshots == other.Screenshots
            && ScreenshotsReason == other.ScreenshotsReason
            && DescriptionItems.SequenceEqual(other.DescriptionItems);

        public override int GetHashCode() =>
            HashCode.Combine(Kind, DecidedAt, Demand, DemandReason, Screenshots, ScreenshotsReason, DescriptionItems.Count);

        private static string? DescriptionItemsRejection(IReadOnlyList<string> items)
        {
            if (items.Count > MaxDescriptionItems)
            {
                return $"A ready triage verdict may list at most {MaxDescriptionItems} description items.";
            }

            if (items.Any(item => string.IsNullOrWhiteSpace(item) || item.IndexOfAny(['\r', '\n']) >= 0))
            {
                return "Every description item of a ready triage verdict must be one non-blank line.";
            }

            return items.Any(item => item.Length > DescriptionItemMaxLength)
                ? $"A description item may be at most {DescriptionItemMaxLength} characters."
                : null;
        }
    }

    public sealed record NeedsInput : TriageVerdict
    {
        public NeedsInput(IssueKind kind, IReadOnlyList<InputQuestion> questions, DateTimeOffset decidedAt)
            : base(kind, decidedAt)
        {
            ArgumentNullException.ThrowIfNull(questions);

            if (questions.Count == 0)
            {
                throw new ArgumentException("A needs-input triage verdict must carry at least one question.", nameof(questions));
            }

            Questions = [.. questions];
        }

        public IReadOnlyList<InputQuestion> Questions { get; }

        public bool Equals(NeedsInput? other) =>
            other is not null
            && Kind == other.Kind
            && DecidedAt == other.DecidedAt
            && Questions.SequenceEqual(other.Questions);

        public override int GetHashCode() => HashCode.Combine(Kind, DecidedAt, Questions.Count);
    }

    public sealed record Blocked : TriageVerdict
    {
        public Blocked(IssueKind kind, IReadOnlyList<TriageBlocker> blockers, DateTimeOffset decidedAt)
            : base(kind, decidedAt)
        {
            ArgumentNullException.ThrowIfNull(blockers);

            if (RejectionOf(blockers) is string rejection)
            {
                throw new ArgumentException(rejection, nameof(blockers));
            }

            BlockedBy = [.. blockers];
        }

        /// <summary>The producer enforces the same cap, so both modules read the contract's value.</summary>
        public const int MaxBlockers = TriageResult.Blocked.MaxBlockers;

        /// <summary>The longest reason a blocker may carry; the producer enforces the same cap.</summary>
        public const int ReasonMaxLength = TriageBlocker.ReasonMaxLength;

        /// <summary>
        /// Why <paramref name="blockers"/> cannot form a blocked verdict, or <c>null</c> when they can. An issue records
        /// at most <see cref="MaxBlockers"/> blockers, so a verdict naming more would promise links the issue
        /// never holds.
        /// </summary>
        public static string? RejectionOf(IReadOnlyList<TriageBlocker> blockers)
        {
            ArgumentNullException.ThrowIfNull(blockers);

            if (blockers.Count == 0)
            {
                return "A blocked triage verdict must name at least one blocker.";
            }

            if (blockers.Count > MaxBlockers)
            {
                return $"A blocked triage verdict may name at most {MaxBlockers} blockers.";
            }

            if (blockers.Select(b => b.IssueNumber).Distinct().Count() != blockers.Count)
            {
                return "A blocked triage verdict must name each blocker once.";
            }

            if (blockers.Any(b => string.IsNullOrWhiteSpace(b.Reason)))
            {
                return "Every blocker of a blocked triage verdict needs a reason.";
            }

            return blockers.Any(b => b.Reason.Length > ReasonMaxLength)
                ? $"A blocker's reason may be at most {ReasonMaxLength} characters."
                : null;
        }

        public IReadOnlyList<TriageBlocker> BlockedBy { get; }

        public string? ReasonFor(int issueNumber) =>
            BlockedBy
                .FirstOrDefault(b => b.IssueNumber == issueNumber)
                ?.Reason;

        public bool Equals(Blocked? other) =>
            other is not null
            && Kind == other.Kind
            && DecidedAt == other.DecidedAt
            && BlockedBy.SequenceEqual(other.BlockedBy);

        public override int GetHashCode() => HashCode.Combine(Kind, DecidedAt, BlockedBy.Count);
    }
}
