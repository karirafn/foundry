---
reaches: structure
---

# Foundry Rebases a Mergeable Pull Request Before Marking It Ready

## Context

The post-run rebase ([ADR 0087](0087-foundry-rebases-worker-branches-through-the-publisher.md)) runs before the checks gate and the review, so a pull request whose default branch moved during that window reaches a person already behind and, on a fast-forward or semi-linear repository, unmergeable. [ADR 0087](0087-foundry-rebases-worker-branches-through-the-publisher.md) leaves pull requests waiting in review un-synced, and the catch-up queue ([ADR 0111](0111-foundry-serializes-catch-up-rebases-for-pull-requests-it-merges.md)) serves only pull requests Foundry merges itself. Rejected: re-syncing pull requests while they wait in review (a pipeline per sibling merge per waiting pull request, and the person chooses the merge order); entering review first and re-syncing from the review pass (it marks a behind pull request ready); rebasing only when the provider or the repository's merge policy demands it (GitLab's merge status is computed asynchronously and reads `unchecked`, and a cached policy is a second reader that can drift).

## Decision

A pull request about to enter review that a person can merge as it stands — a green or check-less verdict, and a review that approved, approved for a person, or failed open — first passes through `rebase_pending` with reason `BeforeReady`, through the existing rebase step, whatever the repository's merge policy; `RebaseAfterRun` is the switch. Up to date, it enters review unchanged; rebased, it re-runs the checks gate and its approval is carried when the patch-id is unchanged; conflicting, it takes the existing `RebaseConflict` path. Every attempt that is not up to date uses one of three rounds, which only new code from review findings, a checks fix or a person resets; past the cap the step only reads whether the branch is behind and the pull request enters review, badged `fell-behind` when it is. The pull request is marked ready ([ADR 0120](0120-foundry-opens-pull-requests-as-drafts-and-marks-them-ready-once-its-review-cycle-ends.md)) only on entering review, so a person is notified only of an up-to-date branch, except at the cap.

## Consequences

- One extra pipeline per behind handoff, at most three per episode; a repository that merges behind branches pays it with no mergeability gain.
- A pull request that falls merely behind while waiting in review is still not re-synced. One that conflicts with the default branch is checked without a push on each default-branch push, oldest first, and the first conflicting one gets a conflict-fix revision, one per repository at a time, held until that pull request merges, closes or leaves review for any reason other than its own fix. `RebaseAfterRun` off disables the check.
- The Publisher rebase (ADR 0087) serves `BeforeReady` beside `AfterRun` and `CatchUp`; a check-only pass reads only whether the branch is behind and runs no Publisher.

## Revisions
- 2026-11-30 — The rebase step rebases through the Publisher instead of the provider, and a check-only pass reads the branch with `IsAncestorAsync` (ADR 0087)
- 2026-12-15 — A conflicting pull request waiting in review gets a conflict-fix revision, serialized per repository (#1688)
