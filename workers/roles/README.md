# Worker roles

A Worker Role is the job a worker run is dispatched to do (see `DOMAIN.md` and ADR 0095). Each folder
here is one role, baked into the worker image at `/opt/foundry/roles/<role>/`:

- `.claude-plugin/plugin.json`: the role's Claude Code plugin manifest. Its `description` is the role's
  purpose on the dashboard's role card.
- `prompts/system.md`: the role's system prompt template, appended after Foundry's safety preamble and the Worker Principles.
  Placeholders: `{issueNumber}`, `{issueContent}` (the issue's content followed by its Tracker Context, see `DOMAIN.md`).
- `prompts/task.md`: the role's task prompt template. It must contain `{issueNumber}`, except for a role whose run has no issue (`retrospective`, `vetting`).
- `skills/<skill>/SKILL.md`, `agents/<agent>.md` (optional): the plugin's skills and agents.
- `verdict.schema.json` (optional, for any role): the JSON schema of the verdict the role returns (ADR 0094).

`shared/` is a plugin loaded for every role. The entrypoint loads the run's role and `shared` with
`--plugin-dir`. Its `hooks/hooks.json` declares hooks that apply to every role: a PreToolUse
hook blocks a `pgrep -f`/`pkill -f` Bash command, whose pattern matches the probing shell's own command line
(tests: `workers/tests/shared-hooks.bats`), and the Language Rule loader described below. Role names come from Foundry's code (`WorkerRole`); a role without a folder fails the
unit tests and the startup image build. A change here takes effect at the next Foundry restart.

The engineering standards (the Worker Principles) live under `shared/prompts/`. `principles.md` holds only the
framing line; the standards themselves are split into Principle Sections, one file each under
`shared/prompts/principles/`: `testing.md`, `design.md`, `code.md` and `domain.md` (Domain modelling). Each role
declares in Foundry's code (`WorkerRole`) which sections its system prompt carries, never in its folder: implement
and review carry all four (a unit test keeps review's sections equal to implement's), triage carries Design and
Domain modelling. Foundry places the framing line followed by the role's
sections, in the fixed order Testing, Design, Code, Domain modelling, after the safety preamble and before the role
prompt; a role with no sections gets neither the framing nor any principles. They yield to the target repository's
style, testing and design conventions, never to the safety rules. Every file is required and takes no placeholders,
and the framing line with all four sections together stays within 8 KiB (UTF-8 bytes): a missing, blank or
placeholder-bearing file, or files over the combined cap, fail the unit tests and the startup image build. A role's
own prompt says how it uses them (implement: "Apply the engineering principles above to every change.").

Each bullet of a section file gets a principle id `<section>.<n>` when Foundry assembles the principles:
`testing`, `design`, `code` or `domain`, then the bullet's 1-based position in its file after the heading line
(`- [design.1] Invalid states are …`). The ids are never written in the files, so the prompts and the role cards
always show the same ids. A review finding cites an id as its rule; inserting a bullet renumbers the later ids for
future runs only. The ids count towards the 8 KiB cap.

`shared/prompts/decisions.md` holds the ask-or-decide rule (ADR 0123): ask a person only about uncertain business
logic and important implementation details, and decide the rest, stating each answer with its ground and evidence.
It is not a Principle Section: it carries no ids and no "repository conventions win" framing, and does not count
towards the 8 KiB cap. Each role declares in Foundry's code (`WorkerRole.CarriesDecisionRule`) whether its system
prompt carries it: triage, implement and review do. Foundry places it under its own heading after the Worker
Principles and before the role prompt; a role that does not carry it gets neither the heading nor the text. The file
is required, non-blank and takes no placeholders, like the principle files: a missing, blank or placeholder-bearing
file fails the unit tests and the startup image build. Each role's own prompt says how it applies the rule (triage
returns its decisions in `decisions`, implement records them in the pull request `notes`/`attention`, review raises a
decision that should have been asked as an advisory finding).

