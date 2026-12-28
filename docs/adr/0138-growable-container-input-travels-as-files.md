---
reaches: hidden-invariant
---

# 0138. Growable container input travels as files, and no env or argv string may exceed MAX_ARG_STRLEN

## Context

Linux caps every single argv or env string at `MAX_ARG_STRLEN` = 131,071 bytes; a longer one fails `execve` with `E2BIG`, which Docker reports as exit 255 before the entrypoint runs. The system prompt, then the `SYSTEM_PROMPT` env var, was the only input bounded against this ([ADR 0071](0071-bound-assembled-system-prompt-under-max-arg-strlen.md)). #1453 then passed the retrospective's inputs (Metrics Packet, suggestions, repositories, track record) as base64 env vars to the Publisher; on 2026-12-10 the packet reached 330 KB and every audit failed as an unexplained exit 255. A process's argv is also visible to every other process in the container: a worker agent that stopped an app it started with `ps -eo args | grep <name> | … kill` matched `claude` itself, whose command line carried the whole issue in `--append-system-prompt`, and killed it.

## Decision

Content that can grow with data reaches a container as files, never as env or argv. A container spec declares them as `WorkerContainerSpec.Files` (path, content, owner, mode); `IDockerContainerRuntime.CreateAndStartAsync` creates the container, uploads them as one tar through the Docker archive API, and only then starts it, removing the container if the upload or start fails. The Publisher's audit mode receives `in/audit/*.json` this way, owned by its uid 10001 so it can still write `in/source.bundle`. The worker's system prompt is a file input too: `/handoff/in/system-prompt.md`, owned by the worker's uid 1000, mode 0644, which the entrypoint passes to `claude --append-system-prompt-file`, so no process command line or environment carries issue text; a missing or empty file fails bootstrap with no argv or env fallback. `CreateAndStartAsync` rejects any env entry or `Cmd`/`Entrypoint` item over 131,071 UTF-8 bytes before calling Docker, naming the variable or argument position and never its value; `SystemPromptBuilder`'s 120,000-byte ceiling is a standalone constant, not tied to that limit ([ADR 0071](0071-bound-assembled-system-prompt-under-max-arg-strlen.md)). Rejected: streaming a tar on stdin (new attach plumbing for the same result), bounding the inputs as ADR 0071 bounds the prompt (drops evidence the run cites, and four budgets to keep), and splitting values across env vars (the whole environment still counts against ARG_MAX).

## Consequences

- An oversized env or argv string fails at creation with a message naming it, in every container Foundry starts.
- A new growable input must be declared as a file; an env var for it is rejected once data grows past the limit.
- Files a Foundry container receives take their owner from the tar header, so each declaration names the uid the image runs as.

## Revisions
- 2026-12-18 — The worker system prompt travels as `/handoff/in/system-prompt.md`, since argv is visible to the agent's own `ps`; the prompt budget no longer derives from `MaxArgStringBytes` (#1744)
