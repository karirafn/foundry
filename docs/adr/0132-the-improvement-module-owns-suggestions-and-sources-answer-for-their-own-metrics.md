---
reaches: structure
---

# The Improvement Module Owns Suggestions and Sources Answer for Their Own Metrics

## Context

Suggestions need metrics from Workers, Issues and Monitoring.
Building them inside Workers would make Workers query two modules about things unrelated to containers.
Rejected: Workers owns suggestions.
Rejected: Issues owns suggestions, because a suggestion is not a tracked provider issue until it is filed.

## Decision

A module `Foundry.Modules.Improvement` owns the Suggestion aggregate and the metrics packet.
Each source module exposes its own metrics through a Contracts query.
Workers dispatches the improvement roles like any role and publishes their completion as integration events.
Improvement consumes those events.
Filing an issue is an integration event that Monitoring handles with its provider client.