## Language guidance

Language-specific guidance lives beside the roles in `workers/languages/<language>/`, baked into the image at
`/opt/foundry/languages/` (ADR 0135). Each role declares in Foundry's code (`WorkerRole.CarriesLanguageRules`)
whether its runs get it: implement and review do (a unit test keeps review's value equal to implement's). For those
roles the container carries `WORKER_LANGUAGE_RULES=on`; without it the hook and the language plugins are inert.

- **Language Rule**: a short instruction file under `workers/languages/<language>/rules/`. Its frontmatter predicates
  decide when Foundry's loader hook (`shared/hooks/load-language-rules.sh`) puts it in a run's context: on the first
  Read, Edit or Write of a matching file, or by blocking the first Write of one. It is not a Claude Code
  `.claude/rules` file, because a restricted run loads none of those. Only roles with `CarriesLanguageRules` get it.
  The predicates come from a fixed allowlist: `extension: <bare extension>` and `min-tfm: <major>`, which the hook
  evaluates against the file and its nearest `.csproj` (resolved with `dotnet msbuild -getProperty`), and
  `knowledge-gap: <name> since <yyyy-mm>`, a marker only.
- **Language Skill**: a Claude Code skill under `workers/languages/<language>/skills/`, shipped in a plugin the
  entrypoint loads only when the repository contains that language's project files (for C#: a `.sln`, `.slnx` or
  `.csproj`). A Language Rule tells the model when to load it.
- **Knowledge-Gap Block**: a Language Rule or Skill marked `knowledge-gap: <name> since <yyyy-mm>` that exists only
  because current models lack the knowledge; removed once a probe shows the worker model manages without it.

The hook delivers each rule once per run, opening with `Applies to: <csproj> (<tfm>)`, and one scope line
(`<rule> also applies to …` or `<rule> does not apply to …`) per later project the run touches. A first Write into a
covered project not yet announced is blocked once (exit 2) with that text. Its state lives in
`/tmp/foundry-language-rules/` (`state`, the msbuild `tfm-cache`, and `delivery.log` with one `loaded` or `failed`
line per delivery or failure), so a `claude -c` resume never injects a rule twice. The hook fails open: any error
injects nothing and exits 0. Tests: `workers/tests/language-rules-hook.bats`.

## Capability profiles

Each role declares the `WorkerCapability` it runs under in Foundry's code (`WorkerRole`), never in its folder
(ADR 0098). The container spec and the entrypoint branch on the profile (`WORKER_CAPABILITY`), never on the role name:

- `full` (`implement`): no provider token (ADR 0100), so the worker cannot fetch (`Bash(git fetch:*)` is denied) and
  `origin/HEAD` is the default-branch head Prepare recorded as the run started; a branch pre-created on the provider and
  `--dangerously-skip-permissions`. Foundry reads the issue title, body and comments at dispatch and renders them
  into `{issueContent}` as XML-encoded untrusted data (ADR 0100); when the thread does not fit the prompt budget, the
  oldest comments are dropped first.
  Foundry also reads the Referenced Issues and the Open-Issue Index (the Tracker Context) and renders them after the
  issue content as XML-encoded untrusted data; when the prompt does not fit, Referenced Issue bodies and then the
  open-issue list are shed before the issue's own content.
- `restricted` (`triage`, `review`, `postmortem`, `retrospective`, `vetting`): `--restricted --strict-mcp-config` and never the permission skip, no provider token, no
  branch, and a clone of a Publisher base bundle holding only the default branch. Foundry reads the issue title, body and comments and renders them
  into `{issueContent}` as XML-encoded untrusted data. Foundry also reads the Referenced Issues and the Open-Issue
  Index and renders them after the issue content as XML-encoded untrusted data; when the prompt does not fit,
  Referenced Issue bodies and then the open-issue list are shed before the issue's own content. When Foundry
  downloaded issue images at dispatch, the entrypoint passes `in/images/` on the Hand-off volume with `--add-dir`,
  and nothing else of the volume. The run returns its verdict only.

