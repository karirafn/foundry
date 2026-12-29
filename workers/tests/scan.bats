#!/usr/bin/env bats
# Tests for scan/scan.sh, the token-free dependency scan.
#
# Each test builds a real repository and base bundle (HEAD, main and refs/foundry/review,
# as the Publisher writes for a review) and runs the real scan.sh against them, with a
# fake `dotnet` and a fake `npm` on PATH.  The fake dotnet's `restore` fails when the
# checked-out tree holds a restore-fails file, and `list ... package --vulnerable` prints
# the fixture named by the tree's scan-fixture file, with __REPO_ROOT__ replaced by the
# working directory dotnet runs in (the clone root), so the scan's relative project paths
# are exercised.  The fake npm prints the audit fixture named by the npm-fixture file
# beside the package-lock.json it runs for, exiting as real npm does.
#
# The fixtures in fixtures/scan/ are real `dotnet list <solution> package --vulnerable
# --include-transitive --format json` output, captured 2026-11-30 inside the worker image
# (foundry-worker built from workers/Dockerfile, SDK 11.0.100 selected) against nuget.org:
#   clean.json           — Fixture.slnx with one classlib (src/App, net11.0) using central
#                          package management, Newtonsoft.Json 13.0.3.
#   vulnerable.json      — the same with Newtonsoft.Json 12.0.1 plus src/Lib (net11.0 and
#                          netstandard2.0) that adds Microsoft.AspNetCore.Http.Abstractions
#                          2.1.0 on netstandard2.0, pulling in System.Text.Encodings.Web 4.5.0
#                          transitively; the capture directory was replaced by __REPO_ROOT__.
#   restore-problem.json — the clean solution with a project entry whose .csproj is missing;
#                          dotnet exited 1 and printed only a top-level "problems" array.
#   dcproj.json          — captured 2026-12-21 the same way with SDK 10.0.405: app/app.csproj
#                          (net10.0, Newtonsoft.Json 12.0.1) beside docker-compose.dcproj
#                          (Sdk Microsoft.Docker.Sdk); dotnet exited 1 with an error problem for
#                          the .dcproj, which is listed in projects[] without frameworks; the
#                          capture directory was replaced by __REPO_ROOT__.
#
# The npm-* fixtures are real `npm audit --package-lock-only --json` output, captured
# 2026-11-30 inside the worker image (npm 12.0.2 through its Corepack shim) against
# registry.npmjs.org, each beside the lockfile-v3 package-lock.json it audited, written by
# `npm install --package-lock-only --ignore-scripts`:
#   npm-clean.json                — dependencies {"is-number": "7.0.0"}; npm exited 0.
#   npm-vulnerable.json           — dependencies {"minimist": "1.2.0", "mkdirp": "0.5.1"}; mkdirp
#                                   nests minimist 0.0.8, so minimist has two nodes and mkdirp
#                                   is vulnerable only through it; npm exited 1.
#   npm-registry-unreachable.json — the vulnerable project audited with
#                                   --registry=http://127.0.0.1:1/; npm exited 1.
#   npm-<name>.package-lock.json  — the lockfile each audit read.

bats_require_minimum_version 1.5.0

WORKERS_DIR="$(cd "$(dirname "$BATS_TEST_FILENAME")/.." && pwd)"
SCAN="$WORKERS_DIR/scan/scan.sh"

readonly NEWTONSOFT_ADVISORY="https://github.com/advisories/GHSA-5crp-9r3c-p9vr"
readonly ENCODINGS_ADVISORY="https://github.com/advisories/GHSA-ghhp-997w-qr28"
readonly MINIMIST_CRITICAL_ADVISORY="https://github.com/advisories/GHSA-xvch-5gv4-984h"
readonly MINIMIST_MODERATE_ADVISORY="https://github.com/advisories/GHSA-vh95-rmgr-6w4m"

