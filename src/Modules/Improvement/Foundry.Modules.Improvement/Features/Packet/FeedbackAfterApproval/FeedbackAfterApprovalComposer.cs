using Foundry.Modules.Improvement.Domain.Packet;
using Foundry.Modules.Improvement.Domain.ValueObjects;
using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;

namespace Foundry.Modules.Improvement.Features.Packet.FeedbackAfterApproval;

/// <summary>
/// Links each review approval (Workers) to its issue's person review and review feedback (Issues) by issue id and time,
/// and reports the share of approvals that reached person review and were followed by a person's feedback (ADR 0132).
/// An approval owns the issue's log from its completion until the issue's next review run completes, so each feedback
/// links to the latest approval before it and each approval counts once.
/// </summary>
internal static class FeedbackAfterApprovalComposer
{
    private static readonly (string Key, Func<ReviewVerdictOutcome, bool> Includes)[] Outcomes =
    [
        ("approved", outcome => outcome == ReviewVerdictOutcome.Approved),
        ("approved_for_person", outcome => outcome == ReviewVerdictOutcome.ApprovedForPerson),
        ("all", _ => true),
    ];

    /// <param name="to">The window's end: a person review must have ended and feedback been given before it.</param>
    public static IReadOnlyList<MetricEntry> Compose(
        DateTimeOffset to,
        IReadOnlyList<ReviewApproval> approvals,
        IReadOnlyList<PersonReviewHistory> histories)
    {
        Dictionary<Guid, PersonReviewHistory> historyByIssue = histories.ToDictionary(h => h.IssueId.Value);
        List<(ReviewApproval Approval, Linked Linked)> linked =
        [
            .. approvals.Select(a => (a, Link(a, historyByIssue.GetValueOrDefault(a.IssueId), to))),
        ];

        List<MetricEntry> entries = [];
        foreach ((string key, Func<ReviewVerdictOutcome, bool> includes) in Outcomes)
        {
            List<(ReviewApproval Approval, Linked Linked)> outcome = [.. linked.Where(l => includes(l.Approval.Outcome))];
            int counted = outcome.Count(l => l.Linked is Linked.Clean or Linked.FollowedByFeedback);
            List<ReviewApproval> withFeedback = [.. outcome.Where(l => l.Linked == Linked.FollowedByFeedback).Select(l => l.Approval)];
            PacketEntryDefinition definition = ImprovementMetricIds.FeedbackAfterApproval(key);

            entries.Add(MetricsPacketBuilder.Entry(
                definition.Id,
                definition.Family,
                withFeedback.Count,
                counted,
                runIds: [.. withFeedback.OrderByDescending(a => a.CompletedAt).Select(a => a.RunId.Value).Take(MetricEntry.MaxRunIds)],
                unknownCount: outcome.Count(l => l.Linked == Linked.StillInReview),
                direction: definition.Direction));
        }

        return entries;
    }

    private static Linked Link(ReviewApproval approval, PersonReviewHistory? history, DateTimeOffset to)
    {
        DateTimeOffset end = approval.NextReviewCompletedAt is { } next && next < to ? next : to;

        // Stays before the next review (review, checks_pending, review again) all belong to the same approval.
        List<PersonReviewStay> stays = [.. history?.Stays.Where(s => s.EnteredAt >= approval.CompletedAt && s.EnteredAt < end) ?? []];
        if (stays.Count == 0)
        {
            return Linked.NoPersonReview;
        }

        if (history!.FeedbackAt.Any(f => f >= stays[0].EnteredAt && f < end))
        {
            return Linked.FollowedByFeedback;
        }

        return stays.Any(s => s.LeftAt is not { } left || left >= to) ? Linked.StillInReview : Linked.Clean;
    }

    private enum Linked
    {
        NoPersonReview,
        StillInReview,
        Clean,
        FollowedByFeedback,
    }
}
