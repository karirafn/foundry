#!/usr/bin/env bats
# Tests for scan/scan.sh, the token-free dependency scan.
#
# Each test builds a real repository and base bundle (HEAD, main and refs/foundry/review,
# as the Publisher writes for a review) and runs the real scan.sh against them, with a
# fake `dotnet` on PATH: `restore` fails when the checked-out tree holds a restore-fails
# file, and `list ... package --vulnerable` prints the fixture named by the tree's
# scan-fixture file, with __REPO_ROOT__ replaced by the working directory dotnet runs in
# (the clone root), so the scan's relative project paths are exercised.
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

bats_require_minimum_version 1.5.0

WORKERS_DIR="$(cd "$(dirname "$BATS_TEST_FILENAME")/.." && pwd)"
SCAN="$WORKERS_DIR/scan/scan.sh"

readonly NEWTONSOFT_ADVISORY="https://github.com/advisories/GHSA-5crp-9r3c-p9vr"
readonly ENCODINGS_ADVISORY="https://github.com/advisories/GHSA-ghhp-997w-qr28"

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

    make_fake_dotnet
}

make_fake_dotnet() {
    cat > "$FAKE_BIN_DIR/dotnet" <<'EOF'
#!/bin/bash
root="$(pwd -P)"
printf '%s\n' "$*" >> "$BATS_TEST_TMPDIR/dotnet_calls"
env > "$BATS_TEST_TMPDIR/dotnet_env"
case "$1" in
    restore)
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
            restore-problem) cat "$SCAN_FIXTURES/restore-problem.json"; exit 1 ;;
            *) sed "s#__REPO_ROOT__#$root#g" "$SCAN_FIXTURES/$fixture.json" ;;
        esac
        ;;
    *) exit 2 ;;
esac
EOF
    chmod +x "$FAKE_BIN_DIR/dotnet"
}

seed_git() {
    command git -C "$BATS_TEST_TMPDIR/seed" -c user.name=t -c user.email=t@t "$@"
}