Each role also declares in `WorkerRole` (`LoadsCodeIntelligence`) whether it loads code intelligence, passed to the
entrypoint as `WORKER_CODE_INTELLIGENCE` (`true` or `false`; absent means `true`). `postmortem`, like the no-subject
`retrospective` and `vetting`, declares it false and skips the C# LSP restore.

## Verdicts

When a role has a `verdict.schema.json`, the entrypoint passes it to both `claude` invocations (the
first run and the transient-error `claude -c` resume) with `--json-schema`, and a stream-json `result`
event carries the verdict as `structured_output`. A run can write several result events. Foundry reads the `structured_output` of the newest result
event that carries one (a later verdict-less result, such as a turn started by a finished background task, is
skipped; a last result with `is_error: true` yields none) and parses it with the role's typed verdict parser
(`IWorkerVerdictParser`). The schema and its parser are one contract: change them in the same pull
request.

A role schema may reference the definitions in `shared/verdict.defs.json` by `#/$defs/<name>`. The
entrypoint merges that file's `$defs` into the role schema (the role's own `$defs` win on a name
clash), so `claude` receives one self-contained schema. A role schema or `shared/verdict.defs.json`
that is not a JSON object fails the unit tests, the startup image build and the run's bootstrap.

`claude` sends the schema to the Claude API as a tool's `input_schema`. The API rejects `allOf`,
`anyOf` and `oneOf` at the top level of an `input_schema` (nested, for example inside a property,
they are accepted). Express a condition on the whole verdict with one top-level `if`/`then`/`else`,
which is accepted. A role schema with a top-level `allOf`, `anyOf` or `oneOf` fails the unit tests
and the run's bootstrap (`worker_bootstrap_failed`, `stage=role`, naming the file and keyword)
before cloning.

Shared definitions:

- `questions`: questions a person must answer before the work can continue. An array of at least one
  `{"question": string, "context": string, "recommendation": string}` object, with a non-empty
  `question` and `recommendation` and no other properties. `recommendation` is the one option the
  run recommends, with its reason. Every role that asks questions references this one definition
  (`{"$ref": "#/$defs/questions"}`), and Foundry reads it with `VerdictQuestionsReader`, which
  rejects a question without a recommendation.

  Reply rule: a reply that leaves a question unaddressed accepts its recommendation, so a bare "ok"
  accepts them all and a reply answering some questions by number accepts the rest. Foundry does not
  apply recommendations in code; the next run reads the reply and the recommendations together from
  the clarification log, whose lead sentence states the rule.

- `friction`: what slowed the run, in a fixed, countable form. An array of 0 to 3
  `{"category": string, "note": string}` objects with no other properties. `category` is one of
  `missing_tool`, `unclear_spec`, `missing_context`, `environment`, `slow_feedback` or `other`, and
  `note` is 1 to 200 characters. Every role schema requires it (`{"$ref": "#/$defs/friction"}`), so
  a verdict that omits it is `invalid`; an empty array means the run reported none. Foundry reads it
  with `VerdictFrictionReader` and stores it on the run, where it reads as unknown (`null`) for a run
  with no accepted verdict. The notes are untrusted model text.

For a run that exits 0, Foundry records the verdict's status on the worker run: `done`,
`needs_input` (with its questions), `missing` (no `structured_output`, e.g. a run that hit
`--max-turns`) or `invalid` (fails the typed parse). The verdict is recorded only; the run's outcome
is still decided from facts (merge request, commits, exit code).

