---
reaches: hidden-invariant
---
# Issue Transitions Are Logged From the New State, in the Same Transaction

## Context

Nothing durably recorded an issue's transitions: state-change domain events carry only ids, and `outbox_messages` is pruned.
The issue Timeline (`GET /api/issues/{id}/timeline`) and the retrospective role's run selection both need per-issue history with causes (revision trigger, failure category, checks outcome).
Rejected: a projection over `IIssueStateChanged` events, which carry no cause.
Also rejected: durations from `WorkerRun` alone, which leave code-run steps blank.
Also rejected: leaving history to the retrospective role, which would create a second store of the same transitions.

## Decision

Every added `Issue` entity writes one `issue_step_transitions` row in the same transaction: lifecycle step, state, round, entered at, cause, the causing worker run's id (nullable) and an actor (`system`, `operator` or `person`).
The handler that makes a transition supplies the run and actor on the new state; the issue does not persist them.
Each state type declares its cause, so a new state cannot compile without one.
Detection is covered because the row is written from any added issue, not from `TransitionAsync` alone.
Rows are kept for the issue's lifetime and are not pruned with the outbox.

## Consequences

Every write path into the issues table produces history, whether or not its caller knows about the log.
The retrospective role selects runs from structured rows rather than transcripts.
The table has no foreign key to the issues table, because each transition removes and re-adds the issue row under one id.
The run id has no foreign key either, so a deleted run's id stays as recorded.
Rows written before the run id and actor were recorded read both as unknown (null).

## Revisions
- 2026-12-01 — Transition rows carry the causing run's id and an actor (#1422)
- 2026-12-17 — The issue Timeline, not the pane's step timeline, reads the log (#1720)
