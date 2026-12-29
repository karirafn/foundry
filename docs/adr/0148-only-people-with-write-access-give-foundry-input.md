---
reaches: non-functional
---

# Only People with Write Access Give Foundry Input

## Context

Foundry acts on what people write on the provider: a comment starts a revision ([ADR 0070](0070-any-human-comment-is-actionable-feedback.md)), answers a question ([ADR 0096](0096-awaiting-input-replies-detected-by-recorded-ids-and-branch-head.md)) or becomes issue content for a run ([ADR 0098](0098-judgment-roles-run-restricted-with-code-supplied-issue-content.md)).
In a public or internal repository, commenting takes no permission from its owner, while changing its code does.

## Decision

In a public or internal repository, a comment counts as person input only when its author has write access: `admin` or `write` on GitHub, access level 30 (Developer) or higher on GitLab.
In a private repository every commenter counts, because access is itself granted.

- **Code decides, from the provider's answer.** The provider reads apply the rule, so no caller and no prompt has to.
- **Never by login.** The token owner's own comments count through their write access, and Foundry's comments stay excluded by ID.
- **Fail closed, lose nothing.** A failed lookup fails the whole read. The cutoff does not move, and a later read picks the comment up.
- **Cached briefly.** A positive answer and the visibility for 10 minutes, a negative answer for 1 minute, a failure never.
- **GitHub Apps are not people.** Their comments are never feedback and stay in issue content, because an owner installed them.
- **GitLab needs `Member: Read`** on tokens that cover public or internal projects. It is optional in the permission list, so tokens for private projects stay valid.
- **Issue text is input too.** In a public or internal repository, a run uses the issue's title and description only when the latest change to them was made by someone with write access, or someone with write access added the trigger label after it. Otherwise the dispatch fails with a message that says so, and an edit is not read as an answer or a rewritten spec.

## Considered Options

- **GitHub's `authorAssociation`**: rejected, it does not state the permission level and GitLab has no equivalent.
- **A configured list of trusted logins**: rejected, it duplicates what the provider knows.
- **The same rule for private repositories**: rejected, reporters with read access were let in on purpose.
- **Never run issues opened by people without write access**: rejected, the trigger label is already the approval step.

## Consequences

- A useful comment by someone without write access reaches a run only when a person with write access repeats it.
- A GitLab public or internal project whose token lacks `Member: Read` has its comment reads fail until the permission is added.

## Revisions
- 2026-12-28 — The rule also covers issue titles and descriptions (#1865).
