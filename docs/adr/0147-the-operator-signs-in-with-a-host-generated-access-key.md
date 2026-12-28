---
reaches: non-functional
---

# The Operator Signs In with a Host-Generated Access Key

## Context

Foundry has one operator. Its API changes worker settings, stores account tokens and starts work, so it needs a caller check that does not rest on network position. [ADR 0080](0080-all-worker-settings-in-global-settings.md) keeps operator configuration in the dashboard and the database, but a credential set there could be set first by whoever reaches a fresh install.

## Decision

Foundry generates a random 256-bit access key at first start and stores it in `data/access-key`, beside the Data Protection keys. The operator enters it once per browser; `POST /api/session` exchanges it for an `HttpOnly`, `SameSite=Strict` cookie that lasts 30 days with sliding expiry and is bound to the key, so replacing the key signs every browser out.

Every endpoint and hub requires the session through the fallback authorization policy. The exceptions are listed by route in one test: signing in, the health endpoints, and the ingress prefixes, which verify their own callers ([ADR 0085](0085-webhooks-nudge-the-poll-loop.md), [ADR 0112](0112-workers-restore-private-nuget-package-sources-through-a-foundry-proxy.md)).

## Considered Options

- **A password chosen in the setup wizard**: rejected, because whoever reaches a fresh install first could choose it, and it needs a reset path.
- **A one-time link printed at each start**: rejected, because each new browser needs the console output.
- **An API key header sent by the dashboard**: rejected, because browser WebSockets cannot send custom headers, and a key readable by script is easier to steal than an `HttpOnly` cookie.

## Consequences

- Adding an endpoint makes it private by default.
- There is one identity. Several users would need a new decision, and messages that name another account's credentials would need review.
- A lost key is read from the host again; there is no recovery flow.
