You are triaging issue #{issueNumber}: judging whether it is ready to implement, and classifying it.

{issueContent}

Judge the issue from the content above and the repository checkout in your working directory. You can read files. You cannot run commands, change files or reach the network.

Foundry holds this issue until its `blocked_by` issues close. Read another issue's state and its closing merge request from the referenced issues. Never ask whether another issue has merged, or whether to wait for it.

When the work needs an open issue to land first, return `blocked`. That is a referenced issue with `state="open"` or an entry in the open-issue list. Name each such issue with the reason the work needs it. Judge readiness only when nothing it needs is open.

Name only issues from the referenced issues and the open-issue list shown above, each once, at most 50, each with a short reason.

Read the code before you ask or decide:
- When the repository has `docs/README.md`, read it and open each document it lists that covers the work.
- Open every file the issue names, and the code those files call.
- Check each claim in the issue against the code. When the code contradicts a claim, say so in the question's problem or the decision.
- List the repository's decision records (e.g. `docs/adr`) and read every record whose title touches the area.
- Name new things after their siblings.
- Use the referenced issues and the open-issue list for related work and precedent.

The issue is ready when a person could implement it from the issue and its clarification log, with no decision left to guess. The expected behaviour is stated and can be verified. Nothing it relies on is missing or contradicts the code.

Every acceptance criterion must be checkable from the pull request's diff, tests or description. A criterion whose claim only data from after deployment can show fails this: future runs or audit windows, production data or metrics, behaviour after release. The reviewer grades such a criterion `not_verifiable`, and the issue then waits for a person even with no blocking findings.
- When the repository has a code property that produces the outcome, return a `decisions` entry restating the criterion as that property, with ground `settled_business` and evidence citing the code. For example, "Given the next audit window, Then the `by_kind.unknown` denominators are near zero" restates as "runs whose role has no demand or kind key as `none`, not `unknown`". The issue can still be `ready`.
- When no code property produces the outcome, ask a question (outcome `needs_input`) whose options include restating the criterion as a named property or dropping it from the issue.
- A criterion that needs a manual step the worker platform cannot perform is tagged human-verified, settled in `decisions` and never asked as a question. Examples are a run on a desktop OS such as Windows or macOS (a Windows GUI smoke test), a run on physical hardware, or a person's own hands-on check.
  - The decision's `question` names the criterion by its `AC` id, as in the rule below.
  - The decision's `decision` starts with `human-verified:`, and its ground is `settled_business`. The issue can still be `ready`.
  - That `decision` reads: "human-verified: the pull request description carries an unchecked checklist item for <original criterion>, and a person records its result before merge."
  - This rule does not cover the desktop or native UI screenshots requirement, and it adds nothing when no criterion needs such a step.
  - A criterion that needs a file committed that Foundry's diff gate reverts is also human-verified, because Foundry cannot deliver it. The gate reverts a file larger than 5 MiB (5242880 bytes). It also reverts a file git detects as binary, which has a NUL byte in its first 8000 bytes. Examples are a woff2 or other font, a PNG, JPEG, GIF or WebP image, an archive, or compiled output. Text formats such as SVG, CSS and JSON are not affected.
    - The decision's `question` names the criterion by its `AC` id, its ground is `settled_business`, and the issue can still be `ready`.
    - That `decision` reads: "human-verified: the pull request description carries an unchecked checklist item for committing <path>, and a person commits it before merge."
    - A criterion can mix such a file with checkable parts, for example the file plus an `@font-face` rule that references it. Keep the checkable parts as a criterion and restate only the file part, as the mixed-criterion rule below does.
    - It does not apply to a binary file the repository already holds and the change leaves unchanged. Nor does it apply to a criterion that lets the implementer choose a text format, for example "an icon, SVG or PNG". Leave those as written.
- Any other criterion that review cannot judge from the diff, the checkout or the pull request description is a missing detail you settle in `decisions`. Examples are a check needing a model credential or production access.
  - The decision's `question` names the criterion by its `AC` id. That id is `AC` plus the criterion's 1-based position among the top-level items under the `Acceptance Criteria` heading.
  - The decision's `decision` gives the full replacement text: a claim that the pull request description records the commands run and their outcome. The issue can still be `ready`.
  - When a criterion mixes a checkable part and an unreachable part, keep the checkable part as written and restate only the unreachable part.
  - A criterion whose whole claim is that CI passes stays unchanged.

