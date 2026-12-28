using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Issues.Domain.Entities;
using Foundry.Modules.Issues.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Workers.Contracts;

namespace Foundry.Modules.Issues.Features;

internal static class ClarificationMapping
{
    internal static List<ClarificationDetails> BuildClarificationDetails(Issue issue) =>
        [.. issue.Clarifications.Select(round => round switch
        {
            Clarification.Asked asked => new ClarificationDetails(
                asked.Questions,
                asked.Input is null ? null : [.. asked.Input.Parts.Select(part => BuildInputPartDetails(issue.Url, part))],
                asked.AskedAt,
                asked.AnsweredAt,
                BuildDecisionDetails(asked.Decisions),
                Feedback: null),
            Clarification.Decided decided => new ClarificationDetails(
                Questions: [],
                Input: null,
                AskedAt: decided.DecidedAt,
                AnsweredAt: null,
                BuildDecisionDetails(decided.Decisions),
                Feedback: null),
            Clarification.Requested requested => new ClarificationDetails(
                Questions: [],
                Input: null,
                AskedAt: requested.ReceivedAt,
                AnsweredAt: null,
                Decisions: [],
                new ClarificationFeedbackDetails(
                    [.. requested.Comments.Select(comment => new ReviewCommentDetails(comment.Body, comment.FilePath, comment.Line))],
                    requested.OmittedCommentCount)),
            _ => throw new InvalidOperationException($"Unknown clarification round {round.GetType().Name}."),
        })];

    internal static List<ClarificationDecisionDetails> BuildDecisionDetails(IReadOnlyList<TriageDecision> decisions) =>
        [.. decisions.Select(decision => new ClarificationDecisionDetails(
            decision.Question,
            decision.Decision,
            decision.Ground switch
            {
                TriageDecisionGround.SettledBusiness => ClarificationDecisionDetails.SettledBusinessGround,
                TriageDecisionGround.ImplementationDetail => ClarificationDecisionDetails.ImplementationDetailGround,
                _ => throw new InvalidOperationException($"Unknown triage decision ground {decision.Ground}."),
            },
            decision.Evidence))];

    internal static InputPartDetails BuildInputPartDetails(ProviderUrl issueUrl, InputPart part) =>
        part switch
        {
            InputPart.Comments comments => new InputPartDetails.Comments(comments.Text),
            InputPart.DescriptionEdited => new InputPartDetails.DescriptionEdited(),
            InputPart.BranchUpdated branchUpdated => new InputPartDetails.BranchUpdated(
                branchUpdated.FromSha,
                branchUpdated.ToSha,
                branchUpdated.FromSha is { } fromSha
                    ? ProviderWebUrl.Compare(issueUrl, fromSha, branchUpdated.ToSha)
                    : ProviderWebUrl.Commit(issueUrl, branchUpdated.ToSha)),
            InputPart.ContinuedWithoutAnswer => new InputPartDetails.ContinuedWithoutAnswer(),
            _ => throw new InvalidOperationException($"Unknown input part {part.GetType().Name}."),
        };
}
