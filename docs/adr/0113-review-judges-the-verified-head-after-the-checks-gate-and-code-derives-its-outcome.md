---
reaches: structure
---

# Review Judges the Verified Head After the Checks Gate, and Code Derives Its Outcome

## Context

The `review` Worker Role, planned since [ADR 0094](0094-code-decides-claude-judges-only-what-code-cannot.md) and [ADR 0095](0095-worker-roles-ship-in-the-worker-image.md), judges whether an implementation pull request is correct and meets its issue.
It needed a place in the issue lifecycle, a verdict shape, and a way to feed the revision flow.
A review verdict describes one commit, the same property [ADR 0106](0106-a-checks-verdict-is-bound-to-the-head-commit-it-was-read-against.md) gives a checks verdict.
A `ReviewFeedback` revision sets `HasPersonFeedback`, which permanently stops automatic merging ([ADR 0105](0105-foundry-merges-pull-requests-itself-after-its-checks-gate.md)).
This decision also replaces [ADR 0097](0097-every-new-issue-is-triaged-before-dispatch.md)'s dispatch tier order.

## Decision

The review run happens after the checks gate, on the head the gate verified, and Claude returns assessments from which code derives the outcome.

- **Placement** — a `Passed` or `NoneDetected` checks outcome goes to `review_queued` when the repository's `ReviewPullRequests` toggle is on (default on).
  `StillFailing`, `Unfinished` and `Unreadable` go to `review` as before.
  The run reviews the gate's verified head, and the verdict records that commit.
- **Assessments, not an outcome** — the verdict carries `summary`, `findings[]` (`path`, `line?`, `severity: blocking | advisory`, `category`, `rule?`, `body`), a `dimensions` object (correctness, criteria, tests, security, quality, design, conventions; each answered `checked | not_applicable` with a note; code derives the recorded `clear | findings | not_applicable` status, `findings` whenever a finding has that category or, for `criteria`, a criterion is `unmet`), `criteria[]` and `tests`.
  The schema has no `outcome` field.
- **Code derives the outcome** — `changes_requested` when any finding is blocking, `tests.assessment` is `missing`, or a criterion is `unmet`.
  `approved_for_person` when a criterion is `not_verifiable` or the issue has no acceptance-criteria heading.
  `approved` otherwise.
  A criterion answered `covered_by_checks` counts as `met`, once code has rewritten it to `not_verifiable` when the checks gate did not pass ([ADR 0119](0119-review-criteria-can-be-covered-by-the-checks-gate-and-the-reviewer-reads-the-pull-request-description.md)).
- **Code adjusts the shape of the judgment** — when a verdict breaks a consistency rule, code applies a fixed fallback instead of rejecting the verdict.
  The rules: a blocking `quality`, `design` or `conventions` finding cites no valid rule (a numbered Principle line code validates against the role catalog, or a `{ file, quote }` repository convention); `criteria[]` misses, repeats or invents an `AC` id code extracted; or `coveringTests` names a path the changed-file classifier does not class as a test.
  The fallback drops what code cannot check, demotes an unbacked blocking finding to advisory, answers a missing criterion `not_verifiable`, and keeps the least favourable of repeated answers.
  Each fallback is recorded on the verdict as a Verdict Adjustment and shown in the PR comment and the Review pane.
  A verdict with any adjustment never derives `approved`, so it never merges without a person.
  Only a missing verdict, one that fails the schema, or a run with no supplied facts is `verdict_invalid`.
- **Routing** — `approved` goes to `merge_pending` when `MergeWhenChecksPass` is on, otherwise to `review`.
  `approved_for_person` always goes to `review`.
  `changes_requested` starts a revision with the new `RevisionTrigger.ReviewFindings` while `ReviewFixAttempts` (on the `Issue` base) is below 2 and the Diff gate has reverted no file since the last person-started round (`GateRevertedPaths` is empty), and goes to `review` otherwise, since no run can restore a reverted file.
  A person-triggered round resets the budget.
- **An approval carries across an unchanged change** — each verdict stores the zero-context patch-id of the reviewed diff (`git diff -U0 <merge-base>..<head> | git patch-id --stable`).
  When a later review's prepare step reports the same id as the issue's latest `approved` or `approved_for_person` verdict, code completes that review as carried, bound to the new head, without starting Claude, and routes as the original verdict did.
  A `changes_requested` verdict never carries.