setup() {
    export FAKE_BIN_DIR="$BATS_TEST_TMPDIR/bin"
    mkdir -p "$FAKE_BIN_DIR"
    export PATH="$FAKE_BIN_DIR:$PATH"

    export HOME="$BATS_TEST_TMPDIR/home"
    mkdir -p "$HOME"

    export FOUNDRY_PACKAGE_SOURCES_SCRIPT="$WORKERS_DIR/package-sources.sh"
    export FOUNDRY_HANDOFF_DIR="$BATS_TEST_TMPDIR/handoff"
    export FOUNDRY_SCAN_DIR="$BATS_TEST_TMPDIR/scan"
    export SCAN_FIXTURES="$WORKERS_DIR/tests/fixtures/scan"
    mkdir -p "$FOUNDRY_HANDOFF_DIR/in"
    unset FOUNDRY_NUGET_CONFIG FOUNDRY_PACKAGE_PROXY_URL REVIEW_COMMIT BASE_DEFAULT_SHA RestoreConfigFile
    unset SCAN_AUDIT_TIMEOUT_SECONDS COREPACK_ENABLE_STRICT FOUNDRY_SCAN_DEADLINE_SECONDS

    make_fake_dotnet
    make_fake_npm
}

make_fake_dotnet() {
    cat > "$FAKE_BIN_DIR/dotnet" <<'EOF'
#!/bin/bash
root="$(pwd -P)"
printf '%s\n' "$*" >> "$BATS_TEST_TMPDIR/dotnet_calls"
env > "$BATS_TEST_TMPDIR/dotnet_env"
case "$1" in
    restore)
        if [[ -e "$root/restore-hangs" ]]; then
            sleep 30
        fi
        if [[ -e "$root/restore-fails" ]]; then
            echo "error NU1101: Unable to find package Missing.Package" >&2
            exit 1
        fi
        echo "Restored"
        ;;
    list)
        fixture="$(cat "$root/scan-fixture")"
        case "$fixture" in
            malformed) echo "Unable to read a package reference" ;;
            empty) ;;
            dcproj) sed "s#__REPO_ROOT__#$root#g" "$SCAN_FIXTURES/dcproj.json"; exit 1 ;;
            csproj-problem) sed -e "s#__REPO_ROOT__#$root#g" -e 's#docker-compose.dcproj#docker-compose.csproj#g' "$SCAN_FIXTURES/dcproj.json"; exit 1 ;;
            restore-problem) cat "$SCAN_FIXTURES/restore-problem.json"; exit 1 ;;
            *) sed "s#__REPO_ROOT__#$root#g" "$SCAN_FIXTURES/$fixture.json" ;;
        esac
        ;;
    *) exit 2 ;;
esac
EOF
    chmod +x "$FAKE_BIN_DIR/dotnet"
}

make_fake_npm() {
    cat > "$FAKE_BIN_DIR/npm" <<'EOF2'
#!/bin/bash
printf '%s %s\n' "$(pwd -P)" "$*" >> "$BATS_TEST_TMPDIR/npm_calls"
env > "$BATS_TEST_TMPDIR/npm_env"
fixture="$(cat npm-fixture)"
case "$fixture" in
    malformed) echo "npm error could not read the lockfile"; exit 1 ;;
    hangs) sleep 30 ;;
    clean) cat "$SCAN_FIXTURES/npm-clean.json" ;;
    *) cat "$SCAN_FIXTURES/npm-$fixture.json"; exit 1 ;;
esac
EOF2
    chmod +x "$FAKE_BIN_DIR/npm"
}

seed_git() {
    command git -C "$BATS_TEST_TMPDIR/seed" -c user.name=t -c user.email=t@t "$@"
}

# write_tree <fixture|none> [restore-fails] [npm:<npm fixture>[@<dir>]]... — replaces the seed's
# tree with a solution whose fake `dotnet list` prints <fixture>, or with no .NET project at all
# for "none".  Each npm: argument adds a package-lock.json (in <dir>, else at the root) whose
# fake `npm audit` prints fixtures/scan/npm-<npm fixture>.json.
write_tree() {
    local fixture="$1"
    shift
    local seed="$BATS_TEST_TMPDIR/seed"
    find "$seed" -mindepth 1 -maxdepth 1 ! -name .git -exec rm -rf {} +
    echo "# fixture repository" > "$seed/README.md"
    if [[ "$fixture" != none ]]; then
        mkdir -p "$seed/src/App"
        echo '<Solution><Project Path="src/App/App.csproj" /></Solution>' > "$seed/Fixture.slnx"
        echo '<Project Sdk="Microsoft.NET.Sdk" />' > "$seed/src/App/App.csproj"
        printf '%s\n' "$fixture" > "$seed/scan-fixture"
    fi
    local arg npm_fixture dir lockfile
    for arg in "$@"; do
        case "$arg" in
            restore-fails) : > "$seed/restore-fails" ;;
            restore-hangs) : > "$seed/restore-hangs" ;;
            npm:*)
                npm_fixture="${arg#npm:}"
                dir=.
                if [[ "$npm_fixture" == *@* ]]; then
                    dir="${npm_fixture#*@}"
                    npm_fixture="${npm_fixture%%@*}"
                fi
                mkdir -p "$seed/$dir"
                lockfile="$SCAN_FIXTURES/npm-$npm_fixture.package-lock.json"
                [[ -e "$lockfile" ]] || lockfile="$SCAN_FIXTURES/npm-clean.package-lock.json"
                cp "$lockfile" "$seed/$dir/package-lock.json"
                printf '%s\n' "$npm_fixture" > "$seed/$dir/npm-fixture"
                ;;
            *) return 1 ;;
        esac
    done
    seed_git add -A -f
    seed_git commit --quiet --allow-empty -m "tree $fixture $* on $(seed_git branch --show-current)"
}

