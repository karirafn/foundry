---
reaches: external-contract
---

# GitHub Namespace Claims come from the repositories the token reaches

## Context

`GET /user/repos` reports the authenticated user's access, not the token's. A fine-grained token always has read access to every public repository ("Tokens always include read-only access to all public repositories on GitHub") and is bound to one resource owner ("Each token is limited to access resources owned by a single user or organization"). Deriving claims and the probe target from that listing claimed owners the token cannot write to and probed repositories it cannot reach.

## Decision

GitHub derivation checks listed repositories the user can push to, in listing order, with `GET repos/{owner}/{repo}/collaborators?per_page=1`: `200` means the token reaches it, a non-rate-limited `403` or a `404` means it does not, and any other status makes the derivation `Unavailable`. It stops at the first reached repository, whose owner is the only namespace and which is the account's probe target. The check needs only `metadata=read`, which every token holds, so permission checks stay with the per-repository write probe.

## Considered Options

Probing `hooks` or `teams` (need extra permissions and would hide the precise missing-permission message); checking every listed repository (always N calls); treating every non-`200` as not reached (a rate limit would silently drop claims).

## Consequences

If GitHub lets one token span several owners, derivation under-claims, and the affected repositories appear as Unclaimed Repositories. Each derivation costs up to one GET per listed repository.