- **A machine verdict is not person feedback** — a `ReviewFindings` revision leaves `HasPersonFeedback` unset, so automatic merging survives a review-driven fix.
- **Failure fails open to a person** — a transient failure retries from `ReviewFailedIssue` on a bounded cooldown.
  Any other failure, or an exhausted retry, goes to `review` with `ReviewOutcome.Skipped(reason)`.
  A failed review never reaches `merge_pending`.
- **Dispatch order** — Revision 0, Review 1, Continuation 2, Triage 3, Fresh 4.
- **Dispatch by verdict-only profile, never by role name** — the outcome resolver delegates restricted, branchless runs to a role-keyed resolver, as [ADR 0098](0098-judgment-roles-run-restricted-with-code-supplied-issue-content.md) requires of the entrypoint and container spec.
- **Principles** — the review role receives the same Principle Sections as `implement`, pinned equal by a test.

## Considered Options

- **Review before the post-run rebase**: rejected because the rebase moves the head at once, so the verdict would describe a commit that is no longer the pull request's head.
- **Review in parallel with the checks gate**: rejected because it needs a join state and a rule for which gate's fix run invalidates the other's verdict.
- **Claude returns the outcome, code cross-validates it**: rejected because every disagreement becomes a rerun, and the merge-blocking rule would live in a prompt instead of in tested code.
- **Map findings onto `ReviewComment` and reuse `ReviewFeedback`**: rejected because it sets `HasPersonFeedback` and records a machine verdict as a person's.
- **Re-review every new head**: rejected because each merge on a busy repository would send every pull request in [ADR 0111](0111-foundry-serializes-catch-up-rebases-for-pull-requests-it-merges.md)'s catch-up queue through another review of an unchanged change.
- **Skip review when the rebase reason is `CatchUp`**: rejected because a conflicting catch-up becomes a `RebaseConflict` revision that rewrites code, so the reason alone cannot tell whether the change changed.
- **Carry by the default patch-id**: rejected because its hunk context lines are hashed, so a clean rebase onto a default branch that changed near a hunk changes the id.
  A scratch spike showed the default id changing on a clean rebase while the `-U0` id stayed equal, and the `-U0` id changing after a hand-resolved conflict.
- **Fail closed into `ReviewFailedIssue` awaiting Retry or Skip**: rejected because its only exit would be a person, while the pull request is already green.
- **A separate security role**: rejected because it doubles runs per pull request and needs a join of two verdicts on one head; security is a skill inside the review role.
- **Reject the verdict as `verdict_invalid`** (the original decision): replaced because a rejection fails open as `Skipped` and discards every finding, including a blocking one that would have started a fix round.
  On 2026-11-30 this was 4 of 305 review runs, each with a usable verdict.
- **Rerun the reviewer with the rejection**: rejected because every disagreement becomes a rerun, and by the time the check runs the session is gone, so the rerun re-reviews from scratch.
- **Return the rejection to the live session**: rejected because the verdict is checked after the container and its session volume have been removed.
- **A cap per rule**: rejected because a single ceiling that every rule inherits stops a new rule from choosing the wrong cap.

## Consequences

- Taste cannot block a pull request: a finding without a rule code can check is advisory.
- A repository whose test layout the built-in classifier misreads gets a reviewer judgment on the test flag, not a hard failure.
- Every new review state joins the lists ADR 0097's Consequences name: `InFlightWorkerCountQuery`, `WorkerCapacityAvailableHandler.WorkerRunIdExistsAsync`, `IssueStateRegistry` and the EF discriminators, plus the closed-issue and closed-pull-request handlers.
- A rule added to the check must name its fallback, because there is no rejection path to add it to.
  An adjusted `changes_requested` starts a review fix round, bounded by `ReviewMaxFixRuns`.

## Revisions
- 2026-11-20 — The outcome derivation counts a `covered_by_checks` criterion as `met` when the checks gate passed ([ADR 0119](0119-review-criteria-can-be-covered-by-the-checks-gate-and-the-reviewer-reads-the-pull-request-description.md)).
- 2026-11-30 — A verdict that breaks a consistency rule is adjusted instead of rejected, and an adjusted verdict never derives Approved (#1404)
- 2026-12-04 — The reviewer answers each dimension `checked | not_applicable`; code derives the recorded `clear | findings | not_applicable` status from the findings, so a dimension can no longer disagree with them (#1518)
- 2026-12-11 — Dispatch order amended by [ADR 0141](0141-started-work-takes-slots-first-post-mortems-included.md): started work ranks first by `StartedAt`, post-mortems included, and the run-kind order applies to unstarted issues and equal starts (#1628)
- 2026-12-17 — A `changes_requested` review goes to `review` without a fix run while the Diff gate has reverted a file since the last person-started round (#1726)