# make_scan_bundle <base tree...> -- <head tree...> — commits the base tree on main, the
# head tree on a review branch, then one more (vulnerable) commit on main so the default
# branch tip differs from the merge base.  Writes the bundle and exports BASE_DEFAULT_SHA
# (main's tip) and REVIEW_COMMIT.
make_scan_bundle() {
    local -a base_args=() head_args=()
    while [[ "$1" != -- ]]; do
        base_args+=("$1")
        shift
    done
    shift
    head_args=("$@")

    local seed="$BATS_TEST_TMPDIR/seed"
    command git init --quiet -b main "$seed"
    write_tree "${base_args[@]}"
    seed_git switch --quiet -c feat/3-reviewed
    write_tree "${head_args[@]}"
    seed_git switch --quiet main
    write_tree vulnerable
    seed_git update-ref refs/foundry/review feat/3-reviewed
    command git -C "$seed" bundle create "$FOUNDRY_HANDOFF_DIR/in/base.bundle" HEAD refs/heads/main refs/foundry/review > /dev/null 2>&1

    BASE_DEFAULT_SHA="$(command git -C "$seed" rev-parse main)"
    REVIEW_COMMIT="$(command git -C "$seed" rev-parse feat/3-reviewed)"
    export BASE_DEFAULT_SHA REVIEW_COMMIT
}

finding() {
    printf 'FOUNDRY_SCAN_FINDING dotnet %s\t%s\t%s\t%s\t%s\t%s' "$@"
}

npm_finding() {
    printf 'FOUNDRY_SCAN_FINDING npm %s\t%s\t%s\t%s\t%s\t%s' "$@"
}

# The vulnerable npm fixture's findings in one lockfile: one line per (advisory, installed version).
npm_vulnerable_findings() {
    local commit="$1" lockfile="$2"
    printf '%s\n%s\n%s\n%s' \
        "$(npm_finding "$commit" minimist 0.0.8 critical "$MINIMIST_CRITICAL_ADVISORY" "$lockfile")" \
        "$(npm_finding "$commit" minimist 0.0.8 moderate "$MINIMIST_MODERATE_ADVISORY" "$lockfile")" \
        "$(npm_finding "$commit" minimist 1.2.0 critical "$MINIMIST_CRITICAL_ADVISORY" "$lockfile")" \
        "$(npm_finding "$commit" minimist 1.2.0 moderate "$MINIMIST_MODERATE_ADVISORY" "$lockfile")"
}

@test "scan: a tool whose head scans clean is neither restored nor reported at the base" {
    make_scan_bundle clean -- clean

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet head scanned
FOUNDRY_SCAN_STATUS npm head not_applicable
FOUNDRY_SCAN_STATUS npm base not_applicable" ]
    local root
    root="$(cd "$FOUNDRY_SCAN_DIR" && pwd -P)"
    [ "$(cat "$BATS_TEST_TMPDIR/dotnet_calls")" = "restore $root/Fixture.slnx
list $root/Fixture.slnx package --vulnerable --include-transitive --format json" ]
}

@test "scan: only the tool with head findings is scanned at the base" {
    make_scan_bundle clean npm:clean -- clean npm:vulnerable

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    local expected
    expected="FOUNDRY_SCAN_STATUS dotnet head scanned
$(npm_vulnerable_findings head package-lock.json)
FOUNDRY_SCAN_STATUS npm head scanned
FOUNDRY_SCAN_STATUS npm base scanned"
    [ "$output" = "$expected" ]
    [ "$(grep -c '^restore ' "$BATS_TEST_TMPDIR/dotnet_calls")" -eq 1 ]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/npm_calls")" -eq 2 ]
}

