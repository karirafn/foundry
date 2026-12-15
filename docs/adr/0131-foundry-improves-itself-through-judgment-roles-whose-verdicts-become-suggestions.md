---
reaches: structure
---

# Foundry Improves Itself Through Judgment Roles Whose Verdicts Become Suggestions

## Context

Nothing feeds run outcomes back into Foundry's roles, code or settings.
[ADR 0095](0095-worker-roles-ship-in-the-worker-image.md) says an improvement is a pull request the operator merges.
[ADR 0094](0094-code-decides-claude-judges-only-what-code-cannot.md) says code decides and Claude judges only what code cannot.
Rejected: a role that opens pull requests itself, which skips triage, implementation and review and lets transcript-derived text reach a change path.
Rejected: a list with no filing action, which leaves no record of what was acted on.

## Decision

Two Restricted roles judge: `postmortem` after a finished issue that had friction, and `retrospective` about weekly.
Each returns a schema-validated verdict.
Code computes every number a verdict may cite.
Code drops a suggestion without valid evidence, below benefit 3, or over the per-run limit.
Code stores suggestions, ranks them, and files an issue only when the operator presses Create issue.
A filed issue follows the normal triage, implement and review path.
Code measures whether a merged suggestion helped.
This amends ADR 0095: a proposed improvement is a Suggestion the operator files as an issue, and the change reaches Foundry through a pull request.
A suggestion opens only after vetting ([ADR 0144](0144-a-suggestion-opens-only-after-an-independent-vetting-run-upholds-it.md)).

## Revisions
- 2026-12-15 — A suggestion the operator files has been vetted: vetting sits between intake and `open` (ADR 0144)
