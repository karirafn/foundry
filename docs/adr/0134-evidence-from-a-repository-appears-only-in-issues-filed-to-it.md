---
reaches: non-functional
---

# Evidence From a Repository Appears Only in Issues Filed to It

## Context

Suggestions are written by a model from run data that includes private repositories' content.
Foundry's own repository is public, and every filed issue is acted on automatically.
Rejected: filing the suggestion's reasoning as written, which could publish customer content.

## Decision

Code composes a filed issue from validated, length-capped fields.
Foundry-targeted issues carry aggregate figures only, with runs named by Foundry run id.
A suggestion targeting a repository cites only evidence from that repository, and only an issue filed to that repository may name its paths.
Transcript excerpts and friction notes never enter an issue.
The operator sees and may edit the text before it is filed.
