---
reaches: module-contract
---

# A Reviewer May Answer a Criterion Met from a Quoted Pipeline Job Log

## Context

[ADR 0119](0119-review-criteria-can-be-covered-by-the-checks-gate-and-the-reviewer-reads-the-pull-request-description.md) lets a criterion whose whole claim is "CI passes" be delegated to the checks gate, and has every other criterion judged from the diff.
A criterion about a pipeline job's result or a string its log must hold could not be judged from the diff, so it came back `not_verifiable` and needed a person, even though the gate had already waited on that pipeline.
Neither review nor revision runs were given the pipeline itself.

## Decision

Dispatch reads the pull request's CI pipeline live and supplies it to review and revision runs as input. A reviewer may answer a criterion `met` from it only by quoting a job's log, and code checks the quote.

- **What is read** — the pipeline's page, its commit, and every job's name, status and page, from one job listing.
  GitLab: the merge request's head pipeline, and its page. GitHub: the Actions jobs of every workflow run on the head commit, and the pull request's checks page.
  The last 256 KiB of a job's log, read with `JobLogTailReader`, is its excerpt; at most 20 excerpts are read per pipeline, failed jobs first and then in pipeline order, and every other job is listed as omitted.
- **When it is read** — at dispatch, never persisted at the gate.
  A review reads it only when the checks gate passed, for the reviewed commit; a head pipeline on another commit is not that commit's pipeline.
  A revision reads it at the pull request's current head, except a revision on failed checks, which already reads the failing jobs' logs.
  When the read fails, the input says so and the run proceeds.
- **How it reaches the run** — as files ([ADR 0138](0138-growable-container-input-travels-as-files.md)): `pipeline.json` and one excerpt file per read log under `/handoff/in/review/pipeline/` for a review and `/handoff/in/pipeline/` for a revision.
  The prompt shows the pipeline's page and an XML-encoded table of the jobs.
  Excerpts are plain text: terminal escape sequences are removed and carriage returns become line breaks.
- **The review facts record it until the run ends** — `SuppliedReviewFacts` carries the pipeline, excerpts included, so the verdict is checked against what the run was given, also after a host restart.
  When the run completes or fails, the excerpt text is dropped and each such job's log reads `discarded`. The quoted line stays in the recorded verdict's `pipelineEvidence`.
- **Quoted evidence** — a criterion answer may carry `pipelineEvidence`: a job's name as listed and one line quoted verbatim from its excerpt.
  After the run, code records a `met` answer with `pipelineEvidence` `not_verifiable` when no job of that name has an excerpt containing the quote, and records the rewrite as a Verdict Adjustment.
  An answer of any other status keeps its status.
- **Revision description** — a revision may cite the pipeline's page and job results in its pull request description.

## Considered Options

- **The reviewer marks such a criterion `met` from the logs with no code check**: rejected because a misread log would approve without a person, the prompt-only judgment [ADR 0113](0113-review-judges-the-verified-head-after-the-checks-gate-and-code-derives-its-outcome.md) and ADR 0119 rejected.
- **Logs are context only and such criteria stay `not_verifiable`**: rejected because it leaves the criteria that blocked review needing a person.
- **Record the pipeline on `ChecksOutcome.Passed` at the gate**: rejected because it stores excerpts on the issue for runs that may never need them, and needs a migration; reading at dispatch keeps the data bound to the reviewed commit.
- **Read each job's whole log**: rejected because a log can run to hundreds of megabytes and every passed pipeline would cost a full download per job; summaries usually sit at the end.

## Consequences

- A running review's stored facts can hold up to 20 × 256 KiB of excerpts. A finished one holds none, so a finished run's quote can no longer be checked again.
- A string a criterion searches for that sits before a job's last 256 KiB cannot be quoted; such a criterion comes back `not_verifiable`.
- A worker image whose schema offers `pipelineEvidence` must not run against an API that does not parse it, so the API parses it before any image offers it.

## Revisions
- 2026-12-29 — Excerpt text is dropped from the stored facts when the run ends (#1888).
