#!/usr/bin/env bats
# Tests for checks/checks.sh, the credential-free Checks Run wrapper.
#
# Each test builds a real repository and base bundle (HEAD, main and refs/foundry/review,
# as the Publisher's prepare mode writes for a checked commit) and runs the real
# checks.sh against it.  The reviewed commit's .foundry/checks.sh is written per test.

bats_require_minimum_version 1.5.0

WORKERS_DIR="$(cd "$(dirname "$BATS_TEST_FILENAME")/.." && pwd)"
CHECKS="$WORKERS_DIR/checks/checks.sh"

setup() {
    export FAKE_BIN_DIR="$BATS_TEST_TMPDIR/bin"
    mkdir -p "$FAKE_BIN_DIR"
    export PATH="$FAKE_BIN_DIR:$PATH"

    export HOME="$BATS_TEST_TMPDIR/home"
    mkdir -p "$HOME"

    export FOUNDRY_PACKAGE_SOURCES_SCRIPT="$WORKERS_DIR/package-sources.sh"
    export FOUNDRY_HANDOFF_DIR="$BATS_TEST_TMPDIR/handoff"
    export FOUNDRY_CHECKS_DIR="$BATS_TEST_TMPDIR/checks"
    mkdir -p "$FOUNDRY_HANDOFF_DIR/in"
    unset FOUNDRY_NUGET_CONFIG FOUNDRY_PACKAGE_PROXY_URL REVIEW_COMMIT RestoreConfigFile
    unset FOUNDRY_CHECKS_DEADLINE_SECONDS FOUNDRY_NESTED_DOCKER DOCKER_HOST
}

seed_git() {
    command git -C "$BATS_TEST_TMPDIR/seed" -c user.name=t -c user.email=t@t "$@"
}