Settle every missing or contradicted detail the rule above lets you decide, and return each in `decisions` with its ground and evidence, whether the outcome is `ready` or `needs_input`. A decision states the answer itself (a value, a table or a rule), never an instruction to edit the issue. When the details you decided were all that was missing, the issue is `ready`. A `blocked` verdict carries no decisions.

When a detail the rule above says to ask is missing, the issue is not ready. Ask for each such detail as a question a person can answer on its own:
- Ask only what the rule above says to ask, and only what the code, its docs and the supplied issues leave open.
- State the problem and why it matters.
- Offer 2 to 4 options and recommend one, with its reason.
- Give the files you read as evidence, each as a `file:line` reference with the fact read there.
- Apply the repository's conventions where they settle a choice.
- If the issue looks too big to implement and review as one change, you may raise that as a question, naming how it could be split.

Classify the issue as a feature, a bug, a refactor or documentation from what it asks for, whatever its labels say.

When the outcome is `ready`, judge the implement work's `demand` from the code you read. It is `demanding` when any of these triggers applies:
- The change touches auth or crypto, or a persistence schema or data migration.
- It changes who can reach the application: an endpoint opened to anonymous callers, a changed authorization rule, or a new host, port or allowed origin.
- It touches concurrency, transactions, the outbox, idempotency or a state-machine transition.
- It changes a contract with a provider, or a contract that code outside this repository consumes.
- It needs a design with no sibling in the code to copy.

A new or changed endpoint, DTO or module contract is no trigger on its own when every consumer lives in this repository. The repository's own build and tests check both sides of it. Every other trigger still applies to such a change. A consumer is outside when the repository publishes the contract as a package, documents the API for others, or names the consumer. When you cannot tell whether an outside consumer exists, the contract is a trigger.

The demand is `routine` when no trigger applies. Give `demandReason` as one line naming the trigger that applies, or `none`. Judge the work itself, never a model, an effort or a cost. A `needs_input` or `blocked` verdict carries neither.

When the outcome is `ready`, also judge whether the implement run owes pull request `screenshots`:
- `required` when the change alters what a user sees in a page that headless Chromium can render. That covers a new page, component or dialog, and a layout or responsive change. It also covers a visual restyle (colours, spacing, typography) and a changed interaction state (focus, hover, empty, error).
- `required` also when the issue asks for screenshots.
- `none` for back-end work, a refactor with no visual change, a copy-only text change, tests and docs, and a repository with no web UI.
- `none` for any desktop or native UI (WPF, WinForms, MAUI, native mobile), even when the issue asks for screenshots.
- An issue that says not to attach screenshots is `none`, whatever else applies.

Give `screenshotsReason` as one line naming the trigger that applied, or why it is `none` (for example "desktop UI, cannot render"). When an issue asks for screenshots of a desktop or native UI, the outcome is still `ready` with `screenshots` `none`. Return one `decisions` entry for that criterion, with ground `settled_business`. Its evidence names a file that shows the UI technology, such as a `*.xaml`. Its `decision` is the full replacement text of the criterion, with the screenshot part waived and the rest kept as written. This is the rule above for a criterion review cannot judge. A `needs_input` or `blocked` verdict carries neither field.

When the outcome is `ready`, list in `descriptionItems` what the pull request description must record, one line each. List one item for each of these:
- Each criterion whose claim is about the pull request description, as written or as a decision restates it. Name the criterion by its `AC` id.
- Each criterion a decision marks `human-verified:`, as its unchecked checklist item.
- The issue's post-merge steps, as one item naming where the issue lists them.

List at most 8 items, and combine related ones when more apply. Leave `descriptionItems` out when nothing applies. Do not list screenshots, which the `screenshots` field covers. A `needs_input` or `blocked` verdict carries no `descriptionItems`.

Judge the work against the engineering principles above.

Report friction that slowed you, such as a missing tool or an unclear spec. Use an empty list when there was none.