`implement/verdict.schema.json` requires `outcome` (`done` or `needs_input`), `questions` when
`outcome` is `needs_input`, and `pullRequest` otherwise (`done`), expressed as one top-level
`if`/`then`/`else`. `pullRequest.screenshotsSkipped` is optional: one line of 1 to 200 characters
naming the step that failed, or saying that the run changed no rendered UI, for a run that attaches
no screenshots. `pullRequest.descriptionItems` is optional: at most 8 `{id, text}` objects, `id`
matching `^D[1-8]$` and `text` 1 to 600 characters of Markdown, each answering one of the
description items triage listed. `pullRequest.criterionTests` is optional: at most 40 `{id, tests,
noTest}` objects, only `id` required, `id` matching `^AC([1-9]|[1-3][0-9]|40)$`, `tests` at most 3
`{file, name}` objects (`file` one line of 1 to 200 characters, `name` one line of 1 to 160) and
`noTest` one line of 1 to 160 characters, each naming the tests that cover one acceptance criterion
or saying why none does.

### Description items

Triage lists what an issue's pull request description must record (`descriptionItems` in the
triage verdict). A full-capability implement run whose claim carries items gets the "What the pull
request description must record" prompt section, listing item `Dn` as the n-th entry, XML-encoded
inside a `<description-items>` tag. The run answers each in `pullRequest.descriptionItems`, saying
plainly what could not be done and why. Foundry stores the item texts on the run
(`worker_runs.description_items`), shows each answer to a listed id under **Required by the issue**
after **Verified**, and adds "Not recorded: <item text>" to the alert for each item left unanswered.
A restricted run, or a claim without items, gets none of this.

### Tests by criterion

An implement run in the `Fresh`, `Continuation` or `Revision` context whose issue body yields
acceptance criteria (`AcceptanceCriteria.Extract`, which numbers them as the review facts do) gets
the "Which test covers each criterion" prompt section, listing the first 40 as `AC<n>: <text>`,
XML-encoded inside an `<acceptance-criteria>` tag, and its container gets `WORKER_CRITERIA=<count>`.
A revision for failing checks or a rebase conflict, a restricted run, and an issue without criteria
get neither. The run answers each criterion in `pullRequest.criterionTests` with up to 3 tests that
would fail if it were not met, or a one-line `noTest` reason. Foundry keeps the entries in the run's
description draft (an entry with an unknown id, or with neither a test nor a reason once scrubbed,
is dropped; a repeated id keeps its first entry) and shows them in a collapsed **Tests by criterion
(<n>)** block before the implementation notes. Whether a named test covers its criterion is for
review to judge.

### End-of-run description check

Review sends a run back when its pull request description lacks something the run owed, which costs a
whole revision round. So the entrypoint checks the verdict before the run ends, and resumes the same
session once when something is missing. Code decides whether to resume; the agent supplies the content
(ADR 0094).

The check applies to a run with `BRANCH_NAME` set, a role with a `verdict.schema.json`, and exit
status 0 after any transient-error resume. It reads the winning verdict by the rule above from the
last `claude` call's output, and lists these gaps, in this order:

| Gap | Condition |
|---|---|
| `no_verdict` | No result event carries a `structured_output` object, or the last result has `is_error: true` |
| `no_screenshots` | `WORKER_OWES_SCREENSHOTS=1`, outcome `done`, no listed screenshot and no `screenshotsSkipped` |
| `unusable_screenshot` | Outcome `done`, and a listed file under `/handoff/out/screenshots/` is missing, not a regular file (a symlink included), lacks the PNG signature or is over 10 MiB |
| `missing_description_item` | `WORKER_DESCRIPTION_ITEMS` is 1 to 8, outcome `done`, and an id from `D1` to `D<count>` has no `pullRequest.descriptionItems` entry with a non-empty `text` |
| `missing_criterion_test` | `WORKER_CRITERIA` is 1 to 40, outcome `done`, and an id from `AC1` to `AC<count>` has no `pullRequest.criterionTests` entry holding a test with a non-empty `file` and `name`, or a non-blank `noTest` |
| `unusable_test_file` | Outcome `done`, and a `file` listed in `pullRequest.criterionTests` is absolute, has a `..` segment, is not a regular file under the checkout, or resolves outside it |

