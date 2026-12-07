---
reaches: hidden-invariant
---

# A transition from a replaced state throws

## Context

`TransitionAsync` replaces a state row by removing the old state entity and adding the next one with the same id.
EF Core deletes by key alone, so the delete matched whatever state another writer had stored under that id.
A transition that started from a state already replaced therefore succeeded and overwrote the winner.
Callers already caught `DbUpdateConcurrencyException` as "a concurrent transition won the race", but it never fired for a replaced row.

## Decision

The `state` discriminator is a concurrency token on both state-machine roots, `Issue` and `WorkerRun`.
Every delete and update of a state row carries the state the writer loaded, so a writer whose state was replaced affects no row and gets `DbUpdateConcurrencyException`.
Background services catch it and re-read on their next tick; outbox handlers let the relay redeliver and skip the stale event by their state check.
An operator request that loses a race gets a 409 from one global exception handler.

## Considered Options

- A conditional `ExecuteDeleteAsync` inside `TransitionAsync`: rejected as a hand-built copy of the token check that bypasses change tracking.
- A `version` column: rejected for now; it also guards two in-place saves that change no state, at the cost of a schema change and a bump on every save path.

## Consequences

- A transition whose old and new states share a discriminator value is not guarded; none exists today.
- A new state-machine root needs the same token configured.
- A redelivered event after a lost race costs one relay attempt.
