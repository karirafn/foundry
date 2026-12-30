# CLAUDE.md

## Project Overview

Foundry is a containerized service that monitors repositories across multiple providers (GitHub, GitLab) for issues tagged with a trigger label, then dispatches sandboxed Claude Code Docker containers to implement them. It features an Angular dashboard for monitoring, configuration, and intervention.

Before changing code, read `docs/README.md` and open each document that covers your change.

## Commands

```bash
# Build
dotnet build

# Test
dotnet test

# Run locally (wires services)
dotnet run --project src/Foundry.AppHost

# Run single test
dotnet test --project tests/Foundry.UnitTests --filter-class "*ExampleTests"

# Frontend — npm ci installs from the lockfile without rewriting it; reach for
# npm install <pkg> only to add or change a dependency. Use the npm version
# pinned in package.json `packageManager` (CI installs it), so lockfile writes match.
cd src/foundry-web
npm ci
npx ng serve

# Frontend with no backend, for screenshots: serves fixtures for every /api call.
# Scenario URLs and a Playwright screenshot example: src/foundry-web/README.md, "Mock mode and screenshots".
npx ng serve --configuration mock

# Frontend layout specs
cd src/foundry-web
npx ng run foundry-web:test-layout --watch=false
```

## Database

A migration merged to `main` keeps its id and stays in the build: removing or renaming it makes every existing install refuse to start, because startup rejects a database with applied migrations the build does not contain.

## Code Style

See `.editorconfig`. Key rules:
- **No `var`** — explicit types enforced
- **Private fields**: `_camelCase`
- **File-scoped namespaces**
- **Braces required** on all blocks
- Centralized package versions in `Directory.Packages.props`