@test "scan: a vulnerable package at head only is reported at head, deduplicated, with relative project paths" {
    make_scan_bundle clean -- vulnerable

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    local expected
    expected="$(finding head Newtonsoft.Json 12.0.1 High "$NEWTONSOFT_ADVISORY" src/App/App.csproj)
$(finding head Newtonsoft.Json 12.0.1 High "$NEWTONSOFT_ADVISORY" src/Lib/Lib.csproj)
$(finding head System.Text.Encodings.Web 4.5.0 Critical "$ENCODINGS_ADVISORY" src/Lib/Lib.csproj)
FOUNDRY_SCAN_STATUS dotnet head scanned
FOUNDRY_SCAN_STATUS npm head not_applicable
FOUNDRY_SCAN_STATUS dotnet base scanned
FOUNDRY_SCAN_STATUS npm base not_applicable"
    [ "$output" = "$expected" ]
}

@test "scan: the base is the merge base, not the default branch tip" {
    # make_scan_bundle leaves a vulnerable commit on main after the review branch point.
    make_scan_bundle clean -- vulnerable

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [[ "$output" == *"FOUNDRY_SCAN_STATUS dotnet base scanned"* ]]
    [[ "$output" != *"FOUNDRY_SCAN_FINDING dotnet base"* ]]
}

@test "scan: a restore failure at the base fails only the base" {
    make_scan_bundle vulnerable restore-fails -- vulnerable

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    local expected
    expected="$(finding head Newtonsoft.Json 12.0.1 High "$NEWTONSOFT_ADVISORY" src/App/App.csproj)
$(finding head Newtonsoft.Json 12.0.1 High "$NEWTONSOFT_ADVISORY" src/Lib/Lib.csproj)
$(finding head System.Text.Encodings.Web 4.5.0 Critical "$ENCODINGS_ADVISORY" src/Lib/Lib.csproj)
FOUNDRY_SCAN_STATUS dotnet head scanned
FOUNDRY_SCAN_STATUS npm head not_applicable
FOUNDRY_SCAN_STATUS dotnet base failed restore
FOUNDRY_SCAN_STATUS npm base not_applicable"
    [ "$output" = "$expected" ]
    [[ "$stderr" == *"error NU1101"* ]]
}

@test "scan: a repository without a .NET project is not applicable at both commits" {
    make_scan_bundle none -- none

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet head not_applicable
FOUNDRY_SCAN_STATUS npm head not_applicable
FOUNDRY_SCAN_STATUS dotnet base not_applicable
FOUNDRY_SCAN_STATUS npm base not_applicable" ]
    [ ! -e "$BATS_TEST_TMPDIR/dotnet_calls" ]
    [ ! -e "$BATS_TEST_TMPDIR/npm_calls" ]
}

@test "scan: output that is not the expected JSON fails the commit as malformed_output" {
    make_scan_bundle clean -- malformed

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet head failed malformed_output
FOUNDRY_SCAN_STATUS npm head not_applicable
FOUNDRY_SCAN_STATUS dotnet base scanned
FOUNDRY_SCAN_STATUS npm base not_applicable" ]
}

@test "scan: dotnet list package exiting non-zero fails the commit as tool_error" {
    make_scan_bundle clean -- restore-problem

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet head failed tool_error
FOUNDRY_SCAN_STATUS npm head not_applicable
FOUNDRY_SCAN_STATUS dotnet base scanned
FOUNDRY_SCAN_STATUS npm base not_applicable" ]
}

@test "scan: a non-zero exit explained only by a project without frameworks that is not a .NET project reports scanned" {
    make_scan_bundle clean -- dcproj

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "$(finding head Newtonsoft.Json 12.0.1 High "$NEWTONSOFT_ADVISORY" app/app.csproj)
FOUNDRY_SCAN_STATUS dotnet head scanned
FOUNDRY_SCAN_STATUS npm head not_applicable
FOUNDRY_SCAN_STATUS dotnet base scanned
FOUNDRY_SCAN_STATUS npm base not_applicable" ]
}

@test "scan: a skipped project is logged on stderr by its path relative to the clone root" {
    make_scan_bundle clean -- dcproj

    run --separate-stderr bash "$SCAN"

    [[ "$stderr" == *"Scan: head skipped docker-compose.dcproj because dotnet cannot list its packages"* ]]
}

