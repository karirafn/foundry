---
reaches: non-functional
---

# A Person Can Allow a File the Diff Gate Reverted

## Context

The Diff gate ([ADR 0100](0100-workers-hold-no-provider-credential-and-foundry-publishes.md)) reverts every file a run adds or changes that git detects as binary or that is larger than 5 MiB, because nobody can review such a file as a diff. A forward commit does the revert, so the run's bytes stay in the pushed branch history. An issue that needs such a file (a font, an image) could not be finished by Foundry: each run's copy was reverted again, and a person had to fetch and commit the file by hand (karirafn/ruvarr#503).

## Decision

A person can allow reverted files from the issue page while the issue waits in `review` with an open pull request, and the Publisher restores exactly those bytes from the branch history.

- **What the person sees** — each reverted file's path, reason, size, sha256 and a provider link to it at the run commit. The Publisher reports the git blob id, sha256, mode, the blob it restored the path to, and the run commit for each file it reverts.
- **One request, one push** — the person ticks files and confirms an acknowledgement; one code-authored commit restores them, listing each path with its sha256. Unticked files stay reverted.
- **Restore mode** — a run-less Publisher mode (as [ADR 0087](0087-foundry-rebases-worker-branches-through-the-publisher.md)) fetches the branch and checks, per file, that the blob id is reachable, its sha256 matches, and the path still holds the content the gate restored. Any failed check pushes nothing and names each file's reason (`blob_unreachable`, `path_changed`, `stale_head`). The push carries a lease on the head the person saw and is never retried.
- **No new network access** — the bytes come only from the branch the Publisher already fetches; the Publisher gains no other destination.
- **No new issue state** — Workers keeps one pending restore per issue. A successful push moves the pull request head, and the existing head-moved path returns the issue to the checks gate with fresh fix budgets. Allowing a file is not person feedback, so the pull request can still merge itself after review ([ADR 0113](0113-review-judges-the-verified-head-after-the-checks-gate-and-code-derives-its-outcome.md)).

## Considered Options

- **Pin path and sha256 in the issue; the gate lets a matching blob through** — rejected: the author must know the hash before work starts, and with worker egress restricted a run has no way to fetch the file.
- **Pin URL and sha256; the Publisher downloads the file** — rejected: the token-holding container would gain outbound access to arbitrary hosts.
- **Defer until reverts a person must restore become frequent** (7 of 2,894 runs reverted a file from 2026-11-20 to 2026-12-17, 2 of them needed) — rejected by the operator.
- **Allow each file with its own push** — rejected: each push restarts checks and review.
- **A dedicated restore-pending issue state** — rejected: the head-moved path already carries success, and the state would join every in-flight list for a step only a person in `review` starts.

## Consequences

- A person's acknowledgement, not review, is the gate for an allowed file's content; the restore commit records what was allowed.
- A force-push that drops the run commit makes its files unrestorable (`blob_unreachable`).
- The provider link can 404 after a Foundry rebase rewrites the run commit; the sha256 still identifies the bytes.