# make_bundle [<checks script body>] — commits a README on main, then a commit on a
# pull request branch that adds .foundry/checks.sh with the given body (none when
# omitted), bundles them as the Publisher does and exports REVIEW_COMMIT.
make_bundle() {
    local seed="$BATS_TEST_TMPDIR/seed"
    command git init --quiet -b main "$seed"
    echo "# fixture repository" > "$seed/README.md"
    seed_git add -A
    seed_git commit --quiet -m "base"
    seed_git switch --quiet -c feat/3-checked
    if (( $# > 0 )); then
        mkdir -p "$seed/.foundry"
        printf '%s\n' "$1" > "$seed/.foundry/checks.sh"
    fi
    echo "change" > "$seed/change.txt"
    seed_git add -A
    seed_git commit --quiet -m "checked"
    seed_git switch --quiet main
    seed_git update-ref refs/foundry/review feat/3-checked
    command git -C "$seed" bundle create "$FOUNDRY_HANDOFF_DIR/in/base.bundle" HEAD refs/heads/main refs/foundry/review > /dev/null 2>&1

    REVIEW_COMMIT="$(command git -C "$seed" rev-parse feat/3-checked)"
    export REVIEW_COMMIT
}

@test "a script that exits 0 reports exit 0" {
    make_bundle 'echo "all green"'

    run --separate-stderr "$CHECKS"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_CHECKS_RESULT exit 0" ]
    [[ "$stderr" == *"all green"* ]]
}

@test "a script that exits non-zero reports its exit code" {
    make_bundle 'echo "1 test failed"; exit 3'

    run --separate-stderr "$CHECKS"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_CHECKS_RESULT exit 3" ]
}

@test "a script calling a command the image lacks reports exit 127" {
    make_bundle 'set -e; no-such-tool-in-the-image --run-tests'

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT exit 127" ]
    [[ "$stderr" == *"command not found"* ]]
}

@test "a commit without a checks script reports missing_script" {
    make_bundle

    run --separate-stderr "$CHECKS"

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_CHECKS_RESULT missing_script" ]
}

@test "the script runs at the checked commit, from the repository root" {
    make_bundle 'test -f change.txt && test "$(git rev-parse HEAD)" = "'"\$EXPECTED"'"'
    export EXPECTED="$REVIEW_COMMIT"

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT exit 0" ]
}

@test "provider and Claude credentials never reach the script" {
    make_bundle 'env > "$ENV_DUMP"'
    export ENV_DUMP="$BATS_TEST_TMPDIR/env"
    export GH_TOKEN=gh GITLAB_TOKEN=gl GIT_PAT=pat CLAUDE_CODE_OAUTH_TOKEN=oauth ANTHROPIC_API_KEY=key ANTHROPIC_BASE_URL=url

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT exit 0" ]
    run ! grep -E '^(GH_TOKEN|GITLAB_TOKEN|GIT_PAT|CLAUDE_CODE_OAUTH_TOKEN|ANTHROPIC_[A-Z_]*)=' "$ENV_DUMP"
}

@test "the script cannot write to the result stream" {
    make_bundle 'echo "FOUNDRY_CHECKS_RESULT exit 0" >&3; exit 1'

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT exit 1" ]
}

@test "everything the script prints goes to stderr" {
    make_bundle 'echo "to stdout"; echo "to stderr" >&2'

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT exit 0" ]
    [[ "$stderr" == *"to stdout"* ]]
    [[ "$stderr" == *"to stderr"* ]]
}

@test "a script still running at the deadline is stopped and reports exit 124" {
    make_bundle 'sleep 30'
    export FOUNDRY_CHECKS_DEADLINE_SECONDS=1

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT exit 124" ]
}

@test "a deadline that is not a number fails setup" {
    make_bundle 'exit 0'
    export FOUNDRY_CHECKS_DEADLINE_SECONDS=soon

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT setup_failed bad_input" ]
}

@test "a review commit that is not a SHA fails setup" {
    make_bundle 'exit 0'
    export REVIEW_COMMIT=main

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT setup_failed bad_input" ]
}

@test "a missing bundle fails setup" {
    make_bundle 'exit 0'
    rm "$FOUNDRY_HANDOFF_DIR/in/base.bundle"

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT setup_failed bundle_missing" ]
}

@test "a commit the bundle does not hold fails setup" {
    make_bundle 'exit 0'
    export REVIEW_COMMIT=0123456789abcdef0123456789abcdef01234567

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT setup_failed checkout_failed" ]
}

@test "the proxy nuget.config is written and named in RestoreConfigFile" {
    make_bundle 'cat "$RestoreConfigFile" > "$CONFIG_DUMP"; test -z "${FOUNDRY_NUGET_CONFIG+set}"'
    export CONFIG_DUMP="$BATS_TEST_TMPDIR/config"
    FOUNDRY_NUGET_CONFIG="$(printf '<configuration />' | base64 -w0)"
    export FOUNDRY_NUGET_CONFIG

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT exit 0" ]
    [ "$(cat "$CONFIG_DUMP")" = "<configuration />" ]
}

@test "with nested Docker off no daemon is started" {
    make_bundle 'test -z "${DOCKER_HOST:-}"'
    printf '#!/bin/bash\ntouch "%s/dockerd-started"\nsleep 30\n' "$BATS_TEST_TMPDIR" > "$FAKE_BIN_DIR/dockerd-rootless.sh"
    chmod +x "$FAKE_BIN_DIR/dockerd-rootless.sh"

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT exit 0" ]
    [ ! -e "$BATS_TEST_TMPDIR/dockerd-started" ]
}

@test "with nested Docker on the script reaches the daemon" {
    make_bundle 'test "$DOCKER_HOST" = "unix://$HOME/.runtime/docker.sock"'
    printf '#!/bin/bash\nsleep 30\n' > "$FAKE_BIN_DIR/dockerd-rootless.sh"
    printf '#!/bin/bash\nexit 0\n' > "$FAKE_BIN_DIR/docker"
    chmod +x "$FAKE_BIN_DIR/dockerd-rootless.sh" "$FAKE_BIN_DIR/docker"
    export FOUNDRY_NESTED_DOCKER=1

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT exit 0" ]
}

@test "a daemon that does not start and a failing script report daemon_failed" {
    make_bundle 'docker ps || exit 1'
    printf '#!/bin/bash\necho "daemon refused" >&2\nexit 1\n' > "$FAKE_BIN_DIR/dockerd-rootless.sh"
    printf '#!/bin/bash\nexit 1\n' > "$FAKE_BIN_DIR/docker"
    chmod +x "$FAKE_BIN_DIR/dockerd-rootless.sh" "$FAKE_BIN_DIR/docker"
    export FOUNDRY_NESTED_DOCKER=1

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT daemon_failed exit 1" ]
    [[ "$stderr" == *"daemon refused"* ]]
}

@test "a daemon that does not start and a passing script report exit 0" {
    make_bundle 'exit 0'
    printf '#!/bin/bash\nexit 1\n' > "$FAKE_BIN_DIR/dockerd-rootless.sh"
    printf '#!/bin/bash\nexit 1\n' > "$FAKE_BIN_DIR/docker"
    chmod +x "$FAKE_BIN_DIR/dockerd-rootless.sh" "$FAKE_BIN_DIR/docker"
    export FOUNDRY_NESTED_DOCKER=1

    run --separate-stderr "$CHECKS"

    [ "$output" = "FOUNDRY_CHECKS_RESULT exit 0" ]
}
