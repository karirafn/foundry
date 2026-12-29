---
reaches: non-functional
---

# Workers Hold No Provider Credential; Foundry Publishes Their Work

## Context

Implementation workers receive the account PAT as `GIT_PAT` for the clone and as `GH_TOKEN`/`GITLAB_TOKEN` for the whole run, and the agent pushes, opens the pull request, reads the issue, watches CI and fetches CI logs itself. The branch, force-push, comment and CI/CD-file rules exist only as prompt text (`SafetyPreamble`) and per-tool deny globs, so a prompt injection in issue or repository content holds a credential that reaches every repository the PAT can write. [ADR 0094](0094-code-decides-claude-judges-only-what-code-cannot.md) assigns every provider side effect to code; agent-driven publishing was the largest remaining exception. [ADR 0098](0098-judgment-roles-run-restricted-with-code-supplied-issue-content.md) already removed the token from restricted roles but kept a clone-then-unset of `GIT_PAT` inside the worker.

## Decision

No worker container spec contains a provider credential, for any role. A model-free **Publisher** container holds the PAT for one run and performs every git transfer with the provider:

- **Hand-off by bundle only** — each run gets a per-run **Hand-off volume** holding only the files code writes there: `in/base.bundle`, `in/review/diff.patch`, `in/audit/*.json`, `in/source.bundle`, `out/run.bundle` and `out/screenshots/<name>.png`. Publish reads from `out/` only `run.bundle` and the screenshot files the verdict lists, both as data ([ADR 0136](0136-screenshots-reach-a-pull-request-through-the-providers-upload-endpoints-sent-by-the-publisher.md)). After a published result, Publish writes the attached screenshot files to the issue's per-issue screenshot volume (`foundry-screenshots-<issueId>`), which a review run mounts read-only. In **Prepare** mode the Publisher fetches the default branch (and the existing branch for revisions) into a fresh repository and writes the base bundle. The worker entrypoint clones from it into its own anonymous `/workspace` and resets `origin` to a credential-less URL. When `claude` exits, or on `SIGTERM` at a timeout, the entrypoint commits any uncommitted non-ignored changes and writes the **Run bundle** of the run's own commits, `tip --not <base> <D>`, where `D` is the default-branch head recorded at Prepare, so commits the run pulled in from the default branch are never rewritten ([ADR 0101](0101-worker-branches-catch-up-by-rebase-and-foundry-pushes-with-a-lease.md)).
- **The token holder never runs git in agent-written state** — hooks, `core.fsmonitor`, `url.*.insteadOf` and credential helpers in an agent-written `.git` would execute or redirect with the PAT present. In **Publish** mode the Publisher starts from a fresh repository with safe configuration, fetches the base from the remote and the Run bundle on top, rewrites author and committer to the account identity, runs the **Diff gate**, and pushes to the branch Foundry chose: a tip that descends from the base fast-forward, and a rebased tip with a lease on the base ([ADR 0101](0101-worker-branches-catch-up-by-rebase-and-foundry-pushes-with-a-lease.md)). A diverged remote branch under a fast-forward tip is merged by code; a conflicting merge, or any divergence under a rebased tip, pushes the run tip to a side branch and moves the issue to Needs attention.
- **Diff gate** — a detected provider-pattern secret blocks the push (nothing reaches the remote; Needs attention); a generic-pattern match is published and listed in the pull request ([ADR 0107](0107-generic-secret-patterns-are-published-for-review.md)). Oversized and binary files are reverted by a code-authored commit and listed in the pull request. CI/CD files are published like any other file; human review is the gate, and Foundry never merges a pull request that changes them itself ([ADR 0105](0105-foundry-merges-pull-requests-itself-after-its-checks-gate.md)).
- **Pull request owned by code** — the implement verdict carries `pullRequest: { summary, body }`. Code builds the title and appends `Closes #N`. Later runs post one summary comment each, whose ID is recorded in a posted-comment registry that the review-feedback reader skips. A later run also replaces the body with its own description when the live body still hashes to the body Foundry last wrote (SHA-256 of the body with `\r\n` normalized to `\n` and trailing whitespace trimmed, recorded on the run that wrote it); an edited body is never replaced. The reviewer reads the live body for criteria about the description ([ADR 0119](0119-review-criteria-can-be-covered-by-the-checks-gate-and-the-reviewer-reads-the-pull-request-description.md)), so the body must be able to follow the work.
- **Run lifecycle** — publishing is a phase of the worker run (`Running → Publishing → Completed`, with `PublishFailed` retried with backoff, then Needs attention, with a TTL backstop on the Hand-off volume). While the run's repository cannot publish — its host paused, its covering account's token unusable, or its write probe `Unknown(AccessRefused)` or `Denied` (Monitoring's `PublishHold`) — a due publish waits without spending an attempt and resumes when the hold clears; the TTL still bounds it. `WorkerRunCompleted` carries the publish facts. Failed runs publish to the branch without opening a pull request, so a Continuation resumes from the branch.
- **Provider reads move to code** — issue body and comments are supplied at dispatch, failing-job log tails are supplied in `FailedChecks` revision prompts, and the in-run CI watch loop is removed.
- **Image** — the Publisher runs a minimal image (digest-pinned official `alpine` plus `git`, and `curl` for screenshot uploads) built by Foundry's startup image build, so the token-holding container ships no `claude` binary and no repository toolchain.

## Considered Options

- **Keep the token and deny `git push`/`gh` through managed settings** — rejected: a Bash indirection bypasses per-tool rules, and the token stays readable in the container.
- **Push from the Foundry host process** — rejected: it requires git on the host, temporary clone directories, and a tar upload of the clone into each worker.
- **A named workspace volume shared by Prepare, the worker and Publish** — rejected: the token holder would mount the agent-written repository, so the no-git-in-agent-state rule would rest on review rather than structure.
- **Reuse the worker image for the Publisher** — rejected: the token would sit beside `claude` and the full toolchain.
- **A pinned third-party git image** — rejected: an unassessed community image would hold the PAT.
- **The PR text as a separate Markdown file** — rejected for a schema-validated verdict field.
- **Overwrite the PR body on every run** — rejected: it discards reviewer edits. Replacing it only while it is unchanged since Foundry wrote it keeps the edits and lets the description follow the work.
- **Block or flag CI/CD file changes** — rejected by the operator in favour of human review; the `BlockCiCdEdits` deny globs are removed.

## Consequences

- A changed workflow file runs with repository secrets on the first push, before review, because Foundry pushes same-repository branches (GitHub runs `pull_request` workflows from the merge commit and withholds secrets only from forks). Provider-side protected variables or environments are the mitigation.
- While Claude runs, the entrypoint writes a checkpoint Run bundle every 10 minutes from a snapshot that leaves the agent's index and branch alone. A hard kill (OOM, `SIGKILL`, a host crash) therefore loses the work since the last checkpoint, and Publish pushes that checkpoint like any other Run bundle.
- Each red CI check costs a container round-trip; the issue-level cap stays at two fix revisions.
- The live per-tick branch commit count is removed; the count is set from the publish facts.
- A crash between posting a summary comment and recording its ID leaves one unregistered comment, causing at most one spurious revision.
- With no provider token in the worker, provider egress can be blocked entirely (network isolation).

## Revisions
- 2026-11-10 — The Run bundle range becomes `tip --not <base> <D>` (the `<base>..HEAD` range was wrong from the start, since it swept in and rewrote default-branch commits), and a rebased tip is pushed with a lease and never merged on divergence ([ADR 0101](0101-worker-branches-catch-up-by-rebase-and-foundry-pushes-with-a-lease.md)).
- 2026-11-14 — A detected secret blocks the push only for provider patterns; a generic-pattern match is published and listed in the pull request ([ADR 0107](0107-generic-secret-patterns-are-published-for-review.md)).
- 2026-11-27 — A later run replaces the pull request body while it is unchanged since Foundry wrote it (#1357)
- 2026-11-30 — Publishes are held while the repository cannot publish (#942)
- 2026-12-04 — Publish also reads the verdict's listed screenshot files, as data (ADR 0136)
- 2026-12-04 — Publish copies attached screenshots to a per-issue volume the review run mounts read-only (#1496)
- 2026-12-17 — A person can allow a reverted file, restored from branch history by the Publisher ([ADR 0145](0145-a-person-can-allow-a-file-the-diff-gate-reverted.md))
- 2026-12-28 — The merge step enforces human review of CI/CD files (#1866).
- 2026-12-29 — The entrypoint checkpoints the Run bundle, so a hard kill no longer loses the whole run (#1896).
