---
reaches: hidden-invariant
---

# Language guidance reaches workers through a predicate-keyed hook

## Context

Worker roles need language-specific guidance (first: C# 15 unions) only when a run works on matching code. Claude Code path-scoped rules load on a matching Read/Write/Edit, but a `--restricted` run loads no rules at all (spike on CLI 2.1.335: user, project and unconditional rules were all absent), so review and triage would never see them. Path globs also cannot express conditions such as a project's target framework. Appending guidance to the system prompt loads it whether or not the run touches the language.

## Decision

Language guidance lives under `workers/languages/<language>/`. Each Language Rule declares predicates from a fixed allowlist (`extension`, `min-tfm`) in frontmatter. A PostToolUse hook in the `shared` plugin, active only when `WORKER_LANGUAGE_RULES=on` (declared per role in `WorkerRole.CarriesLanguageRules`), evaluates them against each Read/Edit/Write, resolving the target framework of the file's nearest project with `dotnet msbuild -getProperty`, and injects each rule once per run plus one scope line per project touched. A first Write of a qualifying file before delivery is blocked once (exit 2) with the rule as its message. Detail whose errors the compiler catches lives in a Language Skill the rule names; mistakes that compile silently stay in the rule. Never add worker guidance as a `.claude/rules` file: restricted runs do not load it. Rejected: path rules, a diff-gated review prompt append, a Principle Section, a byte cap.
