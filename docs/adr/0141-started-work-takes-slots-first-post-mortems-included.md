---
reaches: module-contract
---

# Started Work Takes Slots First, Post-mortems Included

## Context
Dispatch ranked queued runs by kind (revision, review, continuation, triage, fresh), so a triaged issue's implement waited behind every new triage, and a post-mortem only got a slot no issue claimed, waiting up to days. Rejected: post-mortems after all issue work; keeping kind rank first with start time inside each kind; Workers ordering post-mortems without the per-repository limits.

## Decision
Slots go to started work first, in order of the issue's `StartedAt` (its first claim of any run), and that includes post-mortems, whose waiting rows Workers exposes to the Issues selector, which grants the winner. Unstarted issues follow by (TierRank, Position, IssueNumber, Id), and audits take what no one claims. The per-repository limit still defers any candidate. A revision answering a person can wait behind an earlier-started review: finishing started work first is the deliberate trade. Amends [ADR 0113](0113-review-judges-the-verified-head-after-the-checks-gate-and-code-derives-its-outcome.md)'s dispatch order.
