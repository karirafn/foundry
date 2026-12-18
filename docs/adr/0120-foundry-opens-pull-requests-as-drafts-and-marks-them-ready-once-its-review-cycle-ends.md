---
reaches: external-contract
---

# Foundry Opens Pull Requests as Drafts and Marks Them Ready Once Its Review Cycle Ends

## Context

Foundry's pull requests were visible to people as ready for review from the moment they opened, while Foundry's checks gate, checks-fix runs and machine review (ADRs 0077, 0113) were still running and could push further commits. Providers have a native draft state: GitHub requests no CODEOWNERS review on a draft and refuses to merge it; a GitLab draft merge request cannot be merged until the Draft flag is removed. Issues #592 and #641 rejected a draft as a failure marker; this uses it as a not-yet-reviewed marker.

## Decision

Foundry opens every pull request as a draft and marks it ready once, before the issue first reaches `ReviewIssue`: an issue whose current pull request is not yet marked ready enters `mark_ready_pending` instead, and reaches `ReviewIssue` only once the provider reads it non-draft. `MergePendingIssue` marks it ready before merging, as before.

- **Opening** — GitHub create sends `draft: true`; GitLab create prefixes the title with `Draft: `. There is no setting.
- **Marking ready is reconciled from observed state** — Monitoring's mark-ready step reads the pull request's draft state for each `mark_ready_pending` issue and marks it ready when it is a draft, then raises `MarkReadyResolved`. Entering `mark_ready_pending` raises `IssueEnteredMarkReadyPending`, which nudges the step at once; the scheduled poll is the backstop. Transient failures back off (30 s doubling, capped at 10 min); after 5 the issue fails open to `ReviewIssue` unmarked, the dashboard shows the pull request is still a draft, and the review pass keeps marking it ready as the backstop. `MergeStep` marks ready before merging and counts a failure as transient ([ADR 0105](0105-foundry-merges-pull-requests-itself-after-its-checks-gate.md)). An issue whose current pull request is already marked ready skips `mark_ready_pending`.
- **GitHub** marks ready with the GraphQL mutation `markPullRequestReadyForReview(pullRequestId)`. **GitLab** reads the merge request's title and removes only a leading `Draft:`, `[Draft]` or `(Draft)` prefix, so a person's title edits survive ([ADR 0100](0100-workers-hold-no-provider-credential-and-foundry-publishes.md)'s reasoning on the body).
- **A one-way latch tied to the pull request** — the issue records the URL it marked ready, so a new pull request after a fresh retry starts unmarked and a person's re-draft is never undone. `MergeStep` resolves `Skipped("draft")` to `review` for a re-drafted, already-marked pull request instead of attempting the merge.
- **Foundry never converts a pull request back to draft**, and a person's comment on a draft is actionable feedback as for any pull request ([ADR 0070](0070-any-human-comment-is-actionable-feedback.md)).

Rejected: event-driven marking from `IssueInReview` and `IssueMergePending` (a dead-lettered call strands the draft with only an operator exit, and the merge event can race the merge step); a boolean latch (a stale value is representable); re-drafting each cycle (repeats review requests and fights a person); a per-repository setting (no repository needs one; the failure is fail-open); a display gate that keeps `review` and hides "ready" until the latch is set (every consumer of `review` must remember the flag, and the draft time counts as the person's).

## Consequences

A repository whose CI skips draft pull requests reads `NoneDetected` while the pull request is a draft, skips the checks-fix loop and never auto-merges; its issues reach a person through `ReviewIssue`. A per-repository opt-out is the follow-up when one is needed.

## Revisions
- 2026-11-27 — entering review nudges the review pass, so marking ready no longer waits for the backstop poll (#1366)
- 2026-12-17 — an issue reaches review only once its pull request is marked ready, through `mark_ready_pending` (#1751)