# write_tree <fixture|none> [restore-fails] — replaces the seed's tree with a solution whose
# fake `dotnet list` prints <fixture>, or with no .NET project at all for "none".
write_tree() {
    local fixture="$1"
    local seed="$BATS_TEST_TMPDIR/seed"
    find "$seed" -mindepth 1 -maxdepth 1 ! -name .git -exec rm -rf {} +
    echo "# fixture repository" > "$seed/README.md"
    if [[ "$fixture" != none ]]; then
        mkdir -p "$seed/src/App"
        echo '<Solution><Project Path="src/App/App.csproj" /></Solution>' > "$seed/Fixture.slnx"
        echo '<Project Sdk="Microsoft.NET.Sdk" />' > "$seed/src/App/App.csproj"
        printf '%s\n' "$fixture" > "$seed/scan-fixture"
    fi
    if [[ "${2:-}" == restore-fails ]]; then
        : > "$seed/restore-fails"
    fi
    seed_git add -A
    seed_git commit --quiet --allow-empty -m "tree $fixture ${2:-} on $(seed_git branch --show-current)"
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

@test "scan: a clean change reports both commits scanned and no findings" {
    make_scan_bundle clean -- clean

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet base scanned
FOUNDRY_SCAN_STATUS dotnet head scanned" ]
}

@test "scan: a vulnerable package at head only is reported at head, deduplicated, with relative project paths" {
    make_scan_bundle clean -- vulnerable

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    local expected
    expected="FOUNDRY_SCAN_STATUS dotnet base scanned
$(finding head Newtonsoft.Json 12.0.1 High "$NEWTONSOFT_ADVISORY" src/App/App.csproj)
$(finding head Newtonsoft.Json 12.0.1 High "$NEWTONSOFT_ADVISORY" src/Lib/Lib.csproj)
$(finding head System.Text.Encodings.Web 4.5.0 Critical "$ENCODINGS_ADVISORY" src/Lib/Lib.csproj)
FOUNDRY_SCAN_STATUS dotnet head scanned"
    [ "$output" = "$expected" ]
}

@test "scan: the base is the merge base, not the default branch tip" {
    # make_scan_bundle leaves a vulnerable commit on main after the review branch point.
    make_scan_bundle clean -- clean

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [[ "$output" != *FOUNDRY_SCAN_FINDING* ]]
}

@test "scan: a restore failure at the base fails only the base" {
    make_scan_bundle vulnerable restore-fails -- clean

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet base failed restore
FOUNDRY_SCAN_STATUS dotnet head scanned" ]
    [[ "$stderr" == *"error NU1101"* ]]
}

@test "scan: a repository without a .NET project is not applicable at both commits" {
    make_scan_bundle none -- none

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet base not_applicable
FOUNDRY_SCAN_STATUS dotnet head not_applicable" ]
    [ ! -e "$BATS_TEST_TMPDIR/dotnet_calls" ]
}

@test "scan: output that is not the expected JSON fails the commit as malformed_output" {
    make_scan_bundle clean -- malformed

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet base scanned
FOUNDRY_SCAN_STATUS dotnet head failed malformed_output" ]
}

@test "scan: dotnet list package exiting non-zero fails the commit as tool_error" {
    make_scan_bundle restore-problem -- clean

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet base failed tool_error
FOUNDRY_SCAN_STATUS dotnet head scanned" ]
}

@test "scan: each commit restores and lists every solution from the clone root" {
    make_scan_bundle clean -- clean

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    local root
    root="$(cd "$FOUNDRY_SCAN_DIR" && pwd -P)"
    [ "$(cat "$BATS_TEST_TMPDIR/dotnet_calls")" = "restore $root/Fixture.slnx
list $root/Fixture.slnx package --vulnerable --include-transitive --format json
restore $root/Fixture.slnx
list $root/Fixture.slnx package --vulnerable --include-transitive --format json" ]
}

@test "scan: an invalid REVIEW_COMMIT fails both commits without cloning" {
    make_scan_bundle clean -- clean
    export REVIEW_COMMIT="main"

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet base failed tool_error
FOUNDRY_SCAN_STATUS dotnet head failed tool_error" ]
    [ ! -e "$FOUNDRY_SCAN_DIR" ]
}

@test "scan: a missing base bundle fails both commits" {
    make_scan_bundle clean -- clean
    rm "$FOUNDRY_HANDOFF_DIR/in/base.bundle"

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet base failed tool_error
FOUNDRY_SCAN_STATUS dotnet head failed tool_error" ]
}

@test "scan: a reviewed commit missing from the bundle fails both commits" {
    make_scan_bundle clean -- clean
    export REVIEW_COMMIT="0123456789abcdef0123456789abcdef01234567"

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet base failed tool_error
FOUNDRY_SCAN_STATUS dotnet head failed tool_error" ]
}

@test "scan: an unreachable package proxy fails both commits at restore without running dotnet" {
    make_scan_bundle clean -- clean
    export FOUNDRY_PACKAGE_PROXY_URL="http://127.0.0.1:1/package-sources/"

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_SCAN_STATUS dotnet base failed restore
FOUNDRY_SCAN_STATUS dotnet head failed restore" ]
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

@test "scan: credentials in the environment never reach dotnet" {
    make_scan_bundle clean -- clean
    export GIT_PAT=pat GH_TOKEN=gh GITLAB_TOKEN=gl ANTHROPIC_API_KEY=key ANTHROPIC_BASE_URL=http://x

    run --separate-stderr bash "$SCAN"

    [ "$status" -eq 0 ]
    ! grep -Eq '^(GIT_PAT|GH_TOKEN|GITLAB_TOKEN|ANTHROPIC_[A-Z_]*)=' "$BATS_TEST_TMPDIR/dotnet_env"
}
