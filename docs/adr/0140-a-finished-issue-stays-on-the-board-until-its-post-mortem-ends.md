---
reaches: module-contract
---

# A Finished Issue Stays on the Board Until Its Post-mortem Ends

## Context
A merged issue left the board at `completed`, and its post-mortem appeared later as a separate row, or not at all while queued. Rejected: holding it client-side (lost on reload) and a post-mortem issue state (moves `IssueFinished`, `CompletedAt` metrics and the screenshot-volume removal at `completed`).

## Decision
Issues serves `AwaitsPostmortem`, true while the issue's current terminal entry has a `requested`, `claimed` or `running` Postmortem record, or no record and `EnteredStateAt` is under 1 minute old (long enough for the outbox to deliver the decision on its first tick or a first retry; a later retry still writes the record, and the issue then shows as awaiting or holding its post-mortem again). The board list includes `completed` issues while it is true, and the dashboard announces "Completed" when it turns false. The Improvement module's record stays the source of the status.

## Revisions
- 2026-12-29 — the 1-minute window no longer covers the outbox's worst case, since failed deliveries back off for up to about 20 minutes (#1899)
