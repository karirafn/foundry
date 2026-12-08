---
reaches: structure
---

# The Improvement Module Owns Suggestions and Sources Answer for Their Own Metrics

## Context

Suggestions need metrics from Workers, Issues and Monitoring.
Building them inside Workers would make Workers query two modules about things unrelated to containers.
Rejected: Workers owns suggestions.
Rejected: Issues owns suggestions, because a suggestion is not a tracked provider issue until it is filed.
Rejected: a figure that needs two modules' data computed inside the module that owns most of it, because that module would query another module from metric code.

## Decision

A module `Foundry.Modules.Improvement` owns the Suggestion aggregate and the metrics packet.
Each source module computes the figures it alone owns, behind its Contracts query.
A figure that needs two modules' data is composed in Improvement.
Improvement reads narrow Contracts fact queries, never another module's tables.
Workers dispatches the improvement roles like any role and publishes their completion as integration events.
Improvement consumes those events.
Filing an issue is an integration event that Monitoring handles with its provider client.

## Revisions
- 2026-12-07 — cross-module figures are composed in Improvement from Contracts fact queries (#1533)
