---
reaches: non-functional
---

# Recover stranded starting runs via the failure bridge

## Context

`IssueClaimedHandler` commits a `StartingRun` row before it creates the branch, builds the container spec, or calls `StartAsync`.
Any death in that window — a Docker daemon crash, a host restart, or an `IssueClaimed` outbox message exhausting its retries and dead-lettering — leaves the run in `starting` and its issue in `in_progress` forever.
Nothing reads `StartingRun` rows for recovery: the startup reconcile loads `Set<ActiveRun>()` only, and the timeout watchdog keys off `StartedAt`, which only `ActiveRun` carries.
Recovery required editing `foundry.db` by hand.

A start now runs in `WorkerRunStarter`, off the outbox relay, and steps inside `starting` (Publisher prepare, the dependency scan) can each take up to 15 minutes. A fixed age threshold therefore also failed starts that were still progressing.

## Decision

A periodic sweep fails `StartingRun` rows that the live `WorkerRunStarter` does not own and that are older than a fixed threshold. A start the starter owns is bounded instead by a per-start deadline the starter enforces, after which it releases the run to the sweep. The existing failure bridge carries the issue the rest of the way.

`StartingRun.Fail(reason)` already raises `WorkerRunFailed` with `BranchName: null`, which `WorkerRunFailedHandler` already turns into `InProgressIssue.MarkFailed(...) → FailedIssue`, which `RetryIssue` already accepts and the dashboard already offers a Retry button for.
The sweep therefore adds one producer to a path that is already built and tested, rather than a new route through the state machine.

`InProgressIssue` keeps its forward-only shape — no `Requeue()`, no backward transition to `QueuedIssue` — and `RetryIssue` keeps rejecting `in_progress` with a conflict.

## Considered Options

**Add `InProgressIssue.Requeue() → QueuedIssue` and widen `RetryIssue` to accept `in_progress`.**
This is what the originating issue proposed.
Rejected: it duplicates a working path, and it opens a backward edge in a state machine whose forward-only shape is what makes its transitions checkable at compile time.
The set of retryable states is already triplicated (the handler switch, a hand-written error string, and the frontend's `RETRYABLE_STATES`), so widening it means editing three places to reach a state the bridge already reaches with none.

**Adopt the orphaned container into a reconstructed `ActiveRun`.**
Rejected: not available. `StartingRun` carries only `Id`, `IssueId`, and `CreatedAt`; `ActiveRun.FromStarting` needs `BranchName` and `MonitoredRepositoryId`, which live only in the in-memory dispatch payload that died with the handler.
Adoption would require persisting them on the `starting` row — a schema change well beyond the recovery this decision is about.

## Consequences

Recovery surfaces as a visible failure with a `start_interrupted` reason, not a silent requeue.
The operator sees that something went wrong; once the automatic retries are used up, the issue parks under "Needs attention" and the operator chooses to retry, following the precedent set by [ADR 0014](0014-remove-immediate-requeue-always-pause.md).
Auto-retry applies: the sweep fails a stale start as `start_interrupted`, whose automatic-retry schedule `TransientRetryService` honours, so an interrupted start retries twice before it parks.

Reversing this decision — adding the backward transition after all — costs more than adding it now would have, because the bridge path will by then be the documented and tested one.
That cost is accepted deliberately: the forward-only state machine is a property worth paying to keep.

## Revisions
- 2026-12-04 — The sweep skips starts the live starter owns; an owned start is bounded by a 2-hour start deadline (#1511)
- 2026-12-04 — A stale start fails as `start_interrupted`, which retries automatically (#1512)
