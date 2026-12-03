# C# language guidance

Baked into the worker image at `/opt/foundry/languages/csharp` (ADR 0135).

| Path | What it is |
|---|---|
| `.claude-plugin/plugin.json` | The Claude Code plugin manifest. The entrypoint loads this folder with `--plugin-dir` for roles that carry Language Rules, when the repository holds a `.sln`, `.slnx` or `.csproj`. |
| `rules/<name>.md` | A **Language Rule**. Its frontmatter predicates (`extension`, `min-tfm`, `knowledge-gap`) decide when the shared plugin's `load-language-rules.sh` hook puts its body in a run's context. The rule name is the file stem. Not a Claude Code `.claude/rules` file. |
| `skills/<name>/SKILL.md` | A **Language Skill**, loaded on demand when a Language Rule tells the model to. Holds detail whose mistakes the compiler catches. |

A rule or skill marked `knowledge-gap: <name> since <yyyy-mm>` is a **Knowledge-Gap Block**: it exists only because current models lack the knowledge, and is removed once they manage without it.
