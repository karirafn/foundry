# Architecture

**.NET 10 / .NET Aspire** monorepo:

| Project | Role |
|---------|------|
| `AppHost` | Aspire orchestrator — service wiring |
| `ServiceDefaults` | OpenTelemetry, health checks, resilience defaults |
| `WebApi` | ASP.NET Core Minimal API backend |
| `Contracts` | Shared DTOs (sealed records) |
| `foundry-web` | Angular 22 SPA (prefix: `fd`) |

## Test Projects

| Project | Role |
|---------|------|
| `WebApi.UnitTests` | Unit tests |
| `WebApi.IntegrationTests` | Integration tests (Testcontainers + SQLite) |
| `Testing` | Shared test infrastructure |

## Vertical Slices

```
src/Modules/
├── Monitoring/
│   ├── Foundry.Modules.Monitoring/          # Repo polling, issue detection
│   └── Foundry.Modules.Monitoring.Contracts/
├── Workers/
│   ├── Foundry.Modules.Workers/             # Container orchestration, lifecycle
│   └── Foundry.Modules.Workers.Contracts/
└── Issues/
    ├── Foundry.Modules.Issues/              # Issue state machine, lifecycle labels
    └── Foundry.Modules.Issues.Contracts/
```

## Key Patterns

- **Deterministic first** — code owns every transition, ordering, retry, and side effect; Claude is used only for judgment code cannot express, and returns a schema-validated verdict that code acts on (ADR 0094)
- **Result pattern** — handlers return `Result<T>`, endpoints call `result.Match()`
- **Value objects** — strongly-typed IDs and domain concepts
- **Entity factories** — private constructors, static `Create()` methods
- **CQRS** — commands and queries with dedicated handlers
- **SignalR** — real-time worker status and log streaming
- **Transactional outbox** — integration events are persisted with the state change, then delivered at-least-once (see [Integration Events & Outbox](integration-events.md))

## Database

SQLite via EF Core. Data stored in `data/foundry.db` (configurable via connection string).
