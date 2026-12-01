---
reaches: structure
---

# A Run May Be Dispatched for a Finished Issue Without Claiming It

## Context

Every run so far starts from `IssueClaimed`, which moves the issue into an in-progress state.
A postmortem reads an issue that has already finished and must not move it.
Rejected: reopening the issue to claim it, which would corrupt its history and trigger its lifecycle.

## Decision

A run request event other than `IssueClaimed` can start a run for a finished issue.
The run holds the issue's id and never changes the issue's state.
The run uses the same dispatch gates as any run: pause, session check, usage limits and slot limits.
A role declares in code whether its run claims its issue.
A run for a role with no issue, the `retrospective`, holds no issue id and records its subject kind.

## Revisions
- 2026-12-01 — A role may run with no issue (#1433)