@test "scan: a non-zero exit whose problem names a .csproj fails the commit as tool_error" {
    make_scan_bundle clean -- csproj-problem

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet head failed tool_error
FOUNDRY_SCAN_STATUS npm head not_applicable
FOUNDRY_SCAN_STATUS dotnet base scanned
FOUNDRY_SCAN_STATUS npm base not_applicable" ]
}

@test "scan: each commit restores and lists every solution from the clone root" {
    make_scan_bundle clean -- vulnerable

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    local root
    root="$(cd "$FOUNDRY_SCAN_DIR" && pwd -P)"
    [ "$(cat "$BATS_TEST_TMPDIR/dotnet_calls")" = "restore $root/Fixture.slnx
list $root/Fixture.slnx package --vulnerable --include-transitive --format json
restore $root/Fixture.slnx
list $root/Fixture.slnx package --vulnerable --include-transitive --format json" ]
}

@test "scan: npm audit of a clean lockfile at head reports it scanned and skips npm at the base" {
    make_scan_bundle none npm:clean -- none npm:clean

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet head not_applicable
FOUNDRY_SCAN_STATUS npm head scanned
FOUNDRY_SCAN_STATUS dotnet base not_applicable" ]
}

@test "scan: npm audit reads a vulnerable package at head only from its JSON despite the non-zero exit" {
    make_scan_bundle none npm:clean -- none npm:vulnerable

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    local expected
    expected="FOUNDRY_SCAN_STATUS dotnet head not_applicable
$(npm_vulnerable_findings head package-lock.json)
FOUNDRY_SCAN_STATUS npm head scanned
FOUNDRY_SCAN_STATUS dotnet base not_applicable
FOUNDRY_SCAN_STATUS npm base scanned"
    [ "$output" = "$expected" ]
}

@test "scan: npm audit runs in the directory of every tracked lockfile outside node_modules" {
    make_scan_bundle none -- none npm:vulnerable@web npm:vulnerable@api npm:vulnerable@web/node_modules/dep

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    local expected
    expected="FOUNDRY_SCAN_STATUS dotnet head not_applicable
$(npm_finding head minimist 0.0.8 critical "$MINIMIST_CRITICAL_ADVISORY" api/package-lock.json)
$(npm_finding head minimist 0.0.8 critical "$MINIMIST_CRITICAL_ADVISORY" web/package-lock.json)
$(npm_finding head minimist 0.0.8 moderate "$MINIMIST_MODERATE_ADVISORY" api/package-lock.json)
$(npm_finding head minimist 0.0.8 moderate "$MINIMIST_MODERATE_ADVISORY" web/package-lock.json)
$(npm_finding head minimist 1.2.0 critical "$MINIMIST_CRITICAL_ADVISORY" api/package-lock.json)
$(npm_finding head minimist 1.2.0 critical "$MINIMIST_CRITICAL_ADVISORY" web/package-lock.json)
$(npm_finding head minimist 1.2.0 moderate "$MINIMIST_MODERATE_ADVISORY" api/package-lock.json)
$(npm_finding head minimist 1.2.0 moderate "$MINIMIST_MODERATE_ADVISORY" web/package-lock.json)
FOUNDRY_SCAN_STATUS npm head scanned
FOUNDRY_SCAN_STATUS dotnet base not_applicable
FOUNDRY_SCAN_STATUS npm base not_applicable"
    [ "$output" = "$expected" ]
    local root
    root="$(cd "$FOUNDRY_SCAN_DIR" && pwd -P)"
    [ "$(cat "$BATS_TEST_TMPDIR/npm_calls")" = "$root/api audit --package-lock-only --json
$root/web audit --package-lock-only --json" ]
}

@test "scan: a commit without package-lock.json is not applicable to npm, even with pnpm or yarn lockfiles" {
    make_scan_bundle none -- none
    # Rebuild the head with only pnpm and yarn lockfiles.
    local seed="$BATS_TEST_TMPDIR/seed"
    seed_git switch --quiet feat/3-reviewed
    echo "lockfileVersion: '9.0'" > "$seed/pnpm-lock.yaml"
    echo "# yarn lockfile v1" > "$seed/yarn.lock"
    seed_git add -A
    seed_git commit --quiet -m "pnpm and yarn lockfiles"
    seed_git update-ref refs/foundry/review feat/3-reviewed
    command git -C "$seed" bundle create "$FOUNDRY_HANDOFF_DIR/in/base.bundle" HEAD refs/heads/main refs/foundry/review > /dev/null 2>&1
    REVIEW_COMMIT="$(command git -C "$seed" rev-parse feat/3-reviewed)"

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet head not_applicable
FOUNDRY_SCAN_STATUS npm head not_applicable
FOUNDRY_SCAN_STATUS dotnet base not_applicable
FOUNDRY_SCAN_STATUS npm base not_applicable" ]
    [ ! -e "$BATS_TEST_TMPDIR/npm_calls" ]
}

@test "scan: npm output that is not audit JSON fails the commit as malformed_output" {
    make_scan_bundle none npm:clean -- none npm:malformed

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet head not_applicable
FOUNDRY_SCAN_STATUS npm head failed malformed_output
FOUNDRY_SCAN_STATUS dotnet base not_applicable
FOUNDRY_SCAN_STATUS npm base scanned" ]
}

@test "scan: one failing lockfile fails the commit's npm audit" {
    make_scan_bundle none -- none npm:clean@api npm:malformed@web

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [[ "$output" == *"FOUNDRY_SCAN_STATUS npm head failed malformed_output"* ]]
    [[ "$output" != *"FOUNDRY_SCAN_FINDING npm"* ]]
}

@test "scan: an npm audit error report fails the commit as tool_error" {
    make_scan_bundle none npm:clean -- none npm:registry-unreachable

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet head not_applicable
FOUNDRY_SCAN_STATUS npm head failed tool_error
FOUNDRY_SCAN_STATUS dotnet base not_applicable
FOUNDRY_SCAN_STATUS npm base scanned" ]
    [[ "$stderr" == *"ECONNREFUSED"* ]]
}

@test "scan: an npm audit that outlives its timeout fails the commit as tool_error" {
    make_scan_bundle none -- none npm:hangs
    export SCAN_AUDIT_TIMEOUT_SECONDS=1

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [[ "$output" == *"FOUNDRY_SCAN_STATUS npm head failed tool_error"* ]]
}

@test "scan: npm runs with Corepack strict mode off and without credentials" {
    make_scan_bundle none -- none npm:clean
    export GIT_PAT=pat GH_TOKEN=gh GITLAB_TOKEN=gl ANTHROPIC_API_KEY=key ANTHROPIC_BASE_URL=http://x

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    grep -qx 'COREPACK_ENABLE_STRICT=0' "$BATS_TEST_TMPDIR/npm_env"
    ! grep -Eq '^(GIT_PAT|GH_TOKEN|GITLAB_TOKEN|ANTHROPIC_[A-Z_]*)=' "$BATS_TEST_TMPDIR/npm_env"
}

@test "scan: an invalid REVIEW_COMMIT fails both commits without cloning" {
    make_scan_bundle clean -- clean
    export REVIEW_COMMIT="main"

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet base failed tool_error
FOUNDRY_SCAN_STATUS npm base failed tool_error
FOUNDRY_SCAN_STATUS dotnet head failed tool_error
FOUNDRY_SCAN_STATUS npm head failed tool_error" ]
    [ ! -e "$FOUNDRY_SCAN_DIR" ]
}

@test "scan: a missing base bundle fails both commits" {
    make_scan_bundle clean -- clean
    rm "$FOUNDRY_HANDOFF_DIR/in/base.bundle"

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet base failed tool_error
FOUNDRY_SCAN_STATUS npm base failed tool_error
FOUNDRY_SCAN_STATUS dotnet head failed tool_error
FOUNDRY_SCAN_STATUS npm head failed tool_error" ]
}

@test "scan: a reviewed commit missing from the bundle fails both commits" {
    make_scan_bundle clean -- clean
    export REVIEW_COMMIT="0123456789abcdef0123456789abcdef01234567"

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet base failed tool_error
FOUNDRY_SCAN_STATUS npm base failed tool_error
FOUNDRY_SCAN_STATUS dotnet head failed tool_error
FOUNDRY_SCAN_STATUS npm head failed tool_error" ]
}

@test "scan: an unreachable package proxy fails dotnet at restore without running it, and npm still audits" {
    make_scan_bundle clean npm:clean -- clean npm:clean
    export FOUNDRY_PACKAGE_PROXY_URL="http://127.0.0.1:1/package-sources/"

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet head failed restore
FOUNDRY_SCAN_STATUS npm head scanned
FOUNDRY_SCAN_STATUS dotnet base failed restore" ]
    [[ "$stderr" == *"FOUNDRY_BOOTSTRAP_FAILED stage=package-sources"* ]]
    [ ! -e "$BATS_TEST_TMPDIR/dotnet_calls" ]
}

@test "scan: FOUNDRY_NUGET_CONFIG is written and passed to dotnet as RestoreConfigFile" {
    make_scan_bundle clean -- clean
    export FOUNDRY_NUGET_CONFIG
    FOUNDRY_NUGET_CONFIG="$(printf '<configuration />' | base64 -w0)"

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    grep -qx "RestoreConfigFile=$HOME/.foundry/nuget.config" "$BATS_TEST_TMPDIR/dotnet_env"
    ! grep -q '^FOUNDRY_NUGET_CONFIG=' "$BATS_TEST_TMPDIR/dotnet_env"
    [ "$(cat "$HOME/.foundry/nuget.config")" = "<configuration />" ]
}

@test "scan: with FOUNDRY_NUGET_CONFIG set, restore gets --configfile and list package gets --config" {
    make_scan_bundle clean -- clean
    export FOUNDRY_NUGET_CONFIG
    FOUNDRY_NUGET_CONFIG="$(printf '<configuration />' | base64 -w0)"

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    local root
    root="$(cd "$FOUNDRY_SCAN_DIR" && pwd -P)"
    [ "$(cat "$BATS_TEST_TMPDIR/dotnet_calls")" = "restore $root/Fixture.slnx --configfile $HOME/.foundry/nuget.config
list $root/Fixture.slnx package --vulnerable --include-transitive --format json --config $HOME/.foundry/nuget.config" ]
}

@test "scan: credentials in the environment never reach dotnet" {
    make_scan_bundle clean -- clean
    export GIT_PAT=pat GH_TOKEN=gh GITLAB_TOKEN=gl ANTHROPIC_API_KEY=key ANTHROPIC_BASE_URL=http://x

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    ! grep -Eq '^(GIT_PAT|GH_TOKEN|GITLAB_TOKEN|ANTHROPIC_[A-Z_]*)=' "$BATS_TEST_TMPDIR/dotnet_env"
}

@test "scan: dotnet list package printing nothing fails the commit as malformed_output" {
    make_scan_bundle clean -- empty

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [[ "$output" == *"FOUNDRY_SCAN_STATUS dotnet head failed malformed_output"* ]]
}

@test "scan: a restore that outlives the deadline fails dotnet, and every remaining tool and commit still reports" {
    make_scan_bundle clean restore-hangs -- clean restore-hangs npm:clean
    export FOUNDRY_SCAN_DEADLINE_SECONDS=3

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet head failed restore
FOUNDRY_SCAN_STATUS npm head failed tool_error
FOUNDRY_SCAN_STATUS dotnet base failed restore
FOUNDRY_SCAN_STATUS npm base not_applicable" ]
}

@test "scan: a deadline already spent fails every tool and commit without running any" {
    make_scan_bundle clean npm:clean -- clean npm:clean
    export FOUNDRY_SCAN_DEADLINE_SECONDS=0

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet head failed restore
FOUNDRY_SCAN_STATUS npm head failed tool_error
FOUNDRY_SCAN_STATUS dotnet base failed restore
FOUNDRY_SCAN_STATUS npm base failed tool_error" ]
    [ ! -e "$BATS_TEST_TMPDIR/dotnet_calls" ]
    [ ! -e "$BATS_TEST_TMPDIR/npm_calls" ]
}

@test "scan: an unset deadline variable means 840 seconds" {
    make_scan_bundle clean -- clean

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [[ "$stderr" == *"Scan: deadline 840s"* ]]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet head scanned
FOUNDRY_SCAN_STATUS npm head not_applicable
FOUNDRY_SCAN_STATUS npm base not_applicable" ]
}

@test "scan: a deadline that is not a non-negative integer fails every tool and commit as tool_error" {
    make_scan_bundle clean -- clean
    export FOUNDRY_SCAN_DEADLINE_SECONDS=soon

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [[ "$stderr" == *"FOUNDRY_SCAN_DEADLINE_SECONDS"* ]]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet base failed tool_error
FOUNDRY_SCAN_STATUS npm base failed tool_error
FOUNDRY_SCAN_STATUS dotnet head failed tool_error
FOUNDRY_SCAN_STATUS npm head failed tool_error" ]
}
