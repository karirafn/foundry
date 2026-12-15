---
reaches: structure
---

# A Suggestion Opens Only After an Independent Vetting Run Upholds It

## Context

[ADR 0131](0131-foundry-improves-itself-through-judgment-roles-whose-verdicts-become-suggestions.md) has a person file a suggestion as an issue, but nothing checks the suggestion first. A postmortem proposes changes to Foundry without Foundry's source (every postmortem run supplies none), and a retrospective that does hold the source still endorsed a suggestion whose premise was false: the Publisher's Prepare fetches the default branch with the token and the worker clones from that bundle, so no worker credential is needed. A person caught it by reading. An author does not check its own claims, so the check belongs to a separate run.

## Decision

Every new or re-raised suggestion enters state `Vetting` and opens only when a separate, read-only `vetting` role run upholds it. Code owns every transition ([ADR 0094](0094-code-decides-claude-judges-only-what-code-cannot.md)); the run returns a schema-validated verdict.

- **Sources** — Foundry's source and decision records always, plus the target repository's default branch when the suggestion targets one, from one Publisher `audit` run.
- **Verdicts** — `holds` opens it. `rework` stores a new version and a fresh vetting run vets it, with no sight of earlier versions or reasons. `dismiss` dismisses it with the reason. A third failing verdict dismisses it. At most 2 reworks.
- **Target** — a rework may switch the target between Foundry and the repository the cited runs belong to; code resolves the repository from the evidence.
- **Input** — dismissals by a person and `closed_unmerged` suggestions stand for what the operator does not want. A vetter's own dismissals never do.
- **Failure** — a failed run retries within a budget of 3; a pause, usage limit or Docker outage spends none. A spent budget leaves the suggestion in `Vetting`, badged, with a Retry action. It never opens unvetted.
- **Versions** — every version, with the vetter's reason and run, is kept.

## Considered Options

**The author checks its own claim, given the source** — rejected: the retrospective with the source endorsed the false premise.

**Triage after filing** — rejected: it runs after the operator has spent attention on filing.

**Open with a pending flag, or fail open** — rejected: a person could file an unvetted suggestion.

**Withdraw a failing suggestion automatically** — rejected: a vetter verdict on a half-correct suggestion discarded its valid half; a rework keeps it.

## Consequences

- About two runs per suggestion (about $1), taking idle slots.
- `Open` means vetted; the migration that routes existing `Open` suggestions through vetting lands with the switch-over.

## Revisions
- 2026-12-15 — Vetting inserted between intake and `Open` (ADR 0131 amended: a suggestion the operator files has been vetted)
