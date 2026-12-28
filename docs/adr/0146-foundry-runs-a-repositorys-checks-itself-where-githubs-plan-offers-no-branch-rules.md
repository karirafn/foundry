---
reaches: structure
---

# Foundry Runs a Repository's Checks Itself Where GitHub's Plan Offers No Branch Rules

## Context

GitHub Free offers no branch rules on private repositories, and its Actions minutes run out. A billing-blocked job reports the same failure as a broken test, so provider checks cannot be trusted there. A per-repository setting was rejected because visibility changes and the setting is forgotten.

## Decision

The branch-rules read decides who runs the checks. When GitHub answers that the plan does not offer them, Foundry ignores the provider's checks and runs `.foundry/checks.sh` from the pull request's head commit in a container without provider or Claude credentials. The exit code is the verdict: 0 passes, 127 and container faults mean the checks couldn't run, anything else fails. The implement worker adds the script when it is missing; a missing script resolves `NoneDetected` and never merges.

Checks runs are persisted, run one at a time outside the worker slots, and continue during a Claude usage pause.

Rejected: detecting commands per ecosystem, since each stack needs Foundry code; running workflow files locally, which needs an Actions emulator; falling back only when minutes run out, which needs a signal GitHub does not clearly give.
