---
reaches: non-functional
---

# Statistics Read Gap-filled Metric Snapshots

## Context
Charting packet figures over time per request costs about 14 reads per bucket, and percentiles do not roll up from smaller buckets. Foundry runs only during working hours, so a scheduled job would miss its time. Rejected: per-request recompute; hand-written queries per chart.

## Decision
A minute after startup and hourly, a service stores `RecomputeAsync` for every finished UTC day and ISO week that has no snapshot. Point-in-time figures are stored only for the bucket during which they were observed: each run records them, and a bucket keeps its latest observation from inside its own range, else `no data`. The dashboard and the audit's trend read the snapshots; snapshots are kept without expiry.