A `needs_input` verdict has no gaps. Foundry sets `WORKER_OWES_SCREENSHOTS=1` exactly for a run whose
prompt carried the "Screenshots for the pull request" section, `WORKER_DESCRIPTION_ITEMS=<count>`
exactly for a run whose prompt listed description items, `WORKER_CRITERIA=<count>` exactly for a run
whose prompt listed acceptance criteria, and `WORKER_TIMEOUT_MINUTES` for every run
with a branch.

On a gap the entrypoint writes one stderr line, `FOUNDRY_DESCRIPTION_CHECK gaps=<names> resumed=<yes|no>`,
and runs `claude -c -p` once with the transient-error resume's flags and a prompt naming each gap (each
unusable file with why, each unanswered description item and criterion by its id, and each unusable
test file with why). The prompt tells the agent to fix only those and to give its complete verdict
again. No resume starts when less than 20 minutes of `WORKER_TIMEOUT_MINUTES` remain, or when that
variable is missing or not a positive integer. A watchdog stops the resume through `stop_claude_group`
after `FOUNDRY_DESCRIPTION_RESUME_SECONDS` (default 900); the post-result idle stop stays armed.

A resume that exits 0 with a last result whose `is_error` is false stands, and its commits are swept and
bundled with the rest. On any other end (an error, either stop, no result), the entrypoint prints the
last result line from before the resume again, byte for byte, and keeps exit status 0, so Foundry reads
the run as it would have without the resume. The working tree is not reset. No second check follows. A
run that still falls short is published as usual and never fails or re-queues for it: the pull request
alert names the missing set and each unanswered description item, and review judges them.

`triage/verdict.schema.json` requires `outcome` (`ready`, `needs_input` or `blocked`) and `kind` (`feature`, `bug`,
`refactor` or `documentation`), and `questions` when `outcome` is `needs_input`. A `blocked` verdict carries `blockedBy`:
one to 50 `{issue, reason}` objects naming open issues that must land first, each with a reason of 1 to 500 characters.
The schema's conditional stays flat (`needs_input` requires `questions`); the typed parser requires a non-empty
`blockedBy` for `blocked`, collapses each reason to one line without format characters (a reason blank after that
breaks the verdict), and the resolver rejects an issue outside the run's supplied open issues, a duplicate or an
over-cap list as `verdict_invalid`. A `ready` verdict carries `demand` (`routine` or `demanding`) and `demandReason`
(one line of 1 to 200 characters), and `screenshots` (`required` or `none`) and `screenshotsReason` (one line of 1 to
200 characters); the schema lists all four as optional and the typed parser requires them for `ready` and refuses them
for `needs_input` and `blocked`. A `ready` verdict may also carry `descriptionItems`: at most 8 one-line strings of 1 to
200 characters, each saying what the pull request description must record; the typed parser reads an absent list as
empty and refuses the field beside `needs_input` and `blocked`. Foundry records `ready` and `blocked` as `done`. A `blocked` verdict the resolver
rejects is recorded as `invalid`.

`review/verdict.schema.json` requires `summary` (1 to 2000 characters), `findings` (0 to 50
`{path, line?, severity, category, rule?, body}` objects; `severity` is `blocking` or `advisory`, `category` one of
`correctness`, `criteria`, `tests`, `security`, `quality`, `design`, `conventions`, and `rule` a principle id or a
convention `file` with a verbatim `quote`), `dimensions` (every category, each `{status, note}` with `status`
`checked` or `not_applicable`; Foundry derives the recorded `clear`, `findings` or `not_applicable` from the findings), `criteria` (0 to 50 `{id, status, evidence}` objects answering the
supplied `AC<n>` ids with `met`, `unmet`, `not_verifiable` or, when the checks gate passed, `covered_by_checks`) and `tests` (`{assessment, reason, coveringTests}`,
`assessment` `adequate`, `missing` or `not_needed`). It has no `outcome`: Foundry derives the outcome from the
verdict in code (ADR 0113). Until the review verdict parser lands, a review run that exits cleanly fails as
`verdict_invalid`, so a review can never approve anything; nothing dispatches a review yet.

