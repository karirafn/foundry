---
reaches: structure
---

# Foundry Rebases Worker Branches Through the Publisher

## Context

A worker exits with its branch based on the default branch at clone time, and a pull request keeps falling behind while it waits for its checks gate, its merge ([ADR 0111](0111-foundry-serializes-catch-up-rebases-for-pull-requests-it-merges.md)) or its handoff to review ([ADR 0128](0128-foundry-rebases-a-mergeable-pull-request-before-marking-it-ready.md)). The agent must not catch up by force-pushing ([ADR 0101](0101-worker-branches-catch-up-by-rebase-and-foundry-pushes-with-a-lease.md)). Until #825 Foundry used each provider's server-side rebase (GitHub `updatePullRequestBranch` with `REBASE`, GitLab `PUT …/merge_requests/:iid/rebase`): two string-typed error contracts, an asynchronous landing wait, and no expected-head guard on GitLab.

## Decision

Foundry, never the agent, rebases a pull request's branch onto the default branch with git, in the Publisher's run-less rebase mode ([ADR 0100](0100-workers-hold-no-provider-credential-and-foundry-publishes.md)).

- **Lifecycle state** — the issue waits in `RebasePendingIssue` with reason `AfterRun`, `CatchUp` or `BeforeReady`, and leaves it only on a resolved outcome, so no checks verdict is read against a pre-rebase head.
- **Behind** — `IIssueProvider.IsAncestorAsync(slug, "HEAD", branch)` decides; an up-to-date branch resolves `UpToDate` with no Publisher run, and a check-only `BeforeReady` pass reads only this.
- **Off the monitoring loop** — Monitoring's rebase step asks the Workers Branch Rebaser through `IBranchRebaser`, which runs the Publisher concurrently and raises `BranchRebaseCompleted` with a typed `BranchRebaseOutcome`. A request lost to a restart is re-sent by the step's backstop, and a repeated request is a no-op.
- **Rebase and push** — `git rebase` in a worktree, which linearises the branch; the result is pushed with `--force-with-lease` on the head the Publisher fetched. A branch that moved meanwhile resolves `stale-head` and is retried up to three times; a branch protected from force pushes resolves `Skipped(force-push-protected)`. No side branch: a rebase carries no new work to preserve.
- **Fail open** — a transient failure retries within a budget of five; a paused provider host or unavailable Docker holds the request and spends none of it.
- **Conflicts** — a conflict dispatches a `RebaseConflict` revision, in which the agent rebases onto `origin/HEAD` and Foundry pushes with a lease (ADR 0101); a counter of consecutive conflicts (cap 2, reset by any successful sync) bounds the loop.
- **Opt-out** — the per-repository `RebaseAfterRun` switch governs every Foundry branch rewrite; off, the step resolves `Disabled`.

## Considered Options

**The provider's server-side rebase** — rejected (#825): two provider error contracts told apart by message text, an asynchronous landing wait, and no head guard on GitLab.

**Rebase inside Publish** — rejected: `CatchUp` and `BeforeReady` rebases have no worker run, and Publish needs one.

**`git replay` in the bare scratch repository** — rejected: experimental, and it refuses a branch holding a merge commit, which Publish itself writes when the branch moved during a run.

**A synchronous Publisher call from the monitoring loop** — rejected: a Publisher fetch takes tens of seconds and would stall every repository's webhook nudges.

**Instruct the agent, or allow it `--force-with-lease`** — rejected: a prefix deny rule cannot scope a force push to the agent's own branch.

## Consequences

- Rebases need Docker; an outage leaves the pull request in `rebase_pending` until it clears.
- Every rebase pushes a new head, so CI runs again on it.
- A merge commit on the branch is dropped; a conflict resolution it carried conflicts again and dispatches a `RebaseConflict` revision.
- Pull requests waiting in `review` are not re-synced unless they conflict (ADR 0128).

## Revisions
- 2026-11-10 — A rebase conflict is resolved by rebasing, not by a merge commit; Foundry pushes the rewritten branch with a lease (ADR 0101)
- 2026-11-14 — A pull request whose merge the provider refuses for being behind is rebased through a serialized catch-up queue (ADR 0111)
- 2026-11-26 — A pull request a person could merge is rebased before it is marked ready (ADR 0128)
- 2026-11-30 — The Publisher rebases with git, replacing the provider's server-side rebase (#825)
- 2026-12-15 — A conflicting pull request waiting in review gets a conflict-fix revision, serialized per repository (#1688)
