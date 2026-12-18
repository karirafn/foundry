---
reaches: non-functional
---

# 0071. Bound the assembled worker system prompt under MAX_ARG_STRLEN

## Context

The assembled worker system prompt is issue and repository facts the run reads before it starts work, and every byte of it spends the model's context. Nothing bounded the assembled prompt: each contributor was capped independently (`MaxComments` = 50, `MaxCommentBodyLength` = 4000) and their sum was unchecked. Caps were counted in characters while the ceiling is in bytes, and XML-encoding (`&` → `&amp;`) expands the byte count up to 5x, so a fully-loaded revision dispatch grew without limit.

## Decision

Enforce a single UTF-8 byte budget over the fully assembled system prompt inside `SystemPromptBuilder.Build`, measured after XML encoding and newline normalisation on exactly the bytes delivered. The ceiling is the standalone constant `SystemPromptBuilder.MaxSystemPromptBytes` = 120,000 bytes, which bounds prompt size; the prompt travels as a file ([ADR 0138](0138-growable-container-input-travels-as-files.md)), so no kernel argv or env limit applies to it. Fixed parts (safety preamble, template, section scaffolding) are assembled first; only the variable revision-comment list consumes the remaining quota, dropped oldest-first with the size-omission count stated in the prompt. A single comment larger than the whole budget is truncated on a UTF-8 rune boundary and marked rather than dropped. When the fixed floor alone exceeds the budget, `Build` fails the dispatch explicitly rather than truncating safety rules. Per-comment body truncation stays in the HTTP clients as defense-in-depth.

## Consequences

- Oversized input degrades to dropped/truncated feedback or an explicit dispatch failure, never to an unbounded prompt.
- The budget is measured once on the assembled string, so no per-contributor cap can recreate the overflow.
- `SystemPromptBuilder.Build` now returns `Result<string>`, rippling through its caller and test fixtures.
- Reviewer intent can be lost when feedback exceeds budget; the prompt states the omission count so the worker knows feedback was withheld.

## Revisions
- 2026-12-10 — The 131,071-byte limit is now `IDockerContainerRuntime.MaxArgStringBytes`, enforced on every env and argv string at container creation, and the 120,000-byte ceiling is defined relative to it ([ADR 0138](0138-growable-container-input-travels-as-files.md))
- 2026-12-18 — The prompt travels as a file, so prompt size, not `MAX_ARG_STRLEN`, is the reason for the 120,000-byte budget; the entrypoint's 131,071-byte guard is removed (#1744)
