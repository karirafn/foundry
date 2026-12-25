---
reaches: structure
---

# A Token-Free Scan Step Audits a Reviewed Change's Dependencies

## Context

A review judges what code cannot compute ([ADR 0094](0094-code-decides-claude-judges-only-what-code-cannot.md)), yet whether a change adds a package with a known vulnerability is computable.
The restricted reviewer has no Bash ([ADR 0114](0114-a-restricted-review-run-reads-a-code-prepared-packet-at-a-read-only-commit.md)), and the Publisher holds the token and ships no repository toolchain ([ADR 0100](0100-workers-hold-no-provider-credential-and-foundry-publishes.md)).
A .NET audit that reaches transitive packages needs a restore, which evaluates repository-controlled MSBuild; no monitored repository commits `packages.lock.json`.

## Decision

When a review's changed paths include a dependency manifest, Foundry runs a **scan step** after Prepare and before the review container: a container from the worker image with worker hardening, the Hand-off volume read-only, the run's Run Source Token and proxy `nuget.config`, and no provider token or Claude.
It checks out the reviewed commit from the base bundle first and audits it with each tool: `dotnet list package --vulnerable --include-transitive --format json` after a restore, and `npm audit --package-lock-only --json` in the directory of every tracked `package-lock.json`, outside `node_modules`; npm posts only the lockfile's package names and versions to the npm registry, and the scan reads the findings from the audit JSON whatever npm's exit code.
It then checks out the merge base and audits it only with each tool whose head did not scan clean (it has findings, failed or was not applicable); base findings only mark head findings as pre-existing, so a tool scanned at head with no findings prints no base status and counts as scanned with no introduced findings.
It prints raw findings and a per-tool status on stdout; C# computes the findings the change introduced, keyed by ecosystem, package and advisory, and supplies them to the reviewer with the review facts.
The host owns the scan's time limit and passes it in as a deadline; the script bounds every tool step by its own cap or the time left, so a stalled tool reports its own failure and the remaining tools and commits still report.
A scan failure never blocks the review; it routes an otherwise approved review to a person.

## Considered Options

- **A step in the review container's entrypoint**: rejected because its facts arrive only after the run, so the prompt and the dispatch-time facts could not carry them.
- **The Publisher's prepare step**: rejected by ADR 0100; the token holder would run repository-controlled restore and carry a toolchain.
- **osv-scanner with a Foundry-refreshed offline database**: rejected because the database, refresher and volume existed only to keep package names from osv.dev, while NuGet's VulnerabilityInfo resource is downloaded whole and matched on the client.
- **trivy or grype**: rejected because neither reads `.csproj`.
- **osv-scanner for JS lockfiles**: rejected because `npm audit` posts names and versions only to the npm registry that already serves those packages, and every monitored repository uses npm.
- **Static analysis (Semgrep, Opengrep)**: rejected for now because no maintained, cleanly licensed rule set exists to pin.

## Consequences

- Repository MSBuild runs in the scan container and can suppress its findings; the container holds no credential beyond the run's Run Source Token, and the diff that would do so is itself reviewed.
- A Carried Approval does not re-scan.
- Under worker egress isolation (#61) the scan container needs nuget.org, the npm registry and the Package Source Proxy.
- A repository `.npmrc` can redirect the audit endpoint, and pnpm and yarn lockfiles are not audited.

## Revisions
- 2026-11-30 — The scan also runs npm audit --package-lock-only on every tracked package-lock.json (#1398)
- 2026-12-04 — The host passes the scan a deadline that bounds every tool step (#1513)
- 2026-12-25 — The base commit is scanned only for a tool whose head scan has findings or did not scan (#1815)