The review role's `skills/security-review/SKILL.md` holds its whole security checklist in one file, with no
`references/` folder: a restricted run cannot read files beside `SKILL.md`, because the plugin directory lies outside
its working directories.

## Postmortem

`postmortem` diagnoses why the runs behind one finished issue had friction (ADR 0133). Its run never claims the issue,
so the issue keeps its state; each role declares this in code (`WorkerRole.ClaimsIssue`). It carries no principle
sections and no decision rule. Foundry appends its input after the role prompt: the issue's transition log, each run's
row, the reasons each review requested changes (blocking findings, unmet criteria, missing tests and blocking scan
findings, never advisory ones) and at most 3 failed tool lines of each run's transcript, XML-encoded as untrusted data
and capped at 60 KB (failed tool lines are shed first, then review reasons, then the oldest rows). Each fact carries a short id (`i1`, `i2`, ...), and the verdict cites only those ids. Its
verdict holds a `diagnosis`, the shared `friction`, and at most one `suggestion` that goes through the Improvement
intake rules.

## Retrospective

`retrospective` audits the whole of Foundry rather than one issue: its run has no subject (`RUN_SUBJECT=none`), so it
needs no issue, no clone URL and no base bundle, and its task prompt carries no `{issueNumber}`. The Publisher's
`audit` mode writes its input to `in/audit/` on the Hand-off volume, which the entrypoint passes to `claude` with
`--add-dir`, and nothing else of the volume: `packet.json` (the Metrics Packet; each entry's `id` is citable evidence),
`suggestions.json` (open, closed and merged suggestions), `repositories.json` (the monitored repositories' ids and
slugs) and, when present, `track-record.json` and `friction.json` (worker-reported friction notes, context only). When the Publisher could fetch Foundry's source commit, the workspace
holds a read-only checkout of it (`SOURCE_COMMIT`, from `in/source.bundle`); otherwise the workspace is empty. It
carries no principle sections and no decision rule. Its verdict holds a `summary`, the shared `friction`, at most 5
new `suggestions`, `sightings` of existing suggestions, `withdrawals` (`resolved` or `superseded`) and at most 5
`reverts` of merged suggestions; every `evidence` list cites only supplied entry ids, and each item goes through the
Improvement intake rules. Zero suggestions is a good result.

## Vetting

`vetting` tries to prove one suggestion wrong before it opens (ADR 0144). Like `retrospective`, its run has no subject
(`RUN_SUBJECT=none`), never claims an issue and its task prompt carries no `{issueNumber}`. The Publisher's `audit` mode
writes its input to `in/audit/`: `suggestion.json` (the suggestion's current version with the definition of each cited
entry, by `entry_id`) and `dismissals.json` (suggestions a person dismissed and those whose issue closed unmerged, with
their reasons). The workspace holds a read-only checkout of Foundry's source at the running commit (`in/source.bundle`)
when it could be fetched, and, when the suggestion targets a repository, that repository's default branch at
`target/` (`in/target.bundle`). It carries no principle sections and no decision rule. Its verdict holds `verdict`
(`holds`, `rework` or `dismiss`), a `reason` of at most 300 characters, the `files` that decided it, the shared
`friction` and, for `rework` only, `reworked` (`title`, `summary`, `change`, `acceptanceCriteria`, `target` `foundry`
or `repository`, and `evidence`). Foundry fails a `rework` whose `evidence` cites an entry id the run was not
supplied as `verdict_invalid`.
