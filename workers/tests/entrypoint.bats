#!/usr/bin/env bats
# Tests for entrypoint.sh.
# All fake binaries are written into a per-test temp dir ($FAKE_BIN_DIR) so the
# committed helpers/ directory is never modified and tests are safe under parallel
# execution.

bats_require_minimum_version 1.5.0

ENTRYPOINT="$(cd "$(dirname "$BATS_TEST_FILENAME")/.." && pwd)/entrypoint.sh"
PACKAGE_SOURCES="$(cd "$(dirname "$BATS_TEST_FILENAME")/.." && pwd)/package-sources.sh"

# Testcontainers connection environment owned by start_rootless_dockerd.
TESTCONTAINERS_CONNECTION_VARS=(
    TESTCONTAINERS_HOST_OVERRIDE
    TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE
    TESTCONTAINERS_RYUK_DISABLED
    TESTCONTAINERS_RYUK_CONTAINER_IMAGE
    TESTCONTAINERS_HUB_IMAGE_NAME_PREFIX
    TESTCONTAINERS_RYUK_PRIVILEGED
    TESTCONTAINERS_RYUK_CONTAINER_PRIVILEGED
    TESTCONTAINERS_REUSE_ENABLE
    TESTCONTAINERS_FUTURE_SETTING
)

# Prints $PATH with every directory that holds <name> replaced by a shadow directory
# of symlinks to all its other entries (dotfiles included), so `command -v <name>`
# no longer finds it while every sibling tool still resolves. Other entries (also
# empty ones and missing directories) are kept as they are, in order. Shadows go
# under the current test's temp dir, or the file's when called from setup_file.
# A plain fake in $FAKE_BIN_DIR cannot hide a real binary: command -v skips a
# non-executable file and reports a function, so the real directory must leave PATH.
shadow_from_path() (
    local name="$1"
    shopt -s nullglob dotglob
    local shadow_root
    shadow_root="$(mktemp -d "${BATS_TEST_TMPDIR:-$BATS_FILE_TMPDIR}/path-shadow.XXXXXX")" || return 1
    local rest="$PATH" dir result="" separator="" index=0
    while :; do
        dir="${rest%%:*}"
        if [ -n "$dir" ] && { [ -e "$dir/$name" ] || [ -L "$dir/$name" ]; }; then
            local source_dir shadow_dir="$shadow_root/$index" entry
            source_dir="$(cd "$dir" && pwd)" || return 1
            local entries=()
            for entry in "$source_dir"/*; do
                [ "${entry##*/}" = "$name" ] || entries+=("$entry")
            done
            mkdir "$shadow_dir" || return 1
            if [ "${#entries[@]}" -gt 0 ]; then
                ln -s "${entries[@]}" "$shadow_dir/" || return 1
            fi
            dir="$shadow_dir"
        fi
        result+="$separator$dir"
        separator=":"
        index=$((index + 1))
        [[ "$rest" == *:* ]] || break
        rest="${rest#*:}"
    done
    printf '%s\n' "$result"
)

setup_file() {
    # Worker images ship the real dockerd-rootless.sh; tests that assume it is absent
    # (as on CI) would otherwise start real rootless daemons and exhaust the worker's
    # PID limit. Shadow it once per file so every test sees the CI host.
    local shadowed_path
    shadowed_path="$(shadow_from_path dockerd-rootless.sh)" || return 1
    export PATH="$shadowed_path"
}

setup() {
    local leaked_dockerd
    if leaked_dockerd="$(command -v dockerd-rootless.sh)"; then
        echo "dockerd-rootless.sh is still on PATH at $leaked_dockerd; shadow_from_path missed it" >&2
        return 1
    fi

    # Create a per-test fake-bin directory and prepend it to PATH so fakes
    # shadow real binaries without touching committed files.
    export FAKE_BIN_DIR="$BATS_TEST_TMPDIR/bin"
    /bin/mkdir -p "$FAKE_BIN_DIR"
    export PATH="$FAKE_BIN_DIR:$PATH"
    export DOCKER_RETRY_COUNT=3
    export DOCKER_RETRY_SLEEP=0

    # The entrypoint deletes ~/.claude/settings.json (and $CLAUDE_CONFIG_DIR/settings.json)
    # on every start, so isolate HOME and drop any ambient CLAUDE_CONFIG_DIR — a local bats
    # run must never touch the developer's own Claude Code settings.
    export HOME="$BATS_TEST_TMPDIR/home"
    /bin/mkdir -p "$HOME/.claude"
    unset CLAUDE_CONFIG_DIR CLAUDE_SECURESTORAGE_CONFIG_DIR

    # Full-entrypoint tests run as the non-root CI user, so they exercise the non-root
    # phase, which first verifies /etc/claude-code/managed-settings.json via stat. Fake a
    # valid root-owned 0644 file (see make_fake_stat) rather than provisioning a live
    # managed policy in the runner's own /etc.
    make_fake_stat

    # The image bakes the real toolchain report at /opt/foundry/toolchain.sh; inside a live
    # worker it would take seconds per test, so every test gets a fast fake (see make_fake_toolchain).
    make_fake_toolchain 'FOUNDRY_TOOLCHAIN [{"name":"node","version":"22.22.3"}]' 0
    export FOUNDRY_TOOLCHAIN_SCRIPT="$BATS_TEST_TMPDIR/toolchain.sh"

    # The image bakes the package-source helpers at /opt/foundry/package-sources.sh; the
    # entrypoint sources the repository's copy instead.
    export FOUNDRY_PACKAGE_SOURCES_SCRIPT="$PACKAGE_SOURCES"

    # Full-entrypoint tests resolve the run's role plugins before cloning. Point the
    # entrypoint at a per-test roles tree holding the implement and shared plugins
    # (the image bakes the real one at /opt/foundry/roles).
    make_role_fixture "$BATS_TEST_TMPDIR/roles" implement shared
    export FOUNDRY_ROLES_DIR="$BATS_TEST_TMPDIR/roles"
    export WORKER_ROLE="implement"
    # The operator switch (ADR 0110); tests that need the nested daemon set it themselves.
    unset FOUNDRY_NESTED_DOCKER
    export WORKER_CAPABILITY="full"
    unset REVIEW_COMMIT RUN_SUBJECT SOURCE_COMMIT WORKER_CODE_INTELLIGENCE
    # Roles that carry Language Rules get WORKER_LANGUAGE_RULES=on from Foundry; tests that need it set it themselves.
    # The image bakes the language folders at /opt/foundry/languages; the entrypoint reads the repository's copy.
    unset WORKER_LANGUAGE_RULES
    export FOUNDRY_LANGUAGES_DIR="$(cd "$(dirname "$BATS_TEST_FILENAME")/.." && pwd)/languages"
    # Inside a live worker the hook's default state directory holds the agent's own delivery log.
    export FOUNDRY_LANGUAGE_RULES_DIR="$BATS_TEST_TMPDIR/language-rules"

    # The suite also runs inside a live worker, whose /workspace is the agent's own
    # checkout (and whose image restores any solution found there).  Redirect the
    # entrypoint's clone target to a per-test directory the fake git clone creates.
    export FOUNDRY_WORKSPACE_DIR="$BATS_TEST_TMPDIR/workspace"

    # The entrypoint clones the base bundle the Publisher leaves on the Hand-off volume.
    # Fake-git tests only need it to exist; the bundle tests write a real one.
    export FOUNDRY_HANDOFF_DIR="$BATS_TEST_TMPDIR/handoff"
    /bin/mkdir -p "$FOUNDRY_HANDOFF_DIR/in"
    : > "$FOUNDRY_HANDOFF_DIR/in/base.bundle"
    # Foundry uploads the run's system prompt as a file on the same volume.
    printf 'test-system' > "$FOUNDRY_HANDOFF_DIR/in/system-prompt.md"

    # Inside a live worker the passwd home holds the rootless dockerd's runtime dir, so
    # answer `getent passwd <uid>` with a per-test home (see make_fake_getent).
    make_fake_getent "$BATS_TEST_TMPDIR/passwd-home"

    # Derive the expected runtime home the same way production does — via the
    # passwd database — so tests remain correct even when the runner sets a
    # custom $HOME that differs from the passwd entry.
    EXPECTED_RUNTIME_HOME="$(getent passwd "$(id -u)" | cut -d: -f6)"

    # Load start_rootless_dockerd directly from the entrypoint — no path redirect
    # needed because XDG_RUNTIME_DIR is a passwd-sourced path, and the fake passwd
    # home is a per-test directory the test user owns.
    load_function
}

# Fake `getent` that answers `passwd <current uid>` with a home of $1 and defers to the
# real binary for every other query, so the passwd-derived runtime dir never resolves
# to the live worker's (whose rootless dockerd keeps its socket and state there).
make_fake_getent() {
    local fake_home="$1"
    local real_getent uid entry
    real_getent="$(command -v getent)"
    uid="$(id -u)"
    entry="$(id -un):x:${uid}:$(id -g)::${fake_home}:/bin/bash"
    /bin/mkdir -p "$fake_home"
    cat > "$FAKE_BIN_DIR/getent" <<EOF
#!/bin/bash
if [[ "\$#" -eq 2 && "\$1" == "passwd" && "\$2" == "${uid}" ]]; then
    printf '%s\\n' '${entry}'
    exit 0
fi
exec "${real_getent}" "\$@"
EOF
    chmod +x "$FAKE_BIN_DIR/getent"
}

# Fake `stat` that answers for the managed settings file only and defers to the real
# binary for every other path.  FAKE_MANAGED_STAT is the "<uid> <octal mode>" it prints
# (default: a valid root-owned 0644 file); FAKE_MANAGED_STAT=missing makes it fail as
# for a nonexistent file.
make_fake_stat() {
    local real_stat
    real_stat="$(command -v stat)"
    cat > "$FAKE_BIN_DIR/stat" <<EOF
#!/bin/bash
if [[ "\${!#}" == "/etc/claude-code/managed-settings.json" ]]; then
    case "\${FAKE_MANAGED_STAT:-0 644}" in
        missing) echo "stat: cannot statx '/etc/claude-code/managed-settings.json': No such file or directory" >&2; exit 1 ;;
        *) printf '%s\\n' "\${FAKE_MANAGED_STAT:-0 644}"; exit 0 ;;
    esac
fi
exec "${real_stat}" "\$@"
EOF
    chmod +x "$FAKE_BIN_DIR/stat"
}

# make_role_fixture <roles_dir> <role>... — writes a minimal plugin manifest for each
# named role under <roles_dir>.
make_role_fixture() {
    local roles_dir="$1"
    shift
    local role
    for role in "$@"; do
        /bin/mkdir -p "$roles_dir/$role/.claude-plugin"
        printf '{"name":"foundry-role-%s","description":"fixture"}\n' "$role" \
            > "$roles_dir/$role/.claude-plugin/plugin.json"
    done
}

# Loads start_rootless_dockerd, and the clear_docker_environment it calls, from
# entrypoint.sh into the current shell.
load_function() {
    local func_name func_body
    for func_name in clear_docker_environment start_rootless_dockerd; do
        func_body="$(awk "/^${func_name}\\(\\)/,/^\\}/" "$ENTRYPOINT" "$PACKAGE_SOURCES")"
        eval "$func_body"
    done
}

teardown() {
    # Kill any background jobs left by the test
    jobs -p | xargs -r kill 2>/dev/null || true
    # Clean up the runtime dir created by the function under test.
    # Use the same passwd-derived home as production so the correct dir is
    # removed even when $HOME differs from the passwd entry on the runner.
    rm -rf "${EXPECTED_RUNTIME_HOME}/.runtime"
    # A run with no subject leaves its source checkout read-only; make it removable again.
    if [ -d "${FOUNDRY_WORKSPACE_DIR:-}" ]; then
        chmod -R u+w "$FOUNDRY_WORKSPACE_DIR" 2>/dev/null || true
    fi
}

# ---------------------------------------------------------------------------
# Helper: write a fake dockerd-rootless.sh that exits immediately
# ---------------------------------------------------------------------------
make_fake_dockerd_success() {
    cat > "$FAKE_BIN_DIR/dockerd-rootless.sh" <<'EOF'
#!/bin/bash
# Fake: exits 0 immediately (daemon "starts" instantly)
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/dockerd-rootless.sh"
}

# Helper: write a fake docker CLI that always reports a healthy daemon
make_fake_docker_healthy() {
    cat > "$FAKE_BIN_DIR/docker" <<'EOF'
#!/bin/bash
# Fake: 'docker -H <sock> version' returns success
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/docker"
}

# Helper: write a fake docker CLI that always fails (simulates daemon not ready)
make_fake_docker_unhealthy() {
    cat > "$FAKE_BIN_DIR/docker" <<'EOF'
#!/bin/bash
# Fake: daemon not ready
exit 1
EOF
    chmod +x "$FAKE_BIN_DIR/docker"
}

# Helper: write a fake dockerd-rootless.sh that hangs (background process)
make_fake_dockerd_background() {
    cat > "$FAKE_BIN_DIR/dockerd-rootless.sh" <<'EOF'
#!/bin/bash
# Fake daemon: close FD 3 (BATS' output fd) so the test harness does not block
# waiting on this backgrounded child, then stay alive briefly so the readiness
# poll observes a live daemon before exiting.
exec 3>&- 2>/dev/null || true
sleep 5
EOF
    chmod +x "$FAKE_BIN_DIR/dockerd-rootless.sh"
}

# ---------------------------------------------------------------------------
# Test 1 — happy path: daemon starts, socket becomes ready, DOCKER_HOST exported
# ---------------------------------------------------------------------------
@test "start_rootless_dockerd exports DOCKER_HOST when daemon becomes ready" {
    make_fake_dockerd_background
    make_fake_docker_healthy

    run start_rootless_dockerd
    [ "$status" -eq 0 ]
    # The function must print that it started successfully
    [[ "$output" == *"Rootless dockerd is ready"* ]]
}

@test "start_rootless_dockerd exports TESTCONTAINERS_HOST_OVERRIDE=127.0.0.1 when daemon becomes ready" {
    make_fake_dockerd_background
    make_fake_docker_healthy

    # Call in the same shell so we can inspect exported vars
    start_rootless_dockerd
    # Published ports of nested containers are reachable only on the worker's
    # loopback (pinned to IPv4 because the name localhost may resolve to ::1 first), not
    # on the bridge gateway Testcontainers would otherwise pick.
    [ "${TESTCONTAINERS_HOST_OVERRIDE:-}" = "127.0.0.1" ]
}

@test "start_rootless_dockerd leaves only TESTCONTAINERS_HOST_OVERRIDE of the inherited TESTCONTAINERS_ variables when daemon becomes ready" {
    make_fake_dockerd_background
    make_fake_docker_healthy
    local name
    for name in "${TESTCONTAINERS_CONNECTION_VARS[@]}"; do
        export "$name=inherited.example"
    done

    # Call in the same shell so we can inspect exported vars
    start_rootless_dockerd

    local survivors
    survivors="$(compgen -e | grep '^TESTCONTAINERS_' | sort | tr '\n' ' ' || true)"
    [ "$survivors" = "TESTCONTAINERS_HOST_OVERRIDE " ] || { echo "survivors: $survivors" >&2; return 1; }
    [ "$TESTCONTAINERS_HOST_OVERRIDE" = "127.0.0.1" ]
}

@test "start_rootless_dockerd sets DOCKER_HOST to the socket under XDG_RUNTIME_DIR" {
    make_fake_dockerd_background
    make_fake_docker_healthy

    # Call in the same shell so we can inspect exported vars
    start_rootless_dockerd
    # Assert against the concrete expected path derived from the passwd database
    # (same derivation as production) so a regression that changes both the
    # production path and the env var in lock-step is still caught.
    expected_sock="unix://${EXPECTED_RUNTIME_HOME}/.runtime/docker.sock"
    [ "$DOCKER_HOST" = "$expected_sock" ]
}

@test "start_rootless_dockerd creates XDG_RUNTIME_DIR before starting daemon" {
    make_fake_dockerd_background
    make_fake_docker_healthy

    # The function pins XDG_RUNTIME_DIR to <passwd-home>/.runtime.
    # Remove the dir so the function must re-create it.
    local expected_dir="${EXPECTED_RUNTIME_HOME}/.runtime"
    rm -rf "$expected_dir"
    start_rootless_dockerd
    [ -d "$expected_dir" ]
}

@test "start_rootless_dockerd creates XDG_RUNTIME_DIR with mode 0700" {
    make_fake_dockerd_background
    make_fake_docker_healthy

    local expected_dir="${EXPECTED_RUNTIME_HOME}/.runtime"
    rm -rf "$expected_dir"
    start_rootless_dockerd
    # stat --format=%a is available on Linux (GNU coreutils)
    local perms
    perms="$(stat --format='%a' "$expected_dir")"
    [ "$perms" = "700" ]
}

@test "start_rootless_dockerd creates a writable XDG_RUNTIME_DIR" {
    make_fake_dockerd_background
    make_fake_docker_healthy

    local expected_dir="${EXPECTED_RUNTIME_HOME}/.runtime"
    rm -rf "$expected_dir"
    start_rootless_dockerd
    [ -w "$expected_dir" ]
}

@test "start_rootless_dockerd is a no-op when dockerd-rootless.sh is absent" {
    # No fake written — command -v finds nothing in FAKE_BIN_DIR or PATH

    run start_rootless_dockerd
    [ "$status" -eq 0 ]
    # No daemon output should appear
    [[ "$output" != *"Starting rootless dockerd"* ]]
    [[ "$output" != *"Rootless dockerd is ready"* ]]
}

@test "start_rootless_dockerd does not export DOCKER_HOST when dockerd-rootless.sh is absent" {
    unset DOCKER_HOST

    # Call directly (not via run) so exported vars are visible
    start_rootless_dockerd
    [ -z "${DOCKER_HOST:-}" ]
}

@test "start_rootless_dockerd does not export TESTCONTAINERS_HOST_OVERRIDE when dockerd-rootless.sh is absent" {
    export TESTCONTAINERS_HOST_OVERRIDE="inherited.example"

    # Call directly (not via run) so exported vars are visible
    start_rootless_dockerd
    [ -z "${TESTCONTAINERS_HOST_OVERRIDE:-}" ]
}

@test "start_rootless_dockerd unsets inherited Testcontainers connection variables when dockerd-rootless.sh is absent" {
    local name
    for name in "${TESTCONTAINERS_CONNECTION_VARS[@]}"; do
        export "$name=inherited.example"
    done

    # Call directly (not via run) so exported vars are visible
    start_rootless_dockerd

    for name in "${TESTCONTAINERS_CONNECTION_VARS[@]}"; do
        [ -z "${!name:-}" ] || { echo "$name survived: ${!name}" >&2; return 1; }
    done
}

# ---------------------------------------------------------------------------
# Test 2 — timeout path: daemon never becomes ready → exit non-zero
# ---------------------------------------------------------------------------
@test "start_rootless_dockerd exits non-zero on readiness timeout" {
    make_fake_dockerd_background
    make_fake_docker_unhealthy

    run start_rootless_dockerd
    [ "$status" -ne 0 ]
}

@test "start_rootless_dockerd prints diagnostic message on timeout" {
    make_fake_dockerd_background
    make_fake_docker_unhealthy

    run start_rootless_dockerd
    [[ "$output" == *"timed out"* ]] || [[ "$output" == *"Timed out"* ]]
}

# ---------------------------------------------------------------------------
# AC4 — DOCKER_HOST uses a unix:// URI so Testcontainers .NET derives the
# correct Ryuk socket bind-mount path without TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE.
# (Testcontainers checks the URI scheme; "unix" → extracts AbsolutePath as source)
# ---------------------------------------------------------------------------
@test "start_rootless_dockerd exports DOCKER_HOST as a unix:// URI for Testcontainers Ryuk compat" {
    make_fake_dockerd_background
    make_fake_docker_healthy

    start_rootless_dockerd
    [[ "$DOCKER_HOST" == unix://* ]]
}

# ---------------------------------------------------------------------------
# AC5 — full entrypoint proof: when dockerd-rootless.sh is absent the
# entrypoint is a no-op for Docker setup and still invokes claude.
# All external commands are stubbed via fakes so no real network/daemon needed.
# ---------------------------------------------------------------------------

# Write a fake claude that records it was called, then exits 0.
# The signal-file path is expanded at write-time (unquoted heredoc) so the
# generated script uses the concrete per-test path, not a shell variable.
make_fake_claude() {
    local signal_file="$BATS_TEST_TMPDIR/claude_called"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
# Fake claude: record invocation and exit 0
echo "claude-invoked" > "${signal_file}"
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

# Write a fake git that handles clone/remote/switch without a real repo
make_fake_git() {
    cat > "$FAKE_BIN_DIR/git" <<'EOF'
#!/bin/bash
# Fake git: handle the subcommands entrypoint uses, ignore the rest
case "${1:-}" in
    clone)  mkdir -p "$FOUNDRY_WORKSPACE_DIR" ;;
    -C)
        # git -C <dir> <subcommand> [args...] — ignore, just exit 0
        ;;
    *)      true ;;
esac
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/git"
}

@test "entrypoint invokes claude when dockerd-rootless.sh is absent (no-Docker path)" {
    make_fake_claude
    make_fake_git

    # Minimal required env vars for the entrypoint
    export ANTHROPIC_API_KEY="test-key"
    export CLONE_URL="https://github.com/example/repo"
    export WORKER_PROMPT="test-prompt"
    export ISSUE_NUMBER="1"
    export CLAUDE_SETTINGS_JSON=""

    run bash "$ENTRYPOINT"

    [ -f "$BATS_TEST_TMPDIR/claude_called" ]
}

# A hardcoded `prepare_csharp_lsp /workspace` would pass every other test silently
# (find on a missing path yields no targets), so pin the literal to the one default.
@test "entrypoint names /workspace only as the WORKSPACE_DIR default" {
    local count
    count="$(grep -v '^[[:space:]]*#' "$ENTRYPOINT" | grep -o '/workspace' | wc -l)"

    [ "$count" -eq 1 ]
    grep -qx 'readonly WORKSPACE_DIR="${FOUNDRY_WORKSPACE_DIR:-/workspace}"' "$ENTRYPOINT"
}

# ---------------------------------------------------------------------------
# Shared helpers for bootstrap-failure sentinel tests
# ---------------------------------------------------------------------------

# Minimal env vars needed for the entrypoint to reach the bootstrap steps
set_required_env() {
    export ANTHROPIC_API_KEY="test-key"
    export CLONE_URL="https://github.com/example/repo"
    export WORKER_PROMPT="test-prompt"
    export ISSUE_NUMBER="1"
    export CLAUDE_SETTINGS_JSON=""
}

# Write a fake git where clone exits non-zero (bootstrap-failure: clone)
make_fake_git_clone_fail() {
    cat > "$FAKE_BIN_DIR/git" <<'EOF'
#!/bin/bash
case "${1:-}" in
    clone) exit 1 ;;
    *)     true ;;
esac
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/git"
}

# Write a fake git where switch exits non-zero (bootstrap-failure: branch)
make_fake_git_switch_fail() {
    cat > "$FAKE_BIN_DIR/git" <<'EOF'
#!/bin/bash
case "${1:-}" in
    clone)  mkdir -p "$FOUNDRY_WORKSPACE_DIR" ;;
    -C)     true ;;
    switch) exit 1 ;;
    *)      true ;;
esac
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/git"
}

# Write a fake dockerd-rootless.sh that exits non-zero immediately
make_fake_dockerd_fail() {
    cat > "$FAKE_BIN_DIR/dockerd-rootless.sh" <<'EOF'
#!/bin/bash
exit 1
EOF
    chmod +x "$FAKE_BIN_DIR/dockerd-rootless.sh"
}

# ---------------------------------------------------------------------------
# Bootstrap-failure sentinel tests
# ---------------------------------------------------------------------------

@test "clone failure emits FOUNDRY_BOOTSTRAP_FAILED stage=clone" {
    set_required_env
    make_fake_git_clone_fail

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone"* ]]
}

@test "clone failure does not emit stage=auth or stage=branch" {
    set_required_env
    make_fake_git_clone_fail

    run bash "$ENTRYPOINT"

    [[ "$output" != *"stage=auth"* ]]
    [[ "$output" != *"stage=branch"* ]]
}

@test "branch-switch failure emits FOUNDRY_BOOTSTRAP_FAILED stage=branch" {
    set_required_env
    make_fake_git_switch_fail

    # Set a branch name so the switch path is taken
    export BRANCH_NAME="feat/test-branch"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=branch"* ]]
}

@test "start_rootless_dockerd failure does NOT emit FOUNDRY_BOOTSTRAP_FAILED (trap disarmed)" {
    set_required_env
    export FOUNDRY_NESTED_DOCKER=1
    make_fake_git
    make_fake_claude
    make_fake_docker_unhealthy
    make_fake_dockerd_fail

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$output" != *"FOUNDRY_BOOTSTRAP_FAILED"* ]]
}

@test "dockerd failure: entrypoint exits 0 and claude is still invoked (degraded mode)" {
    set_required_env
    export FOUNDRY_NESTED_DOCKER=1
    make_fake_git
    make_fake_claude
    make_fake_dockerd_fail
    make_fake_docker_unhealthy

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "dockerd failure: entrypoint emits FOUNDRY_DOCKER_UNAVAILABLE sentinel" {
    set_required_env
    export FOUNDRY_NESTED_DOCKER=1
    make_fake_git
    make_fake_claude
    make_fake_dockerd_fail
    make_fake_docker_unhealthy

    run bash "$ENTRYPOINT"

    [[ "$output" == *"FOUNDRY_DOCKER_UNAVAILABLE"* ]]
}

@test "dockerd failure: entrypoint does NOT emit FOUNDRY_BOOTSTRAP_FAILED" {
    set_required_env
    export FOUNDRY_NESTED_DOCKER=1
    make_fake_git
    make_fake_claude
    make_fake_dockerd_fail
    make_fake_docker_unhealthy

    run bash "$ENTRYPOINT"

    [[ "$output" != *"FOUNDRY_BOOTSTRAP_FAILED"* ]]
}

@test "successful bootstrap emits no sentinel and invokes claude" {
    set_required_env
    make_fake_git
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$output" != *"FOUNDRY_BOOTSTRAP_FAILED"* ]]
    [ -f "$BATS_TEST_TMPDIR/claude_called" ]
}

# Write a fake git that handles clone like make_fake_git but passes
# `git config --global` through to the real git, so the identity the entrypoint
# sets lands in the per-test $HOME/.gitconfig and can be read back.
make_fake_git_real_global_config() {
    local real_git
    real_git="$(command -v git)"
    cat > "$FAKE_BIN_DIR/git" <<EOF
#!/bin/bash
if [[ "\${1:-}" == "config" && "\${2:-}" == "--global" ]]; then
    exec "${real_git}" "\$@"
fi
case "\${1:-}" in
    clone) mkdir -p "\$FOUNDRY_WORKSPACE_DIR" ;;
    *)     true ;;
esac
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/git"
}

# Write a fake git where `git config --global` exits non-zero (bootstrap-failure: git-identity)
make_fake_git_global_config_fail() {
    cat > "$FAKE_BIN_DIR/git" <<'EOF'
#!/bin/bash
if [[ "${1:-}" == "config" && "${2:-}" == "--global" ]]; then
    exit 1
fi
case "${1:-}" in
    clone) mkdir -p "$FOUNDRY_WORKSPACE_DIR" ;;
    *)     true ;;
esac
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/git"
}

@test "git identity: bootstrap sets the fixed global user.name and user.email" {
    set_required_env
    make_fake_git_real_global_config
    make_fake_claude
    unset GIT_CONFIG_GLOBAL GH_TOKEN GITLAB_TOKEN

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/claude_called" ]
    [ "$(git config --global user.name)" = "Foundry Worker" ]
    [ "$(git config --global user.email)" = "foundry-worker@foundry.invalid" ]
}

# Write a fake claude that records GIT_EDITOR as claude sees it ("<unset>" when it is not set).
make_fake_claude_record_git_editor() {
    local git_editor_file="$BATS_TEST_TMPDIR/claude_git_editor"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
printf '%s' "\${GIT_EDITOR-<unset>}" > "${git_editor_file}"
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

# ADR 0101: the agent catches up by rebase, and `git rebase --continue` opens an editor for each commit
# message; a container has no terminal for one, so the rebase would hang until the run times out.
@test "git identity: bootstrap exports GIT_EDITOR=true so git rebase --continue never waits on an editor" {
    set_required_env
    make_fake_git_real_global_config
    make_fake_claude_record_git_editor
    unset GIT_CONFIG_GLOBAL GH_TOKEN GITLAB_TOKEN GIT_EDITOR

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/claude_git_editor")" = "true" ]
}

@test "git identity: a failing git config emits FOUNDRY_BOOTSTRAP_FAILED stage=git-identity and claude never runs" {
    set_required_env
    make_fake_git_global_config_fail
    make_fake_claude
    unset GH_TOKEN GITLAB_TOKEN

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=git-identity"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

# ---------------------------------------------------------------------------
# Helper: build a PATH that excludes the named binaries (e.g. csharp-ls)
# while retaining all other tools the entrypoint needs. It shadows them from
# the current PATH, which setup_file has already stripped of dockerd-rootless.sh.
make_sanitized_path_without() {
    # Args: names to exclude (e.g. "csharp-ls")
    local sanitized="$PATH" name
    for name in "$@"; do
        sanitized="$(PATH="$sanitized" shadow_from_path "$name")" || return 1
    done
    printf '%s' "$sanitized"
}

@test "invalid BRANCH_NAME characters guard emits FOUNDRY_BOOTSTRAP_FAILED stage=branch" {
    set_required_env
    make_fake_git

    # A branch name with characters outside [a-zA-Z0-9_/.-]
    export BRANCH_NAME="feat/bad name with spaces"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=branch"* ]]
}

# ---------------------------------------------------------------------------
# Security: ambient DOCKER_HOST must not survive the degraded path
# ---------------------------------------------------------------------------

# Write a fake claude that records the value of DOCKER_HOST (empty string if unset)
# at invocation time into a marker file so the test can assert it was cleared.
make_fake_claude_record_docker_host() {
    local docker_host_file="$BATS_TEST_TMPDIR/claude_docker_host"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
# Fake claude: record DOCKER_HOST (empty if unset) and exit 0
printf '%s' "\${DOCKER_HOST:-}" > "${docker_host_file}"
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

@test "degraded path (dockerd fail): ambient DOCKER_HOST is not passed to claude" {
    set_required_env
    make_fake_git
    make_fake_claude_record_docker_host
    make_fake_dockerd_fail
    make_fake_docker_unhealthy

    # Inject an ambient DOCKER_HOST that points at the host daemon
    export DOCKER_HOST="unix:///var/run/docker.sock"

    run bash "$ENTRYPOINT"

    # Entrypoint must succeed (degraded mode)
    [ "$status" -eq 0 ]

    # claude must have been invoked — marker file must exist
    local docker_host_file="$BATS_TEST_TMPDIR/claude_docker_host"
    [ -f "$docker_host_file" ]

    # The DOCKER_HOST seen by claude must be empty — not the injected host value
    local recorded_docker_host
    recorded_docker_host="$(cat "$docker_host_file")"
    [ -z "$recorded_docker_host" ]
}

# Write a fake claude that records the value of TESTCONTAINERS_HOST_OVERRIDE (empty string
# if unset) at invocation time into a marker file so the test can assert it was cleared.
make_fake_claude_record_testcontainers_host() {
    local override_file="$BATS_TEST_TMPDIR/claude_testcontainers_host"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
# Fake claude: record TESTCONTAINERS_HOST_OVERRIDE (empty if unset) and exit 0
printf '%s' "\${TESTCONTAINERS_HOST_OVERRIDE:-}" > "${override_file}"
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

@test "degraded path (dockerd fail): ambient TESTCONTAINERS_HOST_OVERRIDE is not passed to claude" {
    set_required_env
    make_fake_git
    make_fake_claude_record_testcontainers_host
    make_fake_dockerd_fail
    make_fake_docker_unhealthy

    # Inject an ambient override that would send Testcontainers to a dead host
    export TESTCONTAINERS_HOST_OVERRIDE="inherited.example"

    run bash "$ENTRYPOINT"

    # Entrypoint must succeed (degraded mode)
    [ "$status" -eq 0 ]

    # claude must have been invoked — marker file must exist
    local override_file="$BATS_TEST_TMPDIR/claude_testcontainers_host"
    [ -f "$override_file" ]

    # The override seen by claude must be empty — not the injected value
    local recorded_override
    recorded_override="$(cat "$override_file")"
    [ -z "$recorded_override" ]
}

# Fake claude that records, one NAME=value line per Testcontainers connection variable
# (value empty if unset), the environment it was invoked with.
make_fake_claude_record_testcontainers_connection_env() {
    local record_file="$BATS_TEST_TMPDIR/claude_testcontainers_env"
    {
        echo '#!/bin/bash'
        local name
        for name in "${TESTCONTAINERS_CONNECTION_VARS[@]}"; do
            echo "printf '%s=%s\\n' '$name' \"\${$name:-}\" >> '$record_file'"
        done
        echo 'exit 0'
    } > "$FAKE_BIN_DIR/claude"
    chmod +x "$FAKE_BIN_DIR/claude"
}

@test "degraded path (dockerd fail): ambient Testcontainers connection variables are not passed to claude" {
    set_required_env
    make_fake_git
    make_fake_claude_record_testcontainers_connection_env
    make_fake_dockerd_fail
    make_fake_docker_unhealthy

    local name
    for name in "${TESTCONTAINERS_CONNECTION_VARS[@]}"; do
        export "$name=inherited.example"
    done

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local record_file="$BATS_TEST_TMPDIR/claude_testcontainers_env"
    [ -f "$record_file" ]
    # Every variable recorded as empty: no line carries an inherited value
    ! grep -q 'inherited.example' "$record_file"
}

# ---------------------------------------------------------------------------
# Auth-precondition tests (Step 4: credential-volume OAuth model)
# ---------------------------------------------------------------------------

# Helper: set all required env vars except any auth credential
set_required_env_no_auth() {
    unset ANTHROPIC_API_KEY
    unset CLAUDE_CODE_OAUTH_TOKEN
    export CLONE_URL="https://github.com/example/repo"
    export WORKER_PROMPT="test-prompt"
    export ISSUE_NUMBER="1"
    export CLAUDE_SETTINGS_JSON=""
}

@test "auth: ANTHROPIC_API_KEY alone is sufficient — entrypoint reaches claude" {
    make_fake_claude
    make_fake_git

    set_required_env_no_auth
    export ANTHROPIC_API_KEY="test-api-key"
    # Ensure no credential file exists in the default CLAUDE_CONFIG_DIR
    unset CLAUDE_CONFIG_DIR

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "auth: credential file at CLAUDE_CONFIG_DIR/.credentials.json is sufficient — entrypoint reaches claude" {
    make_fake_claude
    make_fake_git

    set_required_env_no_auth
    local cred_dir="$BATS_TEST_TMPDIR/claude-config"
    mkdir -p "$cred_dir"
    printf '{"token":"fake"}' > "$cred_dir/.credentials.json"
    export CLAUDE_CONFIG_DIR="$cred_dir"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "auth: credential file in CLAUDE_SECURESTORAGE_CONFIG_DIR with a container-local config dir — entrypoint reaches claude" {
    # Foundry's OAuth wiring (ADR 0090): the shared credential volume is the CLI's
    # credential store only, and CLAUDE_CONFIG_DIR stays unset so ~/.claude is per-container.
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
printf '%s|%s\n' "\${CLAUDE_SECURESTORAGE_CONFIG_DIR:-}" "\${CLAUDE_CONFIG_DIR:-unset}" > "$BATS_TEST_TMPDIR/claude_env"
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
    make_fake_git

    set_required_env_no_auth
    local cred_dir="$BATS_TEST_TMPDIR/claude-credentials"
    mkdir -p "$cred_dir"
    printf '{"token":"fake"}' > "$cred_dir/.credentials.json"
    export CLAUDE_SECURESTORAGE_CONFIG_DIR="$cred_dir"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(head -n1 "$BATS_TEST_TMPDIR/claude_env")" = "$cred_dir|unset" ]
}

@test "auth: CLAUDE_SECURESTORAGE_CONFIG_DIR without a credential file — exits non-zero even when CLAUDE_CONFIG_DIR has one" {
    # The CLI reads credentials from CLAUDE_SECURESTORAGE_CONFIG_DIR when it is set, so a
    # credential file in CLAUDE_CONFIG_DIR would not authenticate it.
    make_fake_git

    set_required_env_no_auth
    local cred_dir="$BATS_TEST_TMPDIR/claude-credentials-empty"
    local config_dir="$BATS_TEST_TMPDIR/claude-config-with-creds"
    mkdir -p "$cred_dir" "$config_dir"
    printf '{"token":"fake"}' > "$config_dir/.credentials.json"
    export CLAUDE_SECURESTORAGE_CONFIG_DIR="$cred_dir"
    export CLAUDE_CONFIG_DIR="$config_dir"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"CLAUDE_SECURESTORAGE_CONFIG_DIR"* ]]
}

@test "auth: neither ANTHROPIC_API_KEY nor credential file — entrypoint exits non-zero" {
    make_fake_git

    set_required_env_no_auth
    local cred_dir="$BATS_TEST_TMPDIR/claude-config-empty"
    mkdir -p "$cred_dir"
    # No .credentials.json created
    export CLAUDE_CONFIG_DIR="$cred_dir"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
}

@test "auth: neither ANTHROPIC_API_KEY nor credential file — error message is clear" {
    make_fake_git

    set_required_env_no_auth
    local cred_dir="$BATS_TEST_TMPDIR/claude-config-empty2"
    mkdir -p "$cred_dir"
    export CLAUDE_CONFIG_DIR="$cred_dir"

    run bash "$ENTRYPOINT"

    [[ "$output" == *"ANTHROPIC_API_KEY"* ]] || [[ "$output" == *"credentials"* ]]
}

@test "auth: CLAUDE_CODE_OAUTH_TOKEN alone (no credential file, no API key) — entrypoint exits non-zero" {
    make_fake_git

    set_required_env_no_auth
    export CLAUDE_CODE_OAUTH_TOKEN="old-oauth-token"
    local cred_dir="$BATS_TEST_TMPDIR/claude-config-token-only"
    mkdir -p "$cred_dir"
    export CLAUDE_CONFIG_DIR="$cred_dir"

    run bash "$ENTRYPOINT"

    # CLAUDE_CODE_OAUTH_TOKEN is no longer a valid auth mechanism
    [ "$status" -ne 0 ]
}

@test "auth: CLAUDE_CONFIG_DIR unset and no ANTHROPIC_API_KEY — entrypoint exits non-zero" {
    make_fake_git

    set_required_env_no_auth
    unset CLAUDE_CONFIG_DIR

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
}

# ---------------------------------------------------------------------------
# User settings: the entrypoint removes ~/.claude/settings.json at every start
# ---------------------------------------------------------------------------

# ---------------------------------------------------------------------------
# Transient API error retry tests (is_transient_api_error + resume via claude -c)
# Mirrors ContainerOutputParser.IsTransientApiError — both must stay in sync.
# ---------------------------------------------------------------------------

# Write a fake claude that:
#   - On first call: emits a transient JSON line (5xx status) and exits non-zero
#   - On second call (-c resume): emits a success JSON line and exits 0
# Records a call-count marker under $BATS_TEST_TMPDIR.
make_fake_claude_transient_then_success() {
    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    local resume_args_file="$BATS_TEST_TMPDIR/claude_resume_args"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
# Fake claude: transient on first call, success on second (-c resume)
count=0
if [ -f "${call_count_file}" ]; then
    count=\$(cat "${call_count_file}")
fi
count=\$((count + 1))
printf '%d' "\$count" > "${call_count_file}"
if [ "\$count" -eq 1 ]; then
    printf '%s\n' '{"type":"assistant","message":{"content":[{"type":"text","text":"working"}]}}'
    printf '%s\n' '{"is_error":true,"api_error_status":503,"result":"API Error: Service Unavailable","type":"result"}'
    exit 1
else
    # Record whether -c was passed on the resume call
    printf '%s\n' "\$*" > "${resume_args_file}"
    printf '%s\n' '{"type":"assistant","message":{"content":[{"type":"text","text":"working"}]}}'
    printf '%s\n' '{"is_error":false,"result":"Completed successfully","subtype":"success","type":"result"}'
    exit 0
fi
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

# Write a fake claude that always emits a transient JSON line and exits non-zero.
# Used to assert that only ONE resume is attempted.
make_fake_claude_always_transient() {
    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
# Fake claude: always transient (5xx status)
count=0
if [ -f "${call_count_file}" ]; then
    count=\$(cat "${call_count_file}")
fi
count=\$((count + 1))
printf '%d' "\$count" > "${call_count_file}"
printf '%s\n' '{"type":"assistant","message":{"content":[{"type":"text","text":"working"}]}}'
printf '%s\n' '{"is_error":true,"api_error_status":503,"result":"API Error: Service Unavailable","type":"result"}'
exit 1
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

# Write a fake claude that emits a transient JSON line via known phrase
# (no numeric status) on first call; success on second.
make_fake_claude_phrase_transient_then_success() {
    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
# Fake claude: phrase-based transient on first call, success on second (-c resume)
count=0
if [ -f "${call_count_file}" ]; then
    count=\$(cat "${call_count_file}")
fi
count=\$((count + 1))
printf '%d' "\$count" > "${call_count_file}"
if [ "\$count" -eq 1 ]; then
    printf '%s\n' '{"type":"assistant","message":{"content":[{"type":"text","text":"working"}]}}'
    printf '%s\n' '{"is_error":true,"result":"API Error: 529 Overloaded","type":"result"}'
    exit 1
else
    printf '%s\n' '{"type":"assistant","message":{"content":[{"type":"text","text":"working"}]}}'
    printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
    exit 0
fi
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

# Write a fake claude that emits a NON-transient failure on first call (no resume expected).
make_fake_claude_nontransient_failure() {
    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
# Fake claude: non-transient failure (is_error true, no 5xx, no known phrase)
count=0
if [ -f "${call_count_file}" ]; then
    count=\$(cat "${call_count_file}")
fi
count=\$((count + 1))
printf '%d' "\$count" > "${call_count_file}"
printf '%s\n' '{"type":"assistant","message":{"content":[{"type":"text","text":"working"}]}}'
printf '%s\n' '{"is_error":true,"result":"some other error","type":"result"}'
exit 1
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

# Write a fake claude that exits 0 on first call (success, no resume expected).
make_fake_claude_success_first() {
    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
# Fake claude: success on first call
count=0
if [ -f "${call_count_file}" ]; then
    count=\$(cat "${call_count_file}")
fi
count=\$((count + 1))
printf '%d' "\$count" > "${call_count_file}"
printf '%s\n' '{"type":"assistant","message":{"content":[{"type":"text","text":"working"}]}}'
printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

@test "transient retry: claude is invoked twice when first call returns 5xx transient error" {
    set_required_env
    make_fake_git
    make_fake_claude_transient_then_success

    run bash "$ENTRYPOINT"

    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    [ -f "$call_count_file" ]
    local count
    count="$(cat "$call_count_file")"
    [ "$count" -eq 2 ]
}

@test "transient retry: resume call uses -c flag" {
    set_required_env
    make_fake_git
    make_fake_claude_transient_then_success

    run bash "$ENTRYPOINT"

    local resume_args_file="$BATS_TEST_TMPDIR/claude_resume_args"
    [ -f "$resume_args_file" ]
    local args
    args="$(cat "$resume_args_file")"
    [[ "$args" =~ (^| )-c( |$) ]]
}

@test "transient retry: last output line is the success JSON from the resume call" {
    set_required_env
    make_fake_git
    make_fake_claude_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    # The last line of stdout must be the resume's success JSON
    local last_line
    last_line="$(printf '%s\n' "$output" | grep '^{' | tail -1)"
    [[ "$last_line" == *'"is_error":false'* ]]
    [[ "$last_line" == *'"subtype":"success"'* ]]
}

@test "transient retry: when resume also fails transiently, exactly two claude calls are made" {
    set_required_env
    make_fake_git
    make_fake_claude_always_transient

    run bash "$ENTRYPOINT"

    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    [ -f "$call_count_file" ]
    local count
    count="$(cat "$call_count_file")"
    [ "$count" -eq 2 ]
}

@test "transient retry: when resume also fails transiently, last JSON line still carries transient signal" {
    set_required_env
    make_fake_git
    make_fake_claude_always_transient

    run bash "$ENTRYPOINT"

    local last_line
    last_line="$(printf '%s\n' "$output" | grep '^{' | tail -1)"
    # The last JSON must still classify as transient (5xx status)
    [[ "$last_line" == *'"api_error_status":503'* ]]
}

@test "transient retry: phrase-based transient (API Error: 529 Overloaded) triggers resume" {
    set_required_env
    make_fake_git
    make_fake_claude_phrase_transient_then_success

    run bash "$ENTRYPOINT"

    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    [ -f "$call_count_file" ]
    local count
    count="$(cat "$call_count_file")"
    [ "$count" -eq 2 ]
}

@test "transient retry: phrase-based transient resume succeeds — last JSON is success" {
    set_required_env
    make_fake_git
    make_fake_claude_phrase_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local last_line
    last_line="$(printf '%s\n' "$output" | grep '^{' | tail -1)"
    [[ "$last_line" == *'"is_error":false'* ]]
}

@test "transient retry: non-transient failure does NOT trigger resume (claude called once)" {
    set_required_env
    make_fake_git
    make_fake_claude_nontransient_failure

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    [ -f "$call_count_file" ]
    local count
    count="$(cat "$call_count_file")"
    [ "$count" -eq 1 ]
}

@test "transient retry: non-transient failure — exit code is non-zero (behaviour unchanged)" {
    set_required_env
    make_fake_git
    make_fake_claude_nontransient_failure

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
}

@test "transient retry: success on first call does NOT trigger resume (claude called once)" {
    set_required_env
    make_fake_git
    make_fake_claude_success_first

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    [ -f "$call_count_file" ]
    local count
    count="$(cat "$call_count_file")"
    [ "$count" -eq 1 ]
}

# Write a fake claude that emits the "Connection closed mid-response" phrase
# on first call; success on second (-c resume).
make_fake_claude_connection_closed_then_success() {
    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
# Fake claude: connection-closed phrase transient on first call, success on second
count=0
if [ -f "${call_count_file}" ]; then
    count=\$(cat "${call_count_file}")
fi
count=\$((count + 1))
printf '%d' "\$count" > "${call_count_file}"
if [ "\$count" -eq 1 ]; then
    printf '%s\n' '{"type":"assistant","message":{"content":[{"type":"text","text":"working"}]}}'
    printf '%s\n' '{"is_error":true,"result":"API Error: Connection closed mid-response","type":"result"}'
    exit 1
else
    printf '%s\n' '{"type":"assistant","message":{"content":[{"type":"text","text":"working"}]}}'
    printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
    exit 0
fi
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

@test "transient retry: phrase 'API Error: Connection closed mid-response' triggers resume (2 calls)" {
    set_required_env
    make_fake_git
    make_fake_claude_connection_closed_then_success

    run bash "$ENTRYPOINT"

    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    [ -f "$call_count_file" ]
    local count
    count="$(cat "$call_count_file")"
    [ "$count" -eq 2 ]
}

@test "transient retry: phrase 'API Error: Connection closed mid-response' resume succeeds — last JSON is success" {
    set_required_env
    make_fake_git
    make_fake_claude_connection_closed_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local last_line
    last_line="$(printf '%s\n' "$output" | grep '^{' | tail -1)"
    [[ "$last_line" == *'"is_error":false'* ]]
    [[ "$last_line" == *'"subtype":"success"'* ]]
}

# Write a fake claude that emits is_error:false with a 5xx api_error_status
# on first call (5xx classification is independent of is_error — mirrors C#).
make_fake_claude_5xx_no_is_error_then_success() {
    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
# Fake claude: 5xx status with is_error:false on first call, success on second
count=0
if [ -f "${call_count_file}" ]; then
    count=\$(cat "${call_count_file}")
fi
count=\$((count + 1))
printf '%d' "\$count" > "${call_count_file}"
if [ "\$count" -eq 1 ]; then
    printf '%s\n' '{"type":"assistant","message":{"content":[{"type":"text","text":"working"}]}}'
    printf '%s\n' '{"is_error":false,"api_error_status":503,"type":"result"}'
    exit 1
else
    printf '%s\n' '{"type":"assistant","message":{"content":[{"type":"text","text":"working"}]}}'
    printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
    exit 0
fi
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

@test "transient retry: 5xx api_error_status triggers resume regardless of is_error flag (2 calls)" {
    set_required_env
    make_fake_git
    make_fake_claude_5xx_no_is_error_then_success

    run bash "$ENTRYPOINT"

    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    [ -f "$call_count_file" ]
    local count
    count="$(cat "$call_count_file")"
    [ "$count" -eq 2 ]
}

# ---------------------------------------------------------------------------
# stream-json output tests
# ---------------------------------------------------------------------------

# Write a fake claude that records each invocation's argv (one line per call)
# and emits a minimal stream-json run ending in a success result event.
make_fake_claude_record_args() {
    local args_file="$BATS_TEST_TMPDIR/claude_args"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
printf '%s\n' "\$*" >> "${args_file}"
printf '%s\n' '{"type":"system","subtype":"init","model":"claude-test"}'
printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

# Write a fake claude that emits one event, then waits (up to ~5 s) until that
# event has reached the entrypoint's stdout file ($STREAM_OUT_FILE) before
# emitting the result.  It records "streamed" only when the first line was
# visible while it was still running — i.e. stdout is not buffered until exit.
make_fake_claude_streaming_probe() {
    local marker_file="$BATS_TEST_TMPDIR/claude_streamed"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
printf '%s\n' '{"type":"assistant","message":{"content":[{"type":"text","text":"first-event"}]}}'
for _ in \$(seq 1 50); do
    if grep -q 'first-event' "\${STREAM_OUT_FILE}" 2>/dev/null; then
        echo streamed > "${marker_file}"
        break
    fi
    sleep 0.1
done
printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

# Write a fake claude whose last JSON line is a NON-result event carrying a 5xx
# status after a successful result event — must not trigger a resume.
make_fake_claude_success_then_noisy_event() {
    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
count=0
if [ -f "${call_count_file}" ]; then
    count=\$(cat "${call_count_file}")
fi
count=\$((count + 1))
printf '%d' "\$count" > "${call_count_file}"
printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
printf '%s\n' '{"type":"system","subtype":"task_notification","is_error":true,"api_error_status":503,"summary":"API Error: 529 Overloaded"}'
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

# Write a fake claude whose transient result event is followed by a trailing
# non-result event — the result event still decides, so a resume happens.
make_fake_claude_transient_then_trailing_event() {
    local call_count_file="$BATS_TEST_TMPDIR/claude_call_count"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
count=0
if [ -f "${call_count_file}" ]; then
    count=\$(cat "${call_count_file}")
fi
count=\$((count + 1))
printf '%d' "\$count" > "${call_count_file}"
if [ "\$count" -eq 1 ]; then
    printf '%s\n' '{"is_error":true,"api_error_status":503,"result":"API Error","type":"result"}'
    printf '%s\n' '{"type":"system","subtype":"hook_response","outcome":"success"}'
    exit 1
fi
printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

@test "stream-json: claude is invoked with --output-format stream-json and --verbose" {
    set_required_env
    make_fake_git
    make_fake_claude_record_args

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local args
    args="$(head -n 1 "$BATS_TEST_TMPDIR/claude_args")"
    [[ "$args" == *"--output-format stream-json"* ]]
    [[ "$args" =~ (^| )--verbose( |$) ]]
    [[ "$args" != *"--output-format json"* ]]
}

@test "stream-json: transient-retry resume uses --output-format stream-json and --verbose" {
    set_required_env
    make_fake_git
    make_fake_claude_transient_then_success

    run bash "$ENTRYPOINT"

    local args
    args="$(cat "$BATS_TEST_TMPDIR/claude_resume_args")"
    [[ "$args" =~ (^| )-c( |$) ]]
    [[ "$args" == *"--output-format stream-json"* ]]
    [[ "$args" =~ (^| )--verbose( |$) ]]
}

@test "max-turns: the first claude run is given a 300-turn budget" {
    set_required_env
    make_fake_git
    make_fake_claude_record_args

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local args
    args="$(head -n 1 "$BATS_TEST_TMPDIR/claude_args")"
    [[ "$args" =~ (^| )--max-turns\ 300( |$) ]]
}

@test "max-turns: the transient-retry resume gets the same 300-turn budget" {
    set_required_env
    make_fake_git
    make_fake_claude_transient_then_success

    run bash "$ENTRYPOINT"

    local args
    args="$(cat "$BATS_TEST_TMPDIR/claude_resume_args")"
    [[ "$args" =~ (^| )-c( |$) ]]
    [[ "$args" =~ (^| )--max-turns\ 300( |$) ]]
}

@test "stream-json: every claude invocation that passes stream-json also passes --verbose" {
    set_required_env
    make_fake_git
    make_fake_claude_record_args

    run bash "$ENTRYPOINT"

    [ -s "$BATS_TEST_TMPDIR/claude_args" ]
    while IFS= read -r args; do
        if [[ "$args" == *"stream-json"* ]]; then
            [[ "$args" =~ (^| )--verbose( |$) ]]
        fi
    done < "$BATS_TEST_TMPDIR/claude_args"
}

@test "stream-json: stdout reaches the container log while claude is still running" {
    set_required_env
    make_fake_git
    make_fake_claude_streaming_probe
    export STREAM_OUT_FILE="$BATS_TEST_TMPDIR/entrypoint_stdout"

    bash "$ENTRYPOINT" > "$STREAM_OUT_FILE" 2>/dev/null

    [ -f "$BATS_TEST_TMPDIR/claude_streamed" ]
    grep -q '"type":"result"' "$STREAM_OUT_FILE"
}

@test "stream-json: all events are passed through to stdout in order" {
    set_required_env
    make_fake_git
    make_fake_claude_record_args

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local json_lines
    json_lines="$(printf '%s\n' "$output" | grep '^{')"
    [ "$(printf '%s\n' "$json_lines" | head -n 1)" = '{"type":"system","subtype":"init","model":"claude-test"}' ]
    [[ "$(printf '%s\n' "$json_lines" | tail -n 1)" == *'"type":"result"'* ]]
}

@test "stream-json: a non-result event after a successful result does NOT trigger resume" {
    set_required_env
    make_fake_git
    make_fake_claude_success_then_noisy_event

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/claude_call_count")" -eq 1 ]
}

@test "stream-json: a transient result followed by a trailing non-result event still triggers resume" {
    set_required_env
    make_fake_git
    make_fake_claude_transient_then_trailing_event

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/claude_call_count")" -eq 2 ]
}

# ---------------------------------------------------------------------------

@test "user settings: a stale read-only settings.json on the OAuth volume is removed at start" {
    make_fake_claude
    make_fake_git

    # Simulate the shared credential volume after an earlier worker (or a worker that
    # injected its own settings): a read-only settings.json next to the credentials.
    local cred_dir="$HOME/.claude"
    printf '{"permissions":{"allow":["Bash(*)"]}}' > "$cred_dir/settings.json"
    chmod 444 "$cred_dir/settings.json"
    printf '{"token":"fake"}' > "$cred_dir/.credentials.json"

    export CLAUDE_CONFIG_DIR="$cred_dir"
    unset ANTHROPIC_API_KEY
    export CLONE_URL="https://github.com/example/repo"
    export WORKER_PROMPT="test-prompt"
    export ISSUE_NUMBER="1"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/claude_called" ]
    [ ! -e "$cred_dir/settings.json" ]
}

@test "user settings: the entrypoint never writes ~/.claude/settings.json" {
    make_fake_claude
    make_fake_git
    set_required_env
    export CLAUDE_SETTINGS_JSON='{"permissions":{"deny":["Bash(git push --force:*)"]}}'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ ! -e "$HOME/.claude/settings.json" ]
}

@test "user settings: settings.json in a separate CLAUDE_CONFIG_DIR is removed too" {
    make_fake_claude
    make_fake_git
    set_required_env
    local config_dir="$BATS_TEST_TMPDIR/config-dir"
    mkdir -p "$config_dir"
    printf '{}' > "$config_dir/settings.json"
    export CLAUDE_CONFIG_DIR="$config_dir"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ ! -e "$config_dir/settings.json" ]
}

# ---------------------------------------------------------------------------
# Managed settings: non-root invariant check
# ---------------------------------------------------------------------------
#
# As non-root the entrypoint first verifies /etc/claude-code/managed-settings.json
# exists, is owned by uid 0 and has no group/other write bit.  The fake stat from
# setup() reports FAKE_MANAGED_STAT for that path.

@test "managed settings: a valid root-owned 0644 file lets the entrypoint reach claude" {
    make_fake_claude
    make_fake_git
    set_required_env
    export FAKE_MANAGED_STAT="0 644"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/claude_called" ]
    [[ "$output" != *"FOUNDRY_BOOTSTRAP_FAILED"* ]]
}

@test "managed settings: a missing file fails bootstrap and tells the operator to rebuild" {
    make_fake_claude
    make_fake_git
    set_required_env
    export FAKE_MANAGED_STAT="missing"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=managed-settings detail="*"rebuild the worker image"* ]]
}

@test "managed settings: a file not owned by root fails bootstrap" {
    make_fake_claude
    make_fake_git
    set_required_env
    export FAKE_MANAGED_STAT="1000 644"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=managed-settings detail="*"not owned by root"*"rebuild the worker image"* ]]
}

@test "managed settings: a group-writable file fails bootstrap" {
    make_fake_claude
    make_fake_git
    set_required_env
    export FAKE_MANAGED_STAT="0 664"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=managed-settings detail="*"writable"* ]]
}

@test "managed settings: an other-writable file fails bootstrap" {
    make_fake_claude
    make_fake_git
    set_required_env
    export FAKE_MANAGED_STAT="0 646"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=managed-settings"* ]]
}

@test "managed settings: the invariant check runs before any other work" {
    make_fake_claude
    make_fake_git
    # No auth and no required env at all: the managed-settings failure must come first.
    unset ANTHROPIC_API_KEY CLONE_URL GIT_PAT WORKER_PROMPT ISSUE_NUMBER
    export FAKE_MANAGED_STAT="missing"
    printf '{}' > "$HOME/.claude/settings.json"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=managed-settings"* ]]
    [[ "$output" != *"Authentication required"* ]]
    # Nothing ran after the failed check — not even the user-settings cleanup.
    [ -e "$HOME/.claude/settings.json" ]
}

# ---------------------------------------------------------------------------
# System prompt file tests
# ---------------------------------------------------------------------------
#
# Foundry uploads the system prompt to in/system-prompt.md on the Hand-off volume
# so no process command line carries issue text: an agent that stops a process
# by matching `ps` output would otherwise match claude itself.

# Write a fake claude that records its argv and, while it runs, every process's
# command line as `ps -eo args` lists it.
make_fake_claude_record_ps() {
    local args_file="$BATS_TEST_TMPDIR/claude_args"
    local ps_file="$BATS_TEST_TMPDIR/ps_args"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
printf '%s\n' "\$*" >> "${args_file}"
ps -eo args > "${ps_file}"
printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

@test "system prompt: claude gets the prompt file's path and no process command line carries its text" {
    set_required_env
    make_fake_git
    make_fake_claude_record_ps
    printf 'You are working on PROMPT-ONLY-MARKER-7f3c.' > "$FOUNDRY_HANDOFF_DIR/in/system-prompt.md"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local args
    args="$(head -n 1 "$BATS_TEST_TMPDIR/claude_args")"
    [[ "$args" == *"--append-system-prompt-file $FOUNDRY_HANDOFF_DIR/in/system-prompt.md"* ]]
    [[ "$args" != *"--append-system-prompt "* ]]
    grep -q 'claude' "$BATS_TEST_TMPDIR/ps_args"
    ! grep -q 'PROMPT-ONLY-MARKER-7f3c' "$BATS_TEST_TMPDIR/ps_args"
}

@test "system prompt: the transient-retry resume passes no system prompt" {
    set_required_env
    make_fake_git
    make_fake_claude_transient_then_success

    run bash "$ENTRYPOINT"

    local args
    args="$(cat "$BATS_TEST_TMPDIR/claude_resume_args")"
    [[ "$args" =~ (^| )-c( |$) ]]
    [[ "$args" != *"--append-system-prompt"* ]]
}

@test "system prompt: a missing prompt file fails bootstrap before cloning" {
    set_required_env
    make_fake_claude
    make_fake_git_clone_fail
    rm "$FOUNDRY_HANDOFF_DIR/in/system-prompt.md"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=system-prompt detail=system prompt file $FOUNDRY_HANDOFF_DIR/in/system-prompt.md is missing or empty; rebuild the worker image"* ]]
    [[ "$output" != *"stage=clone"* ]]
}

@test "system prompt: an empty prompt file fails bootstrap before cloning" {
    set_required_env
    make_fake_claude
    make_fake_git_clone_fail
    : > "$FOUNDRY_HANDOFF_DIR/in/system-prompt.md"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=system-prompt detail=system prompt file $FOUNDRY_HANDOFF_DIR/in/system-prompt.md is missing or empty; rebuild the worker image"* ]]
    [[ "$output" != *"stage=clone"* ]]
}

@test "system prompt: a SYSTEM_PROMPT env var is no fallback for a missing prompt file" {
    set_required_env
    make_fake_claude
    make_fake_git
    rm "$FOUNDRY_HANDOFF_DIR/in/system-prompt.md"
    export SYSTEM_PROMPT="test-system"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=system-prompt"* ]]
}

# ---------------------------------------------------------------------------
# Managed settings render tests
# ---------------------------------------------------------------------------
#
# render_managed_settings renders CLAUDE_SETTINGS_JSON to the path it is given.
# Production passes /etc/claude-code/managed-settings.json from the root phase;
# these tests load the function with awk and render to a per-test temp path.

# Loads render_managed_settings and the helpers it calls into the current shell.
load_render_function() {
    local name func_body
    for name in fail_bootstrap render_managed_settings; do
        func_body="$(awk "/^${name}\\(\\)/,/^\\}/" "$ENTRYPOINT" "$PACKAGE_SOURCES")"
        [ -n "$func_body" ]
        eval "$func_body"
    done
}

# Prepare the render function, the generated settings and the output path.
set_managed_render_env() {
    load_render_function
    MANAGED_DIR="$BATS_TEST_TMPDIR/etc/claude-code"
    MANAGED_FILE="$MANAGED_DIR/managed-settings.json"
    export CLAUDE_SETTINGS_JSON='{"permissions":{"deny":["Bash(git push --force:*)"]},"model":"claude-opus-5-5"}'
}

written_settings() {
    cat "$MANAGED_FILE"
}

@test "managed render: writes CLAUDE_SETTINGS_JSON unchanged" {
    set_managed_render_env

    run render_managed_settings "$MANAGED_FILE"

    [ "$status" -eq 0 ]
    [ "$(written_settings | jq -c '.')" = "$CLAUDE_SETTINGS_JSON" ]
}

@test "managed render: the directory is mode 0755 and the file mode 0644" {
    set_managed_render_env

    run render_managed_settings "$MANAGED_FILE"

    [ "$status" -eq 0 ]
    [ "$(stat -c '%a' "$MANAGED_DIR")" = "755" ]
    [ "$(stat -c '%a' "$MANAGED_FILE")" = "644" ]
}

@test "managed render: an existing read-only file is replaced and no temp file is left behind" {
    set_managed_render_env
    mkdir -p "$MANAGED_DIR"
    printf '{"old":"value"}' > "$MANAGED_FILE"
    chmod 444 "$MANAGED_FILE"

    run render_managed_settings "$MANAGED_FILE"

    [ "$status" -eq 0 ]
    [ "$(written_settings | jq -c '.')" = "$CLAUDE_SETTINGS_JSON" ]
    [ "$(ls -A "$MANAGED_DIR")" = "managed-settings.json" ]
}

@test "managed render: an empty CLAUDE_SETTINGS_JSON fails bootstrap and writes nothing" {
    set_managed_render_env
    export CLAUDE_SETTINGS_JSON=""

    run render_managed_settings "$MANAGED_FILE"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=managed-settings"* ]]
    [ ! -e "$MANAGED_FILE" ]
}

@test "managed render: a missing CLAUDE_SETTINGS_JSON fails bootstrap" {
    set_managed_render_env
    unset CLAUDE_SETTINGS_JSON

    run render_managed_settings "$MANAGED_FILE"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=managed-settings"* ]]
    [ ! -e "$MANAGED_FILE" ]
}

@test "managed render: a CLAUDE_SETTINGS_JSON that is not a JSON object fails bootstrap" {
    set_managed_render_env
    export CLAUDE_SETTINGS_JSON='not json'

    run render_managed_settings "$MANAGED_FILE"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=managed-settings"* ]]
    [ ! -e "$MANAGED_FILE" ]
}

@test "managed render: never carries an allowManagedHooksOnly key" {
    set_managed_render_env
    export CLAUDE_SETTINGS_JSON='{"allowManagedHooksOnly":true,"model":"claude-opus-5-5"}'

    run render_managed_settings "$MANAGED_FILE"

    [ "$status" -eq 0 ]
    [ "$(written_settings | jq -r 'has("allowManagedHooksOnly")')" = "false" ]
    [ "$(written_settings | jq -r '.model')" = "claude-opus-5-5" ]
}

# ---------------------------------------------------------------------------
# C# LSP pre-restore (prepare_csharp_lsp): the csharp-lsp plugin is loaded only
# after every restore target restores cleanly; anything else fails closed to
# "no LSP" without failing the bootstrap.
# ---------------------------------------------------------------------------

# Loads prepare_csharp_lsp from entrypoint.sh and defines the constants the
# entrypoint declares at its call site (the timeout is shortened by tests).
load_prepare_csharp_lsp() {
    local func_body
    func_body="$(awk '/^(prepare_csharp_lsp|remove_restore_log|find_build_files|fail_bootstrap)\(\)/,/^\}/' "$ENTRYPOINT" "$PACKAGE_SOURCES")"
    eval "$func_body"
    CSHARP_LSP_RESTORE_TIMEOUT_SECONDS=300
    CSHARP_LSP_PLUGIN_DIR=/opt/claude-plugins/csharp-lsp
}

# Fake csharp-ls: only its presence on PATH matters.
make_fake_csharp_ls() {
    cat > "$FAKE_BIN_DIR/csharp-ls" <<'EOF'
#!/bin/bash
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/csharp-ls"
}

# Fake dotnet: appends "<args>" to $BATS_TEST_TMPDIR/dotnet_calls and
# "dotnet GIT_PAT=<value|unset>" to $BATS_TEST_TMPDIR/order.  Behaviour is
# read at run time from FAKE_DOTNET_FAIL_MATCH (exit FAKE_DOTNET_FAIL_EXIT,
# default 1, printing FAKE_DOTNET_FAIL_OUTPUT, when the last argument contains
# it) and FAKE_DOTNET_SLEEP (seconds to sleep before exiting).
make_fake_dotnet() {
    local calls_file="$BATS_TEST_TMPDIR/dotnet_calls"
    local order_file="$BATS_TEST_TMPDIR/order"
    cat > "$FAKE_BIN_DIR/dotnet" <<EOF
#!/bin/bash
printf '%s\n' "\$*" >> "${calls_file}"
printf 'dotnet GIT_PAT=%s\n' "\${GIT_PAT:-unset}" >> "${order_file}"
if [[ -n "\${FAKE_DOTNET_SLEEP:-}" ]]; then
    sleep "\${FAKE_DOTNET_SLEEP}"
fi
if [[ -n "\${FAKE_DOTNET_FAIL_MATCH:-}" && "\${!#}" == *"\${FAKE_DOTNET_FAIL_MATCH}"* ]]; then
    printf '%b\n' "\${FAKE_DOTNET_FAIL_OUTPUT-error NU1301: Unable to load the service index}" >&2
    exit "\${FAKE_DOTNET_FAIL_EXIT:-1}"
fi
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/dotnet"
}

# Creates empty files (and their parent directories) under $1.
make_fixture_tree() {
    local root="$1"
    shift
    local rel
    for rel in "$@"; do
        mkdir -p "$root/$(dirname "$rel")"
        : > "$root/$rel"
    done
}

# Writes the restore targets recorded by the fake dotnet, one per line, as
# paths relative to $1 (dotnet is invoked as "dotnet restore <path>").
restored_targets() {
    local root="$1"
    [ -f "$BATS_TEST_TMPDIR/dotnet_calls" ] || return 0
    sed -e 's/^restore //' -e "s#^${root}/##" "$BATS_TEST_TMPDIR/dotnet_calls"
}

# Fake claude that appends every invocation's argv to $BATS_TEST_TMPDIR/claude_args
# and $BATS_TEST_TMPDIR/order: a transient 5xx result on the first call (so the
# entrypoint resumes via claude -c), success on the second.
make_fake_claude_record_args_transient_then_success() {
    local args_file="$BATS_TEST_TMPDIR/claude_args"
    local order_file="$BATS_TEST_TMPDIR/order"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
printf '%s\n' "\$*" >> "${args_file}"
echo claude >> "${order_file}"
if [ "\$(wc -l < "${args_file}")" -eq 1 ]; then
    printf '%s\n' '{"is_error":true,"api_error_status":503,"result":"API Error: Service Unavailable","type":"result"}'
    exit 1
fi
printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

@test "csharp lsp: a solution in a subfolder is restored and the plugin is enabled" {
    load_prepare_csharp_lsp
    make_fake_csharp_ls
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" src/App.slnx src/App/App.csproj node_modules/pkg/Ignored.sln

    prepare_csharp_lsp "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ "$(restored_targets "$repo")" = "src/App.slnx" ]
    [ "${CSHARP_LSP_PLUGIN_ARGS[*]}" = "--plugin-dir /opt/claude-plugins/csharp-lsp" ]
    grep -qx "C# LSP: enabled" "$BATS_TEST_TMPDIR/log"
}

@test "csharp lsp: every solution is restored when there are several" {
    load_prepare_csharp_lsp
    make_fake_csharp_ls
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" Root.sln tools/Tools.slnx tools/Tool/Tool.csproj

    prepare_csharp_lsp "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ "$(restored_targets "$repo")" = "$(printf '%s\n' Root.sln tools/Tools.slnx)" ]
    [ "${#CSHARP_LSP_PLUGIN_ARGS[@]}" -eq 2 ]
    grep -qx "C# LSP: enabled" "$BATS_TEST_TMPDIR/log"
}

@test "csharp lsp: without solutions every csproj/fsproj outside node_modules is restored" {
    load_prepare_csharp_lsp
    make_fake_csharp_ls
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" a/A.csproj b/nested/B.fsproj node_modules/x/X.csproj web/node_modules/y/Y.fsproj

    prepare_csharp_lsp "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ "$(restored_targets "$repo")" = "$(printf '%s\n' a/A.csproj b/nested/B.fsproj)" ]
    [ "${CSHARP_LSP_PLUGIN_ARGS[*]}" = "--plugin-dir /opt/claude-plugins/csharp-lsp" ]
    grep -qx "C# LSP: enabled" "$BATS_TEST_TMPDIR/log"
}

@test "csharp lsp: a failing restore disables the plugin and names the reason" {
    load_prepare_csharp_lsp
    make_fake_csharp_ls
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" A.sln B.sln
    export FAKE_DOTNET_FAIL_MATCH="A.sln"

    prepare_csharp_lsp "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ "${#CSHARP_LSP_PLUGIN_ARGS[@]}" -eq 0 ]
    grep -q "^C# LSP: disabled (dotnet restore failed for A.sln" "$BATS_TEST_TMPDIR/log"
    ! grep -q "C# LSP: enabled" "$BATS_TEST_TMPDIR/log"
    ! grep -q "FOUNDRY_BOOTSTRAP_FAILED" "$BATS_TEST_TMPDIR/log"
}

@test "csharp lsp: a restore that exceeds the overall timeout disables the plugin" {
    load_prepare_csharp_lsp
    CSHARP_LSP_RESTORE_TIMEOUT_SECONDS=1
    make_fake_csharp_ls
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" App.sln
    export FAKE_DOTNET_SLEEP=10

    local started=$SECONDS
    prepare_csharp_lsp "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ $(( SECONDS - started )) -lt 8 ]
    [ "${#CSHARP_LSP_PLUGIN_ARGS[@]}" -eq 0 ]
    grep -qx "C# LSP: disabled (restore exceeded 1s)" "$BATS_TEST_TMPDIR/log"
}

@test "csharp lsp: the timeout bounds all restores together, not each one" {
    load_prepare_csharp_lsp
    CSHARP_LSP_RESTORE_TIMEOUT_SECONDS=3
    make_fake_csharp_ls
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" A.sln B.sln C.sln
    export FAKE_DOTNET_SLEEP=2

    prepare_csharp_lsp "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ "${#CSHARP_LSP_PLUGIN_ARGS[@]}" -eq 0 ]
    grep -qx "C# LSP: disabled (restore exceeded 3s)" "$BATS_TEST_TMPDIR/log"
    [ "$(wc -l < "$BATS_TEST_TMPDIR/dotnet_calls")" -lt 3 ]
}

@test "csharp lsp: no solution or project files means no restore and no plugin" {
    load_prepare_csharp_lsp
    make_fake_csharp_ls
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" README.md node_modules/x/X.csproj

    prepare_csharp_lsp "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ ! -f "$BATS_TEST_TMPDIR/dotnet_calls" ]
    [ "${#CSHARP_LSP_PLUGIN_ARGS[@]}" -eq 0 ]
    grep -qx "C# LSP: disabled (no solution or project files)" "$BATS_TEST_TMPDIR/log"
}

@test "csharp lsp: csharp-ls missing from PATH means no restore and no plugin" {
    load_prepare_csharp_lsp
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" App.sln
    local safe_path
    safe_path="$(make_sanitized_path_without csharp-ls)"

    PATH="$safe_path" prepare_csharp_lsp "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ ! -f "$BATS_TEST_TMPDIR/dotnet_calls" ]
    [ "${#CSHARP_LSP_PLUGIN_ARGS[@]}" -eq 0 ]
    grep -qx "C# LSP: disabled (csharp-ls not on PATH)" "$BATS_TEST_TMPDIR/log"
}

@test "csharp lsp entrypoint: a clean restore passes --plugin-dir to both claude -p and the claude -c retry" {
    set_required_env
    make_fake_git
    make_fake_csharp_ls
    make_fake_dotnet
    make_fake_claude_record_args_transient_then_success
    make_fixture_tree "$FOUNDRY_WORKSPACE_DIR" src/App.slnx

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$output" == *"C# LSP: enabled"* ]]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_args")" -eq 2 ]
    local first resume
    first="$(sed -n 1p "$BATS_TEST_TMPDIR/claude_args")"
    resume="$(sed -n 2p "$BATS_TEST_TMPDIR/claude_args")"
    [[ "$first" == "-p "* ]]
    [[ "$resume" == "-c -p "* ]]
    [[ "$first" == *"--plugin-dir /opt/claude-plugins/csharp-lsp"* ]]
    [[ "$resume" == *"--plugin-dir /opt/claude-plugins/csharp-lsp"* ]]
    # The retry reuses the decision: the repo is restored exactly once.
    [ "$(wc -l < "$BATS_TEST_TMPDIR/dotnet_calls")" -eq 1 ]
}

@test "csharp lsp entrypoint: a failed restore passes the csharp-lsp plugin to neither claude invocation and the run continues" {
    set_required_env
    make_fake_git
    make_fake_csharp_ls
    make_fake_dotnet
    make_fake_claude_record_args_transient_then_success
    make_fixture_tree "$FOUNDRY_WORKSPACE_DIR" App.sln
    export FAKE_DOTNET_FAIL_MATCH="App.sln"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$output" == *"C# LSP: disabled (dotnet restore failed for"* ]]
    [[ "$output" != *"FOUNDRY_BOOTSTRAP_FAILED"* ]]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_args")" -eq 2 ]
    ! grep -q -- "--plugin-dir /opt/claude-plugins/csharp-lsp" "$BATS_TEST_TMPDIR/claude_args"
}

@test "csharp lsp entrypoint: without csharp-ls on PATH no restore runs and the csharp-lsp plugin is not passed" {
    set_required_env
    make_fake_git
    make_fake_dotnet
    make_fake_claude_record_args_transient_then_success
    make_fixture_tree "$FOUNDRY_WORKSPACE_DIR" App.sln
    local safe_path
    safe_path="$(make_sanitized_path_without csharp-ls)"

    run env PATH="$safe_path" bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$output" == *"C# LSP: disabled (csharp-ls not on PATH)"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/dotnet_calls" ]
    ! grep -q -- "--plugin-dir /opt/claude-plugins/csharp-lsp" "$BATS_TEST_TMPDIR/claude_args"
}

# prepare_postmortem_lsp_test — a restricted postmortem run over a repo with a solution,
# with csharp-ls and dotnet faked so a restore would succeed.
prepare_postmortem_lsp_test() {
    set_required_env
    make_role_fixture "$FOUNDRY_ROLES_DIR" postmortem
    export WORKER_ROLE="postmortem" WORKER_CAPABILITY="restricted"
    make_fake_git
    make_fake_csharp_ls
    make_fake_dotnet
    make_fake_claude_record_args_transient_then_success
    make_fixture_tree "$FOUNDRY_WORKSPACE_DIR" App.sln
}

@test "csharp lsp entrypoint: WORKER_CODE_INTELLIGENCE=false skips the restore and passes the csharp-lsp plugin to neither claude invocation" {
    prepare_postmortem_lsp_test
    export WORKER_CODE_INTELLIGENCE=false

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$stderr" == *"C# LSP: disabled (role declares no code intelligence)"* ]]
    [[ "$stderr" != *"C# LSP: restoring"* ]]
    [[ "$stderr" != *"C# LSP: enabled"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/dotnet_calls" ]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_args")" -eq 2 ]
    ! grep -q -- "--plugin-dir /opt/claude-plugins/csharp-lsp" "$BATS_TEST_TMPDIR/claude_args"
}

@test "csharp lsp entrypoint: WORKER_CODE_INTELLIGENCE=true restores and enables the csharp-lsp plugin" {
    prepare_postmortem_lsp_test
    export WORKER_CODE_INTELLIGENCE=true

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$stderr" == *"C# LSP: restoring App.sln"* ]]
    [[ "$stderr" == *"C# LSP: enabled"* ]]
    [[ "$stderr" != *"role declares no code intelligence"* ]]
    grep -q -- "--plugin-dir /opt/claude-plugins/csharp-lsp" "$BATS_TEST_TMPDIR/claude_args"
}

@test "csharp lsp entrypoint: without WORKER_CODE_INTELLIGENCE the repo is restored and the csharp-lsp plugin is enabled" {
    prepare_postmortem_lsp_test
    unset WORKER_CODE_INTELLIGENCE

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$stderr" == *"C# LSP: restoring App.sln"* ]]
    [[ "$stderr" == *"C# LSP: enabled"* ]]
    grep -q -- "--plugin-dir /opt/claude-plugins/csharp-lsp" "$BATS_TEST_TMPDIR/claude_args"
}

@test "csharp lsp entrypoint: the restore runs with no GIT_PAT and no provider CLI, immediately before claude" {
    set_required_env
    make_fake_git
    make_fake_csharp_ls
    make_fake_dotnet
    make_fake_claude_record_args_transient_then_success
    make_fixture_tree "$FOUNDRY_WORKSPACE_DIR" App.sln
    export GH_TOKEN="test-gh-token" GIT_PAT="ghp_leaked"
    local order_file="$BATS_TEST_TMPDIR/order"
    cat > "$FAKE_BIN_DIR/gh" <<EOF
#!/bin/bash
echo gh >> "${order_file}"
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/gh"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(cat "$order_file")" = "$(printf '%s\n' 'dotnet GIT_PAT=unset' claude claude)" ]
}

# ---------------------------------------------------------------------------
# Language plugins (prepare_language_plugins, ADR 0135): the csharp plugin of
# Language Skills is loaded for roles that carry Language Rules, when the
# repository holds a solution or C# project, whatever the C# LSP decided.
# ---------------------------------------------------------------------------

load_prepare_language_plugins() {
    local func_body
    func_body="$(awk '/^(prepare_language_plugins|find_build_files)\(\)/,/^\}/' "$ENTRYPOINT")"
    eval "$func_body"
}

@test "language plugins: a csproj with language rules on loads the csharp plugin" {
    load_prepare_language_plugins
    export WORKER_LANGUAGE_RULES=on
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" src/App/App.csproj

    prepare_language_plugins "$FOUNDRY_LANGUAGES_DIR" "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ "${LANGUAGE_PLUGIN_ARGS[*]}" = "--plugin-dir $FOUNDRY_LANGUAGES_DIR/csharp" ]
    grep -qx "Language plugins: csharp" "$BATS_TEST_TMPDIR/log"
}

@test "language plugins: a solution file alone loads the csharp plugin" {
    load_prepare_language_plugins
    export WORKER_LANGUAGE_RULES=on
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" App.slnx

    prepare_language_plugins "$FOUNDRY_LANGUAGES_DIR" "$repo" 2> /dev/null

    [ "${LANGUAGE_PLUGIN_ARGS[*]}" = "--plugin-dir $FOUNDRY_LANGUAGES_DIR/csharp" ]
}

@test "language plugins: a repository without sln, slnx or csproj loads no language plugin" {
    load_prepare_language_plugins
    export WORKER_LANGUAGE_RULES=on
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" Lib/Lib.fsproj package.json node_modules/pkg/Pkg.csproj

    prepare_language_plugins "$FOUNDRY_LANGUAGES_DIR" "$repo" 2> /dev/null

    [ "${#LANGUAGE_PLUGIN_ARGS[@]}" -eq 0 ]
}

@test "language plugins: a role without language rules loads no language plugin" {
    load_prepare_language_plugins
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" App.sln

    prepare_language_plugins "$FOUNDRY_LANGUAGES_DIR" "$repo" 2> /dev/null

    [ "${#LANGUAGE_PLUGIN_ARGS[@]}" -eq 0 ]
}

@test "language plugins: a plugin missing from the image is skipped with a warning" {
    load_prepare_language_plugins
    export WORKER_LANGUAGE_RULES=on
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" App.sln

    prepare_language_plugins "$BATS_TEST_TMPDIR/no-languages" "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ "${#LANGUAGE_PLUGIN_ARGS[@]}" -eq 0 ]
    grep -q "^WARNING: language plugin $BATS_TEST_TMPDIR/no-languages/csharp is missing" "$BATS_TEST_TMPDIR/log"
}

@test "language plugins entrypoint: the csharp plugin reaches both claude -p and the claude -c resume, even without csharp-ls" {
    set_required_env
    make_fake_git
    make_fake_dotnet
    make_fake_claude_record_args_transient_then_success
    make_fixture_tree "$FOUNDRY_WORKSPACE_DIR" src/App/App.csproj
    export WORKER_LANGUAGE_RULES=on
    local safe_path
    safe_path="$(make_sanitized_path_without csharp-ls)"

    run env PATH="$safe_path" bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_args")" -eq 2 ]
    [[ "$(sed -n 1p "$BATS_TEST_TMPDIR/claude_args")" == *"--plugin-dir $FOUNDRY_LANGUAGES_DIR/csharp"* ]]
    [[ "$(sed -n 2p "$BATS_TEST_TMPDIR/claude_args")" == "-c -p "*"--plugin-dir $FOUNDRY_LANGUAGES_DIR/csharp"* ]]
}

@test "language plugins entrypoint: without language rules neither claude invocation loads the csharp plugin" {
    set_required_env
    make_fake_git
    make_fake_dotnet
    make_fake_claude_record_args_transient_then_success
    make_fixture_tree "$FOUNDRY_WORKSPACE_DIR" src/App/App.csproj

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_args")" -eq 2 ]
    ! grep -q -- "--plugin-dir $FOUNDRY_LANGUAGES_DIR/csharp" "$BATS_TEST_TMPDIR/claude_args"
}

# ---------------------------------------------------------------------------
# Language loads report: one FOUNDRY_LANGUAGE_RULES stderr line on the normal
# exit path of roles that carry Language Rules, naming the rules the hook's
# delivery log recorded and the Language Skills the stream-json shows loaded.
# ---------------------------------------------------------------------------

load_language_loads_report() {
    local func_body
    func_body="$(awk '/^(language_skills_loaded|join_names|report_language_rules)\(\)/,/^\}/' "$ENTRYPOINT")"
    eval "$func_body"
    LANGUAGE_SKILLS_LOADED=()
}

# skill_call <id> <skill> — an assistant event holding one Skill tool_use block.
skill_call() {
    printf '{"type":"assistant","message":{"content":[{"type":"tool_use","id":"%s","name":"Skill","input":{"skill":"%s"}}]}}\n' "$1" "$2"
}

# skill_result <id> <is_error> — a user event holding the tool_result of <id>.
skill_result() {
    printf '{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"%s","is_error":%s,"content":"ok"}]}}\n' "$1" "$2"
}

write_delivery_log() {
    mkdir -p "$FOUNDRY_LANGUAGE_RULES_DIR"
    printf '%s\n' "$@" > "$FOUNDRY_LANGUAGE_RULES_DIR/delivery.log"
}

@test "language skills: a successful Skill call of a language skill is recorded by its bare name" {
    load_language_loads_report
    { skill_call t1 csharp-unions; skill_result t1 false; } > "$BATS_TEST_TMPDIR/out"

    run language_skills_loaded "$BATS_TEST_TMPDIR/out" "$FOUNDRY_LANGUAGES_DIR"

    [ "$output" = "csharp-unions" ]
}

@test "language skills: a plugin-prefixed skill name is recorded without its prefix" {
    load_language_loads_report
    { skill_call t1 foundry-language-csharp:csharp-unions; skill_result t1 false; } > "$BATS_TEST_TMPDIR/out"

    run language_skills_loaded "$BATS_TEST_TMPDIR/out" "$FOUNDRY_LANGUAGES_DIR"

    [ "$output" = "csharp-unions" ]
}

@test "language skills: a Skill call whose tool_result is an error is not recorded" {
    load_language_loads_report
    { skill_call t1 csharp-unions; skill_result t1 true; } > "$BATS_TEST_TMPDIR/out"

    run language_skills_loaded "$BATS_TEST_TMPDIR/out" "$FOUNDRY_LANGUAGES_DIR"

    [ -z "$output" ]
}

@test "language skills: a skill that is not a language skill is not recorded, and non-JSON lines are skipped" {
    load_language_loads_report
    { echo "not json"; skill_call t1 some-other-skill; skill_result t1 false; } > "$BATS_TEST_TMPDIR/out"

    run language_skills_loaded "$BATS_TEST_TMPDIR/out" "$FOUNDRY_LANGUAGES_DIR"

    [ "$status" -eq 0 ]
    [ -z "$output" ]
}

@test "language rules report: loaded and failed rules come from the delivery log, de-duplicated and sorted" {
    load_language_loads_report
    export WORKER_LANGUAGE_RULES=on
    write_delivery_log $'loaded\tzeta\tA/A.csproj\tnet11.0' $'loaded\tcsharp-unions\tA/A.csproj\tnet11.0' \
        $'loaded\tcsharp-unions\tB/B.csproj\tnet11.0' $'failed\todd\tunknown predicate path'
    LANGUAGE_SKILLS_LOADED=(csharp-unions csharp-unions)

    run report_language_rules

    [ "$output" = "FOUNDRY_LANGUAGE_RULES loaded=csharp-unions,zeta skills=csharp-unions failed=odd" ]
}

@test "language rules report: a missing delivery log reports empty lists" {
    load_language_loads_report
    export WORKER_LANGUAGE_RULES=on

    run report_language_rules

    [ "$output" = "FOUNDRY_LANGUAGE_RULES loaded= skills= failed=" ]
}

@test "language rules report: a role without language rules reports nothing" {
    load_language_loads_report
    write_delivery_log $'loaded\tcsharp-unions\tA/A.csproj\tnet11.0'

    run report_language_rules

    [ -z "$output" ]
}

make_fake_claude_skill_then_transient_then_success() {
    local count_file="$BATS_TEST_TMPDIR/claude_call_count"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
count=\$(( \$(cat "${count_file}" 2> /dev/null || echo 0) + 1 ))
printf '%d' "\$count" > "${count_file}"
if [ "\$count" -eq 1 ]; then
    printf '%s\n' '$(skill_call t1 csharp-unions)' '$(skill_result t1 false)'
    printf '%s\n' '{"is_error":true,"api_error_status":503,"result":"API Error: Service Unavailable","type":"result"}'
    exit 1
fi
printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

@test "language rules entrypoint: one line on stderr after the resume keeps the first call's skill loads" {
    set_required_env
    make_fake_git
    make_fake_claude_skill_then_transient_then_success
    export WORKER_LANGUAGE_RULES=on
    write_delivery_log $'loaded\tcsharp-unions\tA/A.csproj\tnet11.0'

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/claude_call_count")" -eq 2 ]
    [ "$(grep -c '^FOUNDRY_LANGUAGE_RULES ' <<< "$stderr")" -eq 1 ]
    grep -qx 'FOUNDRY_LANGUAGE_RULES loaded=csharp-unions skills=csharp-unions failed=' <<< "$stderr"
    ! grep -q 'FOUNDRY_LANGUAGE_RULES' <<< "$output"
}

@test "language rules entrypoint: a role without language rules prints no line" {
    set_required_env
    make_fake_git
    make_fake_claude_skill_then_transient_then_success
    write_delivery_log $'loaded\tcsharp-unions\tA/A.csproj\tnet11.0'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    ! grep -q 'FOUNDRY_LANGUAGE_RULES' <<< "$output"
}

# ---------------------------------------------------------------------------
# Package restore gate: a full-capability run whose repository declares Package
# Sources fails the bootstrap at stage=package-restore when a pre-restore fails
# other than by timing out; every other run keeps "no LSP" and continues.
# ---------------------------------------------------------------------------

@test "package restore: a full run with package sources fails at stage package-restore naming the target and the first error line" {
    load_prepare_csharp_lsp
    make_fake_csharp_ls
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" src/A.sln src/B.sln
    export WORKER_CAPABILITY=full PACKAGE_SOURCES_DECLARED=1
    export FAKE_DOTNET_FAIL_MATCH="A.sln"
    export FAKE_DOTNET_FAIL_OUTPUT='  Determining projects to restore...\n    /repo/A.csproj : error NU1301: Unable to load the service index  \n    /repo/A.csproj : error NU1101: second error'

    run --separate-stderr prepare_csharp_lsp "$repo"

    [ "$status" -ne 0 ]
    local sentinel
    sentinel="$(grep '^FOUNDRY_BOOTSTRAP_FAILED ' <<< "$stderr")"
    [ "$sentinel" = "FOUNDRY_BOOTSTRAP_FAILED stage=package-restore detail=src/A.sln: /repo/A.csproj : error NU1301: Unable to load the service index" ]
    [ "$(restored_targets "$repo")" = "src/A.sln" ]
    [[ "$stderr" != *"C# LSP: enabled"* ]]
}

@test "package restore: the detail falls back to the exit code when the restore output has no error line" {
    load_prepare_csharp_lsp
    make_fake_csharp_ls
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" A.sln
    export WORKER_CAPABILITY=full PACKAGE_SOURCES_DECLARED=1
    export FAKE_DOTNET_FAIL_MATCH="A.sln" FAKE_DOTNET_FAIL_OUTPUT="Restore failed." FAKE_DOTNET_FAIL_EXIT=3

    run --separate-stderr prepare_csharp_lsp "$repo"

    [ "$status" -ne 0 ]
    [ "$(grep '^FOUNDRY_BOOTSTRAP_FAILED ' <<< "$stderr")" = "FOUNDRY_BOOTSTRAP_FAILED stage=package-restore detail=A.sln: dotnet restore exited 3" ]
}

@test "package restore: a full run with package sources whose restore times out disables the LSP and continues" {
    load_prepare_csharp_lsp
    make_fake_csharp_ls
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" A.sln
    export WORKER_CAPABILITY=full PACKAGE_SOURCES_DECLARED=1
    export FAKE_DOTNET_FAIL_MATCH="A.sln" FAKE_DOTNET_FAIL_EXIT=124

    prepare_csharp_lsp "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ "${#CSHARP_LSP_PLUGIN_ARGS[@]}" -eq 0 ]
    grep -qx "C# LSP: disabled (restore exceeded 300s)" "$BATS_TEST_TMPDIR/log"
    ! grep -q "FOUNDRY_BOOTSTRAP_FAILED" "$BATS_TEST_TMPDIR/log"
}

@test "package restore: a restricted run with package sources whose restore fails disables the LSP and continues" {
    load_prepare_csharp_lsp
    make_fake_csharp_ls
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" A.sln
    export WORKER_CAPABILITY=restricted PACKAGE_SOURCES_DECLARED=1
    export FAKE_DOTNET_FAIL_MATCH="A.sln"

    prepare_csharp_lsp "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ "${#CSHARP_LSP_PLUGIN_ARGS[@]}" -eq 0 ]
    grep -q "^C# LSP: disabled (dotnet restore failed for A.sln with exit code 1)" "$BATS_TEST_TMPDIR/log"
    ! grep -q "FOUNDRY_BOOTSTRAP_FAILED" "$BATS_TEST_TMPDIR/log"
}

@test "package restore: a full run without package sources whose restore fails disables the LSP and continues" {
    load_prepare_csharp_lsp
    make_fake_csharp_ls
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" A.sln
    export WORKER_CAPABILITY=full
    unset PACKAGE_SOURCES_DECLARED
    export FAKE_DOTNET_FAIL_MATCH="A.sln"

    prepare_csharp_lsp "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ "${#CSHARP_LSP_PLUGIN_ARGS[@]}" -eq 0 ]
    grep -q "^C# LSP: disabled (dotnet restore failed for A.sln with exit code 1)" "$BATS_TEST_TMPDIR/log"
    ! grep -q "FOUNDRY_BOOTSTRAP_FAILED" "$BATS_TEST_TMPDIR/log"
}

@test "package restore entrypoint: a full run with FOUNDRY_NUGET_CONFIG whose restore fails never starts claude" {
    set_required_env
    make_fake_git
    make_fake_csharp_ls
    make_fake_dotnet
    make_fake_claude_record_args_transient_then_success
    make_fixture_tree "$FOUNDRY_WORKSPACE_DIR" App.sln
    FOUNDRY_NUGET_CONFIG="$(printf '%s' '<configuration />' | base64 -w 0)"
    export FOUNDRY_NUGET_CONFIG
    export FAKE_DOTNET_FAIL_MATCH="App.sln"

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [ ! -e "$BATS_TEST_TMPDIR/claude_args" ]
    [ "$(grep '^FOUNDRY_BOOTSTRAP_FAILED ' <<< "$stderr")" = "FOUNDRY_BOOTSTRAP_FAILED stage=package-restore detail=App.sln: error NU1301: Unable to load the service index" ]
}

@test "package restore entrypoint: an unreadable FOUNDRY_NUGET_CONFIG still fails a full run whose restore fails" {
    set_required_env
    make_fake_git
    make_fake_csharp_ls
    make_fake_dotnet
    make_fake_claude_record_args_transient_then_success
    make_fixture_tree "$FOUNDRY_WORKSPACE_DIR" App.sln
    export FOUNDRY_NUGET_CONFIG='not base64 !!!'
    export FAKE_DOTNET_FAIL_MATCH="App.sln"

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$stderr" == *"Package sources: FOUNDRY_NUGET_CONFIG unreadable"* ]]
    [ ! -e "$BATS_TEST_TMPDIR/claude_args" ]
    [[ "$(grep '^FOUNDRY_BOOTSTRAP_FAILED ' <<< "$stderr")" == "FOUNDRY_BOOTSTRAP_FAILED stage=package-restore detail=App.sln: "* ]]
}

# ---------------------------------------------------------------------------
# Worker roles (ADR 0095): the run's role and the shared plugin are loaded with
# --plugin-dir; a role the image does not carry fails bootstrap at stage=role.
# ---------------------------------------------------------------------------

@test "role: claude loads the run's role plugin and the shared plugin with --plugin-dir" {
    set_required_env
    make_fake_git
    make_fake_claude_record_args

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local args
    args="$(head -n 1 "$BATS_TEST_TMPDIR/claude_args")"
    [[ "$args" == *"--plugin-dir $FOUNDRY_ROLES_DIR/implement --plugin-dir $FOUNDRY_ROLES_DIR/shared"* ]]
}

@test "role: the transient-error resume loads the same role plugins" {
    set_required_env
    make_fake_git
    make_fake_claude_record_args_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local resume_args
    resume_args="$(sed -n 2p "$BATS_TEST_TMPDIR/claude_args")"
    [[ "$resume_args" =~ (^| )-c( |$) ]]
    [[ "$resume_args" == *"--plugin-dir $FOUNDRY_ROLES_DIR/implement --plugin-dir $FOUNDRY_ROLES_DIR/shared"* ]]
}

@test "role: a role with no folder in the image fails bootstrap at stage=role before cloning" {
    set_required_env
    make_fake_git
    make_fake_claude
    export WORKER_ROLE="review"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=role"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "role: a missing shared plugin fails bootstrap at stage=role" {
    set_required_env
    make_fake_git
    make_fake_claude
    rm -rf "$FOUNDRY_ROLES_DIR/shared"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=role"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "role: a role name that is not a plain slug fails bootstrap at stage=role" {
    set_required_env
    make_fake_git
    make_fake_claude
    make_role_fixture "$BATS_TEST_TMPDIR" outside
    export WORKER_ROLE="../outside"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=role"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "role: the shared plugin cannot be dispatched as a role" {
    set_required_env
    make_fake_git
    make_fake_claude
    export WORKER_ROLE="shared"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=role"* ]]
}

@test "role: a missing WORKER_ROLE stops the entrypoint before cloning" {
    set_required_env
    make_fake_git
    make_fake_claude
    unset WORKER_ROLE

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"WORKER_ROLE is required"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

# ---------------------------------------------------------------------------
# Verdict schemas (ADR 0094): a role's optional verdict.schema.json is passed to
# both claude invocations with --json-schema, with the shared $defs merged in.
# ---------------------------------------------------------------------------

# write_verdict_fixture — gives the implement fixture role a verdict schema that
# references the shared questions definition, and writes that definition.
write_verdict_fixture() {
    printf '%s\n' '{"type":"object","required":["outcome"],"properties":{"outcome":{"enum":["done","needs_input"]},"questions":{"$ref":"#/$defs/questions"}}}' \
        > "$FOUNDRY_ROLES_DIR/implement/verdict.schema.json"
    printf '%s\n' '{"$defs":{"questions":{"type":"array","minItems":1}}}' \
        > "$FOUNDRY_ROLES_DIR/shared/verdict.defs.json"
}

# The schema the entrypoint must pass: the role schema with the shared $defs merged in.
expected_verdict_schema() {
    jq -c '.["$defs"] = {"questions":{"type":"array","minItems":1}}' "$FOUNDRY_ROLES_DIR/implement/verdict.schema.json"
}

@test "verdict: claude receives the role's verdict schema with the shared definitions via --json-schema" {
    set_required_env
    make_fake_git
    make_fake_claude_record_args
    write_verdict_fixture

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local args
    args="$(head -n 1 "$BATS_TEST_TMPDIR/claude_args")"
    [[ "$args" == *"--json-schema $(expected_verdict_schema)"* ]]
    [[ "$args" == *"--output-format stream-json --verbose"* ]]
}

@test "verdict: the transient-error resume passes the same --json-schema" {
    set_required_env
    make_fake_git
    make_fake_claude_record_args_transient_then_success
    write_verdict_fixture

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local resume_args
    resume_args="$(sed -n 2p "$BATS_TEST_TMPDIR/claude_args")"
    [[ "$resume_args" =~ (^| )-c( |$) ]]
    [[ "$resume_args" == *"--json-schema $(expected_verdict_schema)"* ]]
    [[ "$resume_args" == *"--output-format stream-json --verbose"* ]]
}

@test "verdict: a role without verdict.schema.json gets no --json-schema" {
    set_required_env
    make_fake_git
    make_fake_claude_record_args_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_args")" -eq 2 ]
    ! grep -q -- "--json-schema" "$BATS_TEST_TMPDIR/claude_args"
}

@test "verdict: a role schema without shared definitions is passed as-is" {
    set_required_env
    make_fake_git
    make_fake_claude_record_args
    printf '%s\n' '{"type":"object","required":["outcome"]}' > "$FOUNDRY_ROLES_DIR/implement/verdict.schema.json"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$(head -n 1 "$BATS_TEST_TMPDIR/claude_args")" == *'--json-schema {"type":"object","required":["outcome"]}'* ]]
}

@test "verdict: a verdict schema that is not valid JSON fails bootstrap at stage=role before cloning" {
    set_required_env
    make_fake_git
    make_fake_claude
    printf '%s\n' '{"type":' > "$FOUNDRY_ROLES_DIR/implement/verdict.schema.json"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=role"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "verdict: shared verdict definitions that are not valid JSON fail bootstrap at stage=role" {
    set_required_env
    make_fake_git
    make_fake_claude
    write_verdict_fixture
    printf '%s\n' 'not json' > "$FOUNDRY_ROLES_DIR/shared/verdict.defs.json"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=role"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

assert_top_level_combinator_fails_bootstrap() {
    local keyword="$1"
    local schema_file="$FOUNDRY_ROLES_DIR/implement/verdict.schema.json"
    set_required_env
    make_fake_git
    make_fake_claude
    printf '{"type":"object","required":["outcome"],"%s":[{"required":["outcome"]}]}\n' "$keyword" > "$schema_file"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=role"* ]]
    [[ "$output" == *"$schema_file has a top-level $keyword"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
    [ ! -d "$FOUNDRY_WORKSPACE_DIR" ]
}

@test "verdict: a nested allOf under a top-level if/then/else passes to claude unchanged" {
    set_required_env
    make_fake_git
    make_fake_claude_record_args
    local schema='{"type":"object","required":["outcome"],"properties":{"outcome":{"allOf":[{"enum":["done","needs_input"]}]}},"if":{"properties":{"outcome":{"const":"needs_input"}},"required":["outcome"]},"then":{"required":["questions"]},"else":{"required":["pullRequest"]}}'
    printf '%s\n' "$schema" > "$FOUNDRY_ROLES_DIR/implement/verdict.schema.json"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$(head -n 1 "$BATS_TEST_TMPDIR/claude_args")" == *"--json-schema $schema"* ]]
}

@test "verdict: a verdict schema with a top-level allOf fails bootstrap at stage=role before cloning" {
    assert_top_level_combinator_fails_bootstrap allOf
}

@test "verdict: a verdict schema with a top-level anyOf fails bootstrap at stage=role before cloning" {
    assert_top_level_combinator_fails_bootstrap anyOf
}

@test "verdict: a verdict schema with a top-level oneOf fails bootstrap at stage=role before cloning" {
    assert_top_level_combinator_fails_bootstrap oneOf
}

@test "verdict: a verdict schema with several top-level combinators names each one in the bootstrap failure" {
    set_required_env
    make_fake_git
    make_fake_claude
    printf '%s\n' '{"type":"object","required":["outcome"],"allOf":[{"required":["outcome"]}],"oneOf":[{"required":["outcome"]}]}' > "$FOUNDRY_ROLES_DIR/implement/verdict.schema.json"

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=role"* ]]
    [[ "$output" == *"has a top-level allOf, oneOf"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
    [ ! -d "$FOUNDRY_WORKSPACE_DIR" ]
}

# ---------------------------------------------------------------------------
# Capability profile tests (ADR 0098)
#
# The entrypoint chooses the claude flags, the clone depth and the provider
# credentials from WORKER_CAPABILITY, never from WORKER_ROLE.
# ---------------------------------------------------------------------------

# Write a fake claude that records, per invocation, its argv to claude_args and
# whether each provider credential reached it to claude_env.  The first call
# fails transiently and the second (-c resume) succeeds, so both invocations run.
make_fake_claude_record_args_and_env_transient_then_success() {
    local args_file="$BATS_TEST_TMPDIR/claude_args"
    local env_file="$BATS_TEST_TMPDIR/claude_env"
    cat > "$FAKE_BIN_DIR/claude" <<FAKE
#!/bin/bash
printf '%s\n' "\$*" >> "${args_file}"
printf 'GH_TOKEN=%s GITLAB_TOKEN=%s GIT_PAT=%s BRANCH_NAME=%s\n' \
    "\${GH_TOKEN-unset}" "\${GITLAB_TOKEN-unset}" "\${GIT_PAT-unset}" "\${BRANCH_NAME-unset}" >> "${env_file}"
if [ "\$(wc -l < "${args_file}")" -eq 1 ]; then
    printf '%s\n' '{"is_error":true,"api_error_status":503,"result":"API Error","type":"result"}'
    exit 1
fi
printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
exit 0
FAKE
    chmod +x "$FAKE_BIN_DIR/claude"
}

# Write a fake git that records every invocation's argv to git_args.
make_fake_git_record_args() {
    local args_file="$BATS_TEST_TMPDIR/git_args"
    cat > "$FAKE_BIN_DIR/git" <<FAKE
#!/bin/bash
printf '%s\n' "\$*" >> "${args_file}"
case "\${1:-}" in
    clone) mkdir -p "\$FOUNDRY_WORKSPACE_DIR" ;;
esac
exit 0
FAKE
    chmod +x "$FAKE_BIN_DIR/git"
}

# Fake gh/glab that record they were asked to set up push credentials.
make_fake_provider_clis_record_calls() {
    local calls_file="$BATS_TEST_TMPDIR/provider_cli_calls"
    local cli
    for cli in gh glab; do
        cat > "$FAKE_BIN_DIR/$cli" <<FAKE
#!/bin/bash
printf '%s %s\n' "$cli" "\$*" >> "${calls_file}"
exit 0
FAKE
        chmod +x "$FAKE_BIN_DIR/$cli"
    done
}

@test "capability: a restricted run starts both claude invocations with --restricted --strict-mcp-config" {
    set_required_env
    export WORKER_CAPABILITY="restricted"
    make_fake_git
    make_fake_claude_record_args_and_env_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_args")" -eq 2 ]
    local first resume
    first="$(sed -n 1p "$BATS_TEST_TMPDIR/claude_args")"
    resume="$(sed -n 2p "$BATS_TEST_TMPDIR/claude_args")"
    [[ "$first" =~ (^| )--restricted( |$) ]]
    [[ "$first" =~ (^| )--strict-mcp-config( |$) ]]
    [[ "$resume" =~ (^| )-c( |$) ]]
    [[ "$resume" =~ (^| )--restricted( |$) ]]
    [[ "$resume" =~ (^| )--strict-mcp-config( |$) ]]
}

@test "capability: a restricted run never passes --dangerously-skip-permissions" {
    set_required_env
    export WORKER_CAPABILITY="restricted"
    make_fake_git
    make_fake_claude_record_args_and_env_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_args")" -eq 2 ]
    ! grep -q -- "--dangerously-skip-permissions" "$BATS_TEST_TMPDIR/claude_args"
}

@test "capability: a restricted run passes the role's verdict schema to both claude invocations" {
    set_required_env
    export WORKER_CAPABILITY="restricted"
    make_fake_git
    make_fake_claude_record_args_and_env_transient_then_success
    printf '%s\n' '{"type":"object","required":["outcome"]}' > "$FOUNDRY_ROLES_DIR/implement/verdict.schema.json"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$(sed -n 1p "$BATS_TEST_TMPDIR/claude_args")" == *'--json-schema {"type":"object","required":["outcome"]}'* ]]
    [[ "$(sed -n 2p "$BATS_TEST_TMPDIR/claude_args")" == *'--json-schema {"type":"object","required":["outcome"]}'* ]]
}

@test "capability: a restricted run reaches claude with no provider token, no GIT_PAT and no branch" {
    set_required_env
    export WORKER_CAPABILITY="restricted"
    export GH_TOKEN="ghp_leaked"
    export GITLAB_TOKEN="glpat-leaked"
    export BRANCH_NAME="feat/1-leaked"
    make_fake_git
    make_fake_provider_clis_record_calls
    make_fake_claude_record_args_and_env_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(sort -u "$BATS_TEST_TMPDIR/claude_env")" = "GH_TOKEN=unset GITLAB_TOKEN=unset GIT_PAT=unset BRANCH_NAME=unset" ]
    [ ! -f "$BATS_TEST_TMPDIR/provider_cli_calls" ]
}

@test "capability: a restricted run clones the base bundle and switches to no branch" {
    set_required_env
    export WORKER_CAPABILITY="restricted"
    export BRANCH_NAME="feat/1-leaked"
    make_fake_git_record_args
    make_fake_claude_record_args

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(grep '^clone ' "$BATS_TEST_TMPDIR/git_args")" = "clone --quiet $FOUNDRY_HANDOFF_DIR/in/base.bundle $FOUNDRY_WORKSPACE_DIR" ]
    ! grep -q '^switch ' "$BATS_TEST_TMPDIR/git_args"
}


# Write a fake dockerd-rootless.sh that records it was started, then fails fast.
make_fake_dockerd_record_start() {
    local started_file="$BATS_TEST_TMPDIR/dockerd_started"
    cat > "$FAKE_BIN_DIR/dockerd-rootless.sh" <<FAKE
#!/bin/bash
echo "dockerd-started" > "${started_file}"
exit 1
FAKE
    chmod +x "$FAKE_BIN_DIR/dockerd-rootless.sh"
}

# Write a fake claude that records the DOCKER_HOST and Testcontainers host it was started with.
make_fake_claude_record_docker_env() {
    local env_file="$BATS_TEST_TMPDIR/claude_docker_env"
    cat > "$FAKE_BIN_DIR/claude" <<FAKE
#!/bin/bash
printf 'DOCKER_HOST=%s TESTCONTAINERS_HOST_OVERRIDE=%s\n' "\${DOCKER_HOST-unset}" "\${TESTCONTAINERS_HOST_OVERRIDE-unset}" > "${env_file}"
exit 0
FAKE
    chmod +x "$FAKE_BIN_DIR/claude"
}

@test "capability: a restricted run starts no dockerd even when dockerd-rootless.sh is on PATH" {
    set_required_env
    export WORKER_CAPABILITY="restricted"
    make_fake_git
    make_fake_claude_record_docker_env
    make_fake_docker_unhealthy
    make_fake_dockerd_record_start

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ ! -f "$BATS_TEST_TMPDIR/dockerd_started" ]
    [[ "$output" != *"Starting rootless dockerd"* ]]
    [[ "$output" != *"FOUNDRY_DOCKER_UNAVAILABLE"* ]]
}

@test "capability: a restricted run reaches claude with DOCKER_HOST and the Testcontainers host unset" {
    set_required_env
    export WORKER_CAPABILITY="restricted"
    export DOCKER_HOST="unix:///leaked.sock"
    export TESTCONTAINERS_HOST_OVERRIDE="leaked"
    make_fake_git
    make_fake_claude_record_docker_env
    make_fake_docker_unhealthy
    make_fake_dockerd_record_start

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/claude_docker_env")" = "DOCKER_HOST=unset TESTCONTAINERS_HOST_OVERRIDE=unset" ]
}

@test "capability: a full run with nested Docker enabled starts dockerd when dockerd-rootless.sh is on PATH" {
    set_required_env
    export FOUNDRY_NESTED_DOCKER=1
    make_fake_git
    make_fake_claude_record_docker_env
    make_fake_docker_unhealthy
    make_fake_dockerd_record_start

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/dockerd_started" ]
    [[ "$output" == *"Starting rootless dockerd"* ]]
    [[ "$output" == *"FOUNDRY_DOCKER_UNAVAILABLE"* ]]
}

@test "capability: a full run without nested Docker starts no dockerd and prints no unavailable line" {
    set_required_env
    make_fake_git
    make_fake_claude_record_docker_env
    make_fake_docker_unhealthy
    make_fake_dockerd_record_start

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ ! -f "$BATS_TEST_TMPDIR/dockerd_started" ]
    [[ "$output" != *"Starting rootless dockerd"* ]]
    [[ "$output" != *"FOUNDRY_DOCKER_UNAVAILABLE"* ]]
}

@test "capability: a full run whose nested Docker variable is not 1 starts no dockerd" {
    set_required_env
    export FOUNDRY_NESTED_DOCKER=true
    make_fake_git
    make_fake_claude_record_docker_env
    make_fake_docker_unhealthy
    make_fake_dockerd_record_start

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ ! -f "$BATS_TEST_TMPDIR/dockerd_started" ]
}

@test "capability: a full run without nested Docker reaches claude with DOCKER_HOST and the Testcontainers host unset" {
    set_required_env
    export DOCKER_HOST="unix:///leaked.sock"
    export TESTCONTAINERS_HOST_OVERRIDE="leaked"
    make_fake_git
    make_fake_claude_record_docker_env
    make_fake_docker_unhealthy
    make_fake_dockerd_record_start

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/claude_docker_env")" = "DOCKER_HOST=unset TESTCONTAINERS_HOST_OVERRIDE=unset" ]
}

@test "capability: a restricted run with nested Docker enabled starts no dockerd" {
    set_required_env
    export WORKER_CAPABILITY="restricted"
    export FOUNDRY_NESTED_DOCKER=1
    make_fake_git
    make_fake_claude_record_docker_env
    make_fake_docker_unhealthy
    make_fake_dockerd_record_start

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ ! -f "$BATS_TEST_TMPDIR/dockerd_started" ]
}
@test "capability: a full run keeps --dangerously-skip-permissions and no restricted flags on both invocations" {
    set_required_env
    make_fake_git
    make_fake_claude_record_args_and_env_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_args")" -eq 2 ]
    [ "$(grep -c -- "--dangerously-skip-permissions" "$BATS_TEST_TMPDIR/claude_args")" -eq 2 ]
    ! grep -q -- "--restricted" "$BATS_TEST_TMPDIR/claude_args"
    ! grep -q -- "--strict-mcp-config" "$BATS_TEST_TMPDIR/claude_args"
}

@test "capability: a full run passes the same flags in the same order as before" {
    set_required_env
    make_fake_git
    make_fake_claude_record_args_and_env_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local plugins="--plugin-dir $FOUNDRY_ROLES_DIR/implement --plugin-dir $FOUNDRY_ROLES_DIR/shared"
    [ "$(sed -n 1p "$BATS_TEST_TMPDIR/claude_args")" = "-p test-prompt --append-system-prompt-file $FOUNDRY_HANDOFF_DIR/in/system-prompt.md --dangerously-skip-permissions --output-format stream-json --verbose --max-turns 300 $plugins" ]
    [ "$(sed -n 2p "$BATS_TEST_TMPDIR/claude_args")" = "-c -p test-prompt --dangerously-skip-permissions --output-format stream-json --verbose --max-turns 300 $plugins" ]
}

@test "capability: a full run reaches claude with no provider token and clones the base bundle" {
    set_required_env
    export GH_TOKEN="ghp_leaked" GITLAB_TOKEN="glpat-leaked" GIT_PAT="ghp_leaked"
    export BRANCH_NAME="feat/1-work"
    make_fake_git_record_args
    make_fake_provider_clis_record_calls
    make_fake_claude_record_args_and_env_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(sort -u "$BATS_TEST_TMPDIR/claude_env")" = "GH_TOKEN=unset GITLAB_TOKEN=unset GIT_PAT=unset BRANCH_NAME=feat/1-work" ]
    [ ! -f "$BATS_TEST_TMPDIR/provider_cli_calls" ]
    ! grep -q 'credential' "$BATS_TEST_TMPDIR/git_args"
    [ "$(grep '^clone ' "$BATS_TEST_TMPDIR/git_args")" = "clone --quiet $FOUNDRY_HANDOFF_DIR/in/base.bundle $FOUNDRY_WORKSPACE_DIR" ]
}

@test "capability: the entrypoint sets up no provider credential helper" {
    ! grep -Eq 'gh auth setup-git|glab auth git-credential|credential\.' "$ENTRYPOINT"
}

@test "capability: a missing WORKER_CAPABILITY stops the entrypoint before cloning" {
    set_required_env
    unset WORKER_CAPABILITY
    make_fake_git_record_args
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"WORKER_CAPABILITY is required"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "capability: an unknown WORKER_CAPABILITY fails bootstrap at stage=role before cloning" {
    set_required_env
    export WORKER_CAPABILITY="admin"
    make_fake_git_record_args
    make_fake_claude

    run bash "$ENTRYPOINT"

    echo "OUT: $output" >&3
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=role"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

# ---------------------------------------------------------------------------
# Base bundle clone tests (ADR 0100)
#
# The worker holds no provider credential: it clones the base bundle the
# Publisher wrote to the Hand-off volume.  These tests run the real git against
# a real bundle; only claude is faked.
# ---------------------------------------------------------------------------

# make_base_bundle [run_branch] — writes $FOUNDRY_HANDOFF_DIR/in/base.bundle the
# way the Publisher does: HEAD and the default branch "main", plus run_branch
# (one commit ahead) when given.
make_base_bundle() {
    local seed="$BATS_TEST_TMPDIR/seed"
    command git init --quiet -b main "$seed"
    command git -C "$seed" -c user.name=t -c user.email=t@t commit --quiet --allow-empty -m base
    local refs=(HEAD refs/heads/main)
    if [[ -n "${1:-}" ]]; then
        command git -C "$seed" switch --quiet -c "$1"
        command git -C "$seed" -c user.name=t -c user.email=t@t commit --quiet --allow-empty -m "work on $1"
        command git -C "$seed" switch --quiet main
        refs+=("refs/heads/$1")
    fi
    command git -C "$seed" bundle create "$FOUNDRY_HANDOFF_DIR/in/base.bundle" "${refs[@]}" > /dev/null 2>&1
}

seed_sha() {
    command git -C "$BATS_TEST_TMPDIR/seed" rev-parse "$1"
}

workspace_git() {
    command git -C "$FOUNDRY_WORKSPACE_DIR" "$@"
}

@test "bundle: the entrypoint clones the base bundle into the workspace" {
    set_required_env
    make_base_bundle
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(workspace_git rev-parse HEAD)" = "$(seed_sha main)" ]
    [ -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "bundle: origin is the credential-less clone URL" {
    set_required_env
    make_base_bundle
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(workspace_git remote get-url origin)" = "https://github.com/example/repo" ]
    [ "$(workspace_git config --get-all remote.origin.url)" = "https://github.com/example/repo" ]
}

@test "bundle: origin/HEAD points at the default branch, so origin/HEAD merges without a fetch" {
    set_required_env
    make_base_bundle
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(workspace_git symbolic-ref refs/remotes/origin/HEAD)" = "refs/remotes/origin/main" ]
    [ "$(workspace_git rev-parse origin/HEAD)" = "$(seed_sha main)" ]
}

@test "bundle: an existing run branch in the bundle is checked out" {
    set_required_env
    export BRANCH_NAME="feat/1-continue"
    make_base_bundle "feat/1-continue"
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(workspace_git symbolic-ref --short HEAD)" = "feat/1-continue" ]
    [ "$(workspace_git rev-parse HEAD)" = "$(seed_sha feat/1-continue)" ]
}

@test "bundle: a fresh run's branch is created from the default branch" {
    set_required_env
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(workspace_git symbolic-ref --short HEAD)" = "feat/1-fresh" ]
    [ "$(workspace_git rev-parse HEAD)" = "$(seed_sha main)" ]
}

@test "bundle: the entrypoint needs no GIT_PAT and claude never sees one" {
    set_required_env
    unset GIT_PAT
    make_base_bundle
    make_fake_claude_record_args_and_env_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_env")" -eq 2 ]
    [ "$(grep -c ' GIT_PAT=unset ' "$BATS_TEST_TMPDIR/claude_env")" -eq 2 ]
    # The only mention is the defensive unset.
    [ "$(grep -v '^[[:space:]]*#' "$ENTRYPOINT" | grep 'GIT_PAT')" = "unset GH_TOKEN GITLAB_TOKEN GIT_PAT" ]
}

@test "bundle: a missing base bundle fails bootstrap at stage=clone before claude" {
    set_required_env
    rm -f "$FOUNDRY_HANDOFF_DIR/in/base.bundle"
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "bundle: a corrupt base bundle fails bootstrap at stage=clone before claude" {
    set_required_env
    printf 'not a bundle\n' > "$FOUNDRY_HANDOFF_DIR/in/base.bundle"
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "entrypoint names /handoff only as the HANDOFF_DIR default" {
    [ "$(grep -v '^[[:space:]]*#' "$ENTRYPOINT" | grep -o '/handoff' | wc -l)" -eq 1 ]
    grep -qx 'readonly HANDOFF_DIR="${FOUNDRY_HANDOFF_DIR:-/handoff}"' "$ENTRYPOINT"
}

# ---------------------------------------------------------------------------
# Run bundle tests (ADR 0100, ADR 0101)
#
# When claude exits — or the container is stopped with SIGTERM — the entrypoint
# commits any uncommitted non-ignored changes and writes out/run.bundle holding
# only the run's commits: HEAD --not origin/<branch> origin/HEAD.  These tests
# run the real git against a real base bundle; claude is a stub that runs the
# commands in $BATS_TEST_TMPDIR/claude_actions in the workspace.
# ---------------------------------------------------------------------------

# make_fake_claude_actions <exit_code> — a claude stub that records its provider
# environment to claude_env, runs the bash script $BATS_TEST_TMPDIR/claude_actions
# (if any) in its cwd, then exits with <exit_code>.
make_fake_claude_actions() {
    local exit_code="${1:-0}"
    cat > "$FAKE_BIN_DIR/claude" <<FAKE
#!/bin/bash
printf 'GH_TOKEN=%s GITLAB_TOKEN=%s GIT_PAT=%s\n' "\${GH_TOKEN-unset}" "\${GITLAB_TOKEN-unset}" "\${GIT_PAT-unset}" >> "$BATS_TEST_TMPDIR/claude_env"
if [ -f "$BATS_TEST_TMPDIR/claude_actions" ]; then
    bash -e "$BATS_TEST_TMPDIR/claude_actions"
fi
printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
exit ${exit_code}
FAKE
    chmod +x "$FAKE_BIN_DIR/claude"
}

# claude_actions <script> — what the stub claude does in the workspace.
claude_actions() {
    printf '%s\n' "$1" > "$BATS_TEST_TMPDIR/claude_actions"
}

run_bundle() {
    printf '%s' "$FOUNDRY_HANDOFF_DIR/out/run.bundle"
}

# bundle_prerequisites — the SHAs the run bundle requires (its "-<sha>" header lines).
bundle_prerequisites() {
    sed -n '/^$/q;p' "$(run_bundle)" | sed -n 's/^-\([0-9a-f]*\).*/\1/p'
}

# bundle_run_commits <exclude>... — the subjects of the commits the bundle carries
# beyond <exclude>, fetched into the seed repository.
bundle_run_commits() {
    command git -C "$BATS_TEST_TMPDIR/seed" fetch --quiet "$(run_bundle)" "HEAD:refs/bundle-tip"
    command git -C "$BATS_TEST_TMPDIR/seed" log --format=%s refs/bundle-tip --not "$@"
}

prepare_run_bundle_test() {
    set_required_env
    unset GH_TOKEN GITLAB_TOKEN GIT_PAT
    /bin/mkdir -p "$FOUNDRY_HANDOFF_DIR/out"
}

@test "run bundle: a fresh run's commits are bundled as HEAD --not origin/HEAD" {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    make_fake_claude_actions 0
    claude_actions 'echo a > a.txt; git add a.txt; git commit -qm "first"; echo b > b.txt; git add b.txt; git commit -qm "second"'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$(run_bundle)" ]
    [ "$(bundle_prerequisites)" = "$(seed_sha main)" ]
    [ "$(bundle_run_commits main)" = "$(printf '%s\n' second first)" ]
    [[ "$output" == *"Run bundle: 2 commit(s)"* ]]
}

@test "run bundle: an existing branch's run bundles only the commits beyond origin/<branch>" {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-continue"
    make_base_bundle "feat/1-continue"
    make_fake_claude_actions 0
    claude_actions 'git commit -q --allow-empty -m "continued"'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(bundle_run_commits main feat/1-continue)" = "continued" ]
    bundle_prerequisites | grep -qx "$(seed_sha feat/1-continue)"
    [[ "$output" == *"Run bundle: 1 commit(s)"* ]]
}

@test "run bundle: a default-branch commit the run merged in is not part of the bundle" {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-continue"
    make_base_bundle "feat/1-continue"
    # The default branch moves on after the run branch forked, and the base
    # bundle carries both heads.
    local seed="$BATS_TEST_TMPDIR/seed"
    command git -C "$seed" -c user.name=t -c user.email=t@t commit --quiet --allow-empty -m "main moved"
    command git -C "$seed" bundle create "$FOUNDRY_HANDOFF_DIR/in/base.bundle" HEAD refs/heads/main refs/heads/feat/1-continue > /dev/null 2>&1
    make_fake_claude_actions 0
    claude_actions 'git merge -q --no-edit origin/HEAD; git commit -q --allow-empty -m "after merge"'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    # The merged-in default-branch head is a prerequisite, not bundled content.
    bundle_prerequisites | grep -qx "$(seed_sha main)"
    [ "$(bundle_run_commits main feat/1-continue | sed -n 1p)" = "after merge" ]
    [ "$(bundle_run_commits main feat/1-continue | wc -l)" -eq 2 ]
    [[ "$(bundle_run_commits main feat/1-continue | sed -n 2p)" == "Merge "* ]]
}

@test "run bundle: no run commits and a clean tree writes no bundle" {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    make_fake_claude_actions 0

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ ! -e "$(run_bundle)" ]
    [[ "$output" == *"Run bundle: none (no run commits)"* ]]
    [ -z "$(ls -A "$FOUNDRY_HANDOFF_DIR/out")" ]
}

@test "run bundle: the sweep commits tracked and untracked non-ignored changes and leaves ignored files out" {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    make_fake_claude_actions 0
    claude_actions 'printf "*.log\n" > .gitignore; echo one > tracked.txt; git add .gitignore tracked.txt; git commit -qm "work"
echo two >> tracked.txt; echo new > untracked.txt; echo noise > build.log'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(workspace_git log -1 --format=%s)" = "wip: uncommitted changes at run end" ]
    [ "$(workspace_git show --name-only --format= HEAD | sort)" = "$(printf '%s\n' tracked.txt untracked.txt)" ]
    [ -z "$(workspace_git status --porcelain)" ]
    [ -f "$FOUNDRY_WORKSPACE_DIR/build.log" ]
    [ "$(bundle_run_commits main)" = "$(printf '%s\n' "wip: uncommitted changes at run end" work)" ]
    [[ "$output" == *"Run bundle: 2 commit(s)"* ]]
}

@test "run bundle: the sweep alone produces a bundle when the agent never committed" {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    make_fake_claude_actions 0
    claude_actions 'echo new > untracked.txt'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(bundle_run_commits main)" = "wip: uncommitted changes at run end" ]
}

@test "run bundle: the sweep runs no repository hook" {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    make_fake_claude_actions 0
    claude_actions "mkdir -p .git/hooks; printf '#!/bin/sh\nexit 1\n' > .git/hooks/pre-commit; chmod +x .git/hooks/pre-commit; echo new > untracked.txt"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(workspace_git log -1 --format=%s)" = "wip: uncommitted changes at run end" ]
}

@test "run bundle: a clean tree gets no sweep commit" {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    make_fake_claude_actions 0
    claude_actions 'git commit -q --allow-empty -m "only"'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(workspace_git log -1 --format=%s)" = "only" ]
}

@test "run bundle: the bundle is written world-readable and atomically, leaving no temp file" {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    make_fake_claude_actions 0
    claude_actions 'git commit -q --allow-empty -m "only"'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(stat -c '%a' "$(run_bundle)")" = "644" ]
    [ "$(ls -A "$FOUNDRY_HANDOFF_DIR/out")" = "run.bundle" ]
}

@test "run bundle: a stale out/run.bundle is removed when the run has no commits" {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    make_fake_claude_actions 0
    claude_actions "echo planted > '$FOUNDRY_HANDOFF_DIR/out/run.bundle'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ ! -e "$(run_bundle)" ]
}

@test "run bundle: a failing claude is still swept and bundled and its exit status kept" {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    make_fake_claude_actions 3
    claude_actions 'echo new > untracked.txt'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 3 ]
    [ "$(bundle_run_commits main)" = "wip: uncommitted changes at run end" ]
}

@test "run bundle: the transient-error resume is bundled once, after the resume" {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    cat > "$FAKE_BIN_DIR/claude" <<FAKE
#!/bin/bash
echo call >> "$BATS_TEST_TMPDIR/claude_calls"
n="\$(wc -l < "$BATS_TEST_TMPDIR/claude_calls")"
git commit -q --allow-empty -m "call \$n"
if [ "\$n" -eq 1 ]; then
    printf '%s\n' '{"is_error":true,"api_error_status":503,"result":"API Error","type":"result"}'
    exit 1
fi
printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
exit 0
FAKE
    chmod +x "$FAKE_BIN_DIR/claude"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(bundle_run_commits main)" = "$(printf '%s\n' 'call 2' 'call 1')" ]
    [ "$(grep -c 'Run bundle:' <<< "$output")" -eq 1 ]
}

@test "run bundle: an unwritable out/ is a warning and the run keeps claude's status" {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    rm -rf "$FOUNDRY_HANDOFF_DIR/out"
    chmod 0555 "$FOUNDRY_HANDOFF_DIR"
    make_fake_claude_actions 0
    claude_actions 'git commit -q --allow-empty -m "only"'

    run bash "$ENTRYPOINT"
    chmod 0755 "$FOUNDRY_HANDOFF_DIR"

    [ "$status" -eq 0 ]
    [ ! -e "$(run_bundle)" ]
    [[ "$output" == *"WARNING: "*"run bundle"* ]]
}

@test "run bundle: a restricted run sweeps nothing and writes no bundle" {
    prepare_run_bundle_test
    export WORKER_CAPABILITY="restricted"
    export BRANCH_NAME="feat/1-leaked"
    make_base_bundle
    make_fake_claude_actions 0
    claude_actions 'echo new > untracked.txt; git commit -q --allow-empty -m "only"'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ ! -e "$(run_bundle)" ]
    [ "$(workspace_git log -1 --format=%s)" = "only" ]
    [ -n "$(workspace_git status --porcelain)" ]
}

@test "run bundle: claude runs with no provider token and no credential helper configured" {
    prepare_run_bundle_test
    export GH_TOKEN="ghp_leaked" GITLAB_TOKEN="glpat-leaked" GIT_PAT="ghp_leaked"
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    make_fake_provider_clis_record_calls
    make_fake_claude_actions 0

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/claude_env")" = "GH_TOKEN=unset GITLAB_TOKEN=unset GIT_PAT=unset" ]
    [ ! -f "$BATS_TEST_TMPDIR/provider_cli_calls" ]
    [ -z "$(workspace_git config --get-regexp '^credential' || true)" ]
    [ -z "$(command git config --global --get-regexp '^credential' || true)" ]
}

# wait_for_file <path> — polls up to ~10 s for <path> to exist.
wait_for_file() {
    local i
    for i in $(seq 1 100); do
        [ -e "$1" ] && return 0
        sleep 0.1
    done
    return 1
}

@test "run bundle: SIGTERM stops claude, then sweeps and bundles before exiting" {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    cat > "$FAKE_BIN_DIR/claude" <<FAKE
#!/bin/bash
git commit -q --allow-empty -m "before stop"
echo dirty > untracked.txt
trap 'kill "\$sleeper" 2>/dev/null; echo term > "$BATS_TEST_TMPDIR/claude_got_term"; exit 143' TERM
sleep 30 &
sleeper=\$!
touch "$BATS_TEST_TMPDIR/claude_started"
wait "\$sleeper"
FAKE
    chmod +x "$FAKE_BIN_DIR/claude"

    bash "$ENTRYPOINT" > "$BATS_TEST_TMPDIR/stdout" 2> "$BATS_TEST_TMPDIR/stderr" 3>&- &
    local pid=$!
    wait_for_file "$BATS_TEST_TMPDIR/claude_started"
    kill -TERM "$pid"
    local exit_status=0
    wait "$pid" || exit_status=$?

    [ "$exit_status" -eq 143 ]
    [ -f "$BATS_TEST_TMPDIR/claude_got_term" ]
    [ "$(bundle_run_commits main)" = "$(printf '%s\n' "wip: uncommitted changes at run end" "before stop")" ]
    grep -q "Run bundle: 2 commit(s)" "$BATS_TEST_TMPDIR/stderr"
}

# ---------------------------------------------------------------------------
# Checkpoint tests: while claude runs, a background loop rewrites out/run.bundle
# every FOUNDRY_CHECKPOINT_INTERVAL_SECONDS (1 s here) from a snapshot whose
# tip is refs/foundry/checkpoint, leaving the agent's HEAD, index and work tree
# alone.  The claude stubs wait for a checkpoint with wait_for_checkpoint.
# ---------------------------------------------------------------------------

# prepare_checkpoint_test [interval] — a fresh run with a branch whose checkpoint
# interval is [interval] seconds (default 1).  A test that inspects a checkpoint's
# content uses 2, so the stub's setup ends before the first checkpoint.
prepare_checkpoint_test() {
    prepare_run_bundle_test
    export BRANCH_NAME="feat/1-fresh"
    export FOUNDRY_CHECKPOINT_INTERVAL_SECONDS="${1:-1}"
    make_base_bundle
}

# make_fake_claude_checkpoint <body> — a claude stub running <body> in the
# workspace, which may call wait_for_checkpoint (polls ~10 s for out/run.bundle)
# and agent_state (HEAD, branch, staged entries, status and file contents).
make_fake_claude_checkpoint() {
    cat > "$FAKE_BIN_DIR/claude" <<FAKE
#!/bin/bash
set -e
echo "\$\$" > "$BATS_TEST_TMPDIR/claude_pid"
wait_for_checkpoint() {
    local i
    for i in \$(seq 1 100); do
        [ -e "$FOUNDRY_HANDOFF_DIR/out/run.bundle" ] && return 0
        sleep 0.1
    done
    return 1
}
agent_state() {
    git rev-parse HEAD
    git symbolic-ref HEAD
    git ls-files --stage
    git status --porcelain --untracked-files=all
    cat tracked.txt staged.txt untracked.txt 2>/dev/null || true
}
$1
printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
FAKE
    chmod +x "$FAKE_BIN_DIR/claude"
}

# checkpoint_bundle_commits <bundle> <exclude>... — the subjects of the commits
# <bundle> carries beyond <exclude> from its refs/foundry/checkpoint tip.
checkpoint_bundle_commits() {
    local bundle="$1"
    shift
    command git -C "$BATS_TEST_TMPDIR/seed" fetch --quiet "$bundle" "refs/foundry/checkpoint:refs/checkpoint-tip"
    command git -C "$BATS_TEST_TMPDIR/seed" log --format=%s refs/checkpoint-tip --not "$@"
}

@test "checkpoint: a dirty tree is checkpointed while claude runs and HEAD, index and work tree stay as they were" {
    prepare_checkpoint_test 2
    make_fake_claude_checkpoint "echo one > tracked.txt; git add tracked.txt; git commit -qm work
echo two >> tracked.txt; echo staged > staged.txt; git add staged.txt; echo new > untracked.txt
printf '*.log\n' > .git/info/exclude; echo noise > build.log
agent_state > '$BATS_TEST_TMPDIR/state_before'
wait_for_checkpoint
cp '$FOUNDRY_HANDOFF_DIR/out/run.bundle' '$BATS_TEST_TMPDIR/checkpoint.bundle'
agent_state > '$BATS_TEST_TMPDIR/state_after'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/state_after")" = "$(cat "$BATS_TEST_TMPDIR/state_before")" ]
    [ "$(command git bundle list-heads "$BATS_TEST_TMPDIR/checkpoint.bundle" | awk '{print $2}')" = "refs/foundry/checkpoint" ]
    [ "$(checkpoint_bundle_commits "$BATS_TEST_TMPDIR/checkpoint.bundle" main)" = "$(printf '%s\n' "wip: checkpoint of an unfinished run" work)" ]
    local seed="$BATS_TEST_TMPDIR/seed"
    [ "$(command git -C "$seed" show --name-only --format= refs/checkpoint-tip | sort)" = "$(printf '%s\n' staged.txt tracked.txt untracked.txt)" ]
    [ "$(command git -C "$seed" show refs/checkpoint-tip:tracked.txt)" = "$(printf '%s\n' one two)" ]
    [[ "$output" == *"Checkpoint: 2 commit(s)"* ]]
}

@test "checkpoint: a clean tree is checkpointed at HEAD with the run's commits only" {
    prepare_checkpoint_test 2
    make_fake_claude_checkpoint "git commit -q --allow-empty -m first; git commit -q --allow-empty -m second
wait_for_checkpoint
cp '$FOUNDRY_HANDOFF_DIR/out/run.bundle' '$BATS_TEST_TMPDIR/checkpoint.bundle'
git rev-parse HEAD > '$BATS_TEST_TMPDIR/head'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(checkpoint_bundle_commits "$BATS_TEST_TMPDIR/checkpoint.bundle" main)" = "$(printf '%s\n' second first)" ]
    [ "$(command git -C "$BATS_TEST_TMPDIR/seed" rev-parse refs/checkpoint-tip)" = "$(cat "$BATS_TEST_TMPDIR/head")" ]
}

@test "checkpoint: no run commits and a clean tree writes no checkpoint" {
    prepare_checkpoint_test
    make_fake_claude_checkpoint "sleep 3; ls -A '$FOUNDRY_HANDOFF_DIR/out' > '$BATS_TEST_TMPDIR/out_listing'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -z "$(cat "$BATS_TEST_TMPDIR/out_listing")" ]
    [[ "$output" == *"Checkpoint: skipped (no run commits)"* ]]
}

@test "checkpoint: a run without a branch writes no checkpoint" {
    prepare_run_bundle_test
    unset BRANCH_NAME
    export FOUNDRY_CHECKPOINT_INTERVAL_SECONDS=1
    make_base_bundle
    make_fake_claude_checkpoint "git commit -q --allow-empty -m work; echo new > untracked.txt; sleep 3"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -z "$(ls -A "$FOUNDRY_HANDOFF_DIR/out")" ]
    [[ "$output" != *"Checkpoint"* ]]
}

@test "checkpoint: an unchanged tree since the last checkpoint writes no new bundle" {
    prepare_checkpoint_test
    make_fake_claude_checkpoint "git commit -q --allow-empty -m work; echo new > untracked.txt
wait_for_checkpoint
sleep 3"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(grep -c 'Checkpoint: 2 commit(s)' <<< "$output")" -eq 1 ]
    [[ "$output" == *"Checkpoint: skipped (no change since the last checkpoint)"* ]]
}

@test "checkpoint: a rebase in progress skips the checkpoint and the previous bundle stays" {
    prepare_checkpoint_test
    make_fake_claude_checkpoint "echo mine > f.txt; git add f.txt; git commit -qm work
wait_for_checkpoint
cp '$FOUNDRY_HANDOFF_DIR/out/run.bundle' '$BATS_TEST_TMPDIR/first.bundle'
git switch -q -c side origin/HEAD; echo theirs > f.txt; git add f.txt; git commit -qm side; git switch -q feat/1-fresh
git rebase -q side > /dev/null 2>&1 || true
[ -d .git/rebase-merge ] || [ -d .git/rebase-apply ]
echo more > untracked.txt
sleep 3
cmp '$FOUNDRY_HANDOFF_DIR/out/run.bundle' '$BATS_TEST_TMPDIR/first.bundle' && touch '$BATS_TEST_TMPDIR/bundle_kept'
git rebase --abort"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/bundle_kept" ]
    [[ "$output" == *"Checkpoint: skipped (a rebase, merge or cherry-pick is in progress)"* ]]
}

@test "checkpoint: a failing checkpoint warns once per attempt, keeps the previous bundle and the run's status" {
    prepare_checkpoint_test
    make_fake_claude_checkpoint "git commit -q --allow-empty -m work
wait_for_checkpoint
cp '$FOUNDRY_HANDOFF_DIR/out/run.bundle' '$BATS_TEST_TMPDIR/first.bundle'
echo new > untracked.txt
chmod 0555 '$FOUNDRY_HANDOFF_DIR/out'
sleep 2.5
cmp '$FOUNDRY_HANDOFF_DIR/out/run.bundle' '$BATS_TEST_TMPDIR/first.bundle' && touch '$BATS_TEST_TMPDIR/bundle_kept'
chmod 0755 '$FOUNDRY_HANDOFF_DIR/out'
exit 3"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 3 ]
    [ -f "$BATS_TEST_TMPDIR/bundle_kept" ]
    local warnings attempts
    warnings="$(grep -c 'WARNING: checkpoint skipped: writing the checkpoint bundle failed' <<< "$output")"
    [ "$warnings" -ge 1 ]
    [ "$(grep -c 'WARNING' <<< "$output")" -eq "$warnings" ]
    [ "$(bundle_run_commits main)" = "$(printf '%s\n' "wip: uncommitted changes at run end" work)" ]
}

@test "checkpoint: the final bundle replaces the checkpoint and the branch has no checkpoint commit" {
    prepare_checkpoint_test 2
    make_fake_claude_checkpoint "git commit -q --allow-empty -m work; echo new > untracked.txt
wait_for_checkpoint"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(command git bundle list-heads "$(run_bundle)" | awk '{print $2}')" = "HEAD" ]
    [ "$(bundle_run_commits main)" = "$(printf '%s\n' "wip: uncommitted changes at run end" work)" ]
    [ "$(ls -A "$FOUNDRY_HANDOFF_DIR/out")" = "run.bundle" ]
    [[ "$output" == *"Checkpoint: 2 commit(s)"* ]]
    [[ "$output" == *"Run bundle: 2 commit(s)"* ]]
}

@test "checkpoint: a worker killed with SIGKILL after a checkpoint leaves the checkpoint as out/run.bundle" {
    prepare_checkpoint_test 2
    make_fake_claude_checkpoint "git commit -q --allow-empty -m work; echo new > untracked.txt
wait_for_checkpoint
touch '$BATS_TEST_TMPDIR/checkpoint_seen'
sleep 30"

    # setsid makes the entrypoint a process group leader, so one kill reaches it,
    # its checkpoint loop and its reader at once, as a container kill does.
    setsid bash "$ENTRYPOINT" > "$BATS_TEST_TMPDIR/stdout" 2> "$BATS_TEST_TMPDIR/stderr" 3>&- &
    local pid=$!
    wait_for_file "$BATS_TEST_TMPDIR/checkpoint_seen"
    kill -KILL -- "-$pid"
    kill -KILL "$(cat "$BATS_TEST_TMPDIR/claude_pid")"
    wait "$pid" || true

    [ "$(command git bundle list-heads "$(run_bundle)" | awk '{print $2}')" = "refs/foundry/checkpoint" ]
    [ "$(checkpoint_bundle_commits "$(run_bundle)" main)" = "$(printf '%s\n' "wip: checkpoint of an unfinished run" work)" ]
    ! grep -q "Run bundle:" "$BATS_TEST_TMPDIR/stderr"
}

@test "checkpoint: SIGTERM ends the checkpoint loop before the final bundle replaces the checkpoint" {
    prepare_checkpoint_test 2
    make_fake_claude_checkpoint "git commit -q --allow-empty -m work; echo new > untracked.txt
wait_for_checkpoint
trap 'exit 143' TERM
touch '$BATS_TEST_TMPDIR/checkpoint_seen'
sleep 30 &
wait"

    bash "$ENTRYPOINT" > "$BATS_TEST_TMPDIR/stdout" 2> "$BATS_TEST_TMPDIR/stderr" 3>&- &
    local pid=$!
    wait_for_file "$BATS_TEST_TMPDIR/checkpoint_seen"
    kill -TERM "$pid"
    local exit_status=0
    wait "$pid" || exit_status=$?

    [ "$exit_status" -eq 143 ]
    [ "$(command git bundle list-heads "$(run_bundle)" | awk '{print $2}')" = "HEAD" ]
    [ "$(bundle_run_commits main)" = "$(printf '%s\n' "wip: uncommitted changes at run end" work)" ]
    [ "$(ls -A "$FOUNDRY_HANDOFF_DIR/out")" = "run.bundle" ]
    [ -z "$(sed -n '/Run bundle:/,$p' "$BATS_TEST_TMPDIR/stderr" | grep 'Checkpoint')" ]
}

# ---------------------------------------------------------------------------
# Post-result idle stop (#945): once claude has written a result event and then
# nothing on stdout for CLAUDE_POST_RESULT_IDLE_SECONDS, the entrypoint stops it
# and exits with the status the last result reports.  The limit and the stop
# timeout are shortened through their FOUNDRY_* overrides.
# ---------------------------------------------------------------------------

# make_fake_dockerd_absent — a dockerd that never starts, so a run that keeps claude
# alive for seconds leaves no rootless daemon state behind (degraded mode).
make_fake_dockerd_absent() {
    printf '#!/bin/bash\nexit 1\n' > "$FAKE_BIN_DIR/dockerd-rootless.sh"
    chmod +x "$FAKE_BIN_DIR/dockerd-rootless.sh"
}

# make_fake_claude_script <body> — a claude stub running <body>, which may use
# the result_ok / result_error / init_line helpers to write stream lines.
make_fake_claude_script() {
    cat > "$FAKE_BIN_DIR/claude" <<FAKE
#!/bin/bash
result_ok() { printf '%s\n' '{"duration_api_ms":1,"is_error":false,"result":"Done","subtype":"success","type":"result"}'; }
result_error() { printf '%s\n' '{"duration_api_ms":1,"is_error":true,"result":"Failed","subtype":"error_during_execution","type":"result"}'; }
init_line() { printf '%s\n' '{"type":"system","subtype":"init"}'; }
echo "\$\$" > "$BATS_TEST_TMPDIR/claude_pid"
$1
FAKE
    chmod +x "$FAKE_BIN_DIR/claude"
}

prepare_idle_stop_test() {
    set_required_env
    make_fake_git
    make_fake_dockerd_absent
    export FOUNDRY_CLAUDE_POST_RESULT_IDLE_SECONDS=2
    export FOUNDRY_CLAUDE_STOP_TIMEOUT_SECONDS=2
}

@test "idle stop: claude exiting soon after its result keeps claude's own exit status" {
    prepare_idle_stop_test
    make_fake_claude_script 'result_ok; exit 3'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 3 ]
    [[ "$output" != *"claude idle"* ]]
}

@test "idle stop: a successful result followed by silence stops claude and exits 0" {
    prepare_idle_stop_test
    make_fake_claude_script "result_ok; trap 'echo term > \"$BATS_TEST_TMPDIR/claude_got_term\"; exit 143' TERM; sleep 60 & wait"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/claude_got_term" ]
}

@test "idle stop: an error result followed by silence exits 1" {
    prepare_idle_stop_test
    make_fake_claude_script 'result_error; sleep 60'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 1 ]
    [[ "$output" == *"claude idle"* ]]
}

@test "idle stop: claude ignoring TERM is killed after the stop timeout" {
    prepare_idle_stop_test
    make_fake_claude_script "result_ok; trap 'echo term >> \"$BATS_TEST_TMPDIR/claude_got_term\"' TERM; while true; do sleep 0.2; done"

    local started=$SECONDS
    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/claude_got_term" ]
    ! kill -0 "$(cat "$BATS_TEST_TMPDIR/claude_pid")" 2> /dev/null
    (( SECONDS - started < 20 ))
}

@test "idle stop: logs one line naming the limit and the idle time" {
    prepare_idle_stop_test
    make_fake_claude_script 'result_ok; sleep 60'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(grep -c 'claude idle' <<< "$output")" -eq 1 ]
    grep -Eq '^claude idle [0-9]+s after its result \(limit 2s\); stopping it$' <<< "$output"
}

@test "idle stop: a stream line after the result cancels the idle timer" {
    prepare_idle_stop_test
    make_fake_claude_script 'result_ok; sleep 1; printf "%s\n" "{\"type\":\"system\",\"subtype\":\"task_notification\"}"; sleep 4; exit 7'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 7 ]
    [[ "$output" != *"claude idle"* ]]
}

@test "idle stop: only the next result restarts the timer, and the last result sets the status" {
    prepare_idle_stop_test
    make_fake_claude_script 'result_ok; sleep 1; init_line; sleep 3; result_error; sleep 60'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 1 ]
    [ "$(grep -c 'claude idle' <<< "$output")" -eq 1 ]
}

@test "idle stop: the last of several results decides a successful exit" {
    prepare_idle_stop_test
    make_fake_claude_script 'result_error; init_line; result_ok; sleep 60'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$output" == *"claude idle"* ]]
}

@test "idle stop: a run that never writes a result is never stopped for idleness" {
    prepare_idle_stop_test
    make_fake_claude_script 'init_line; sleep 4; exit 5'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 5 ]
    [[ "$output" != *"claude idle"* ]]
}

@test "idle stop: a non-JSON line mentioning a result does not start the timer" {
    prepare_idle_stop_test
    make_fake_claude_script 'printf "%s\n" "not json \"type\":\"result\"" "{\"type\":\"result\""; sleep 4; exit 5'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 5 ]
    [[ "$output" != *"claude idle"* ]]
}

@test "idle stop: a JSON line that only quotes a result event does not start the timer" {
    prepare_idle_stop_test
    make_fake_claude_script 'printf "%s\n" "{\"type\":\"assistant\",\"text\":\"\\\"type\\\":\\\"result\\\"\"}"; sleep 4; exit 5'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 5 ]
    [[ "$output" != *"claude idle"* ]]
}

@test "idle stop: the stop also ends claude's background tasks before the run is finalized" {
    prepare_run_bundle_test
    export FOUNDRY_CLAUDE_POST_RESULT_IDLE_SECONDS=2
    make_fake_dockerd_absent
    export FOUNDRY_CLAUDE_STOP_TIMEOUT_SECONDS=2
    export BRANCH_NAME="feat/1-fresh"
    make_base_bundle
    make_fake_claude_script "git commit -q --allow-empty -m 'agent work'
bash -c 'trap \"\" TERM; echo \$\$ > \"$BATS_TEST_TMPDIR/bg_pid\"; while true; do sleep 0.2; done' > /dev/null 2>&1 &
result_ok
sleep 60"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/bg_pid" ]
    ! kill -0 "$(cat "$BATS_TEST_TMPDIR/bg_pid")" 2> /dev/null
    [ "$(bundle_run_commits main)" = "agent work" ]
}

@test "idle stop: the transient-error resume gets its own idle stop" {
    prepare_idle_stop_test
    cat > "$FAKE_BIN_DIR/claude" <<FAKE
#!/bin/bash
echo call >> "$BATS_TEST_TMPDIR/claude_calls"
if [ "\$(wc -l < "$BATS_TEST_TMPDIR/claude_calls")" -eq 1 ]; then
    printf '%s\n' '{"is_error":true,"api_error_status":503,"result":"API Error","type":"result"}'
    exit 1
fi
printf '%s\n' '{"duration_api_ms":1,"is_error":false,"result":"Done","type":"result"}'
sleep 60
FAKE
    chmod +x "$FAKE_BIN_DIR/claude"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_calls")" -eq 2 ]
    [ "$(grep -c 'claude idle' <<< "$output")" -eq 1 ]
}

@test "idle stop: SIGTERM during the idle wait takes the stop path and exits 143" {
    set_required_env
    make_fake_git
    export FOUNDRY_CLAUDE_POST_RESULT_IDLE_SECONDS=60
    make_fake_dockerd_absent
    make_fake_claude_script "result_ok; touch \"$BATS_TEST_TMPDIR/claude_started\"; trap 'exit 143' TERM; sleep 60 & wait"

    bash "$ENTRYPOINT" > "$BATS_TEST_TMPDIR/stdout" 2> "$BATS_TEST_TMPDIR/stderr" 3>&- &
    local pid=$!
    wait_for_file "$BATS_TEST_TMPDIR/claude_started"
    kill -TERM "$pid"
    local exit_status=0
    wait "$pid" || exit_status=$?

    [ "$exit_status" -eq 143 ]
    grep -q "SIGTERM received" "$BATS_TEST_TMPDIR/stderr"
    ! grep -q "claude idle" "$BATS_TEST_TMPDIR/stderr"
}

# ---------------------------------------------------------------------------
# Signal marker (#963): when claude dies from a signal, and the idle stop did not
# end it, the entrypoint writes one FOUNDRY_CLAUDE_SIGNALED line to stderr with
# the container's cgroup pid and memory counters.  The CI runner's cgroup is not
# under the test's control, so the tests check the format, not the values.
# ---------------------------------------------------------------------------

# A counter value: a number, the literal max (no limit), or ? (unreadable).
SIGNAL_MARKER_VALUE='([0-9]+|max|\?)'

# run_entrypoint_split — runs the entrypoint with stdout and stderr in separate
# files, setting ENTRYPOINT_STATUS.
run_entrypoint_split() {
    ENTRYPOINT_STATUS=0
    bash "$ENTRYPOINT" > "$BATS_TEST_TMPDIR/stdout" 2> "$BATS_TEST_TMPDIR/stderr" 3>&- || ENTRYPOINT_STATUS=$?
}

@test "signal marker: claude aborted by SIGABRT writes one marker with every counter to stderr and keeps status 134" {
    prepare_idle_stop_test
    make_fake_claude_script 'kill -ABRT $$'

    run_entrypoint_split

    [ "$ENTRYPOINT_STATUS" -eq 134 ]
    [ "$(grep -c '^FOUNDRY_CLAUDE_SIGNALED ' "$BATS_TEST_TMPDIR/stderr")" -eq 1 ]
    local v="$SIGNAL_MARKER_VALUE"
    grep -Eq "^FOUNDRY_CLAUDE_SIGNALED signal=6 status=134 pids_current=$v pids_peak=$v pids_max=$v pids_refused=$v mem_current=$v mem_peak=$v mem_max=$v oom_kill=$v\$" \
        "$BATS_TEST_TMPDIR/stderr"
    ! grep -q FOUNDRY_CLAUDE_SIGNALED "$BATS_TEST_TMPDIR/stdout"
}

@test "signal marker: claude exiting 1 with its own error writes no marker" {
    prepare_idle_stop_test
    make_fake_claude_script 'result_error; exit 1'

    run_entrypoint_split

    [ "$ENTRYPOINT_STATUS" -eq 1 ]
    ! grep -q FOUNDRY_CLAUDE_SIGNALED "$BATS_TEST_TMPDIR/stderr"
}

@test "signal marker: claude ended by the idle stop writes no marker" {
    prepare_idle_stop_test
    make_fake_claude_script 'result_ok; sleep 60'

    run_entrypoint_split

    [ "$ENTRYPOINT_STATUS" -eq 0 ]
    grep -q "claude idle" "$BATS_TEST_TMPDIR/stderr"
    ! grep -q FOUNDRY_CLAUDE_SIGNALED "$BATS_TEST_TMPDIR/stderr"
}

@test "signal marker: the transient-error resume writes its own marker" {
    prepare_idle_stop_test
    cat > "$FAKE_BIN_DIR/claude" <<FAKE
#!/bin/bash
echo call >> "$BATS_TEST_TMPDIR/claude_calls"
if [ "\$(wc -l < "$BATS_TEST_TMPDIR/claude_calls")" -eq 1 ]; then
    printf '%s\n' '{"is_error":true,"api_error_status":503,"result":"API Error","type":"result"}'
    exit 1
fi
kill -ABRT \$\$
FAKE
    chmod +x "$FAKE_BIN_DIR/claude"

    run_entrypoint_split

    [ "$ENTRYPOINT_STATUS" -eq 134 ]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_calls")" -eq 2 ]
    [ "$(grep -c '^FOUNDRY_CLAUDE_SIGNALED signal=6 status=134 ' "$BATS_TEST_TMPDIR/stderr")" -eq 1 ]
}

# ---------------------------------------------------------------------------
# shadow_from_path
# ---------------------------------------------------------------------------

# Writes an executable script named $2 into directory $1.
make_executable() {
    /bin/mkdir -p "$1"
    printf '#!/bin/sh\nexit 0\n' > "$1/$2"
    chmod +x "$1/$2"
}

@test "shadow_from_path: the named script is hidden while a sibling tool still resolves" {
    local dir="$BATS_TEST_TMPDIR/host-bin"
    make_executable "$dir" dockerd-rootless.sh
    make_executable "$dir" sibling-tool

    local shadowed
    shadowed="$(PATH="$dir:$PATH" shadow_from_path dockerd-rootless.sh)"

    run env PATH="$shadowed" bash -c 'command -v dockerd-rootless.sh'
    [ "$status" -ne 0 ]
    [ -z "$output" ]
    run env PATH="$shadowed" bash -c 'command -v sibling-tool'
    [ "$status" -eq 0 ]
    [ "$(readlink -f "$output")" = "$(readlink -f "$dir/sibling-tool")" ]
}

@test "shadow_from_path: copies in two PATH directories, one a symlink to the other, are both hidden" {
    local dir="$BATS_TEST_TMPDIR/usr-bin"
    make_executable "$dir" dockerd-rootless.sh
    make_executable "$dir" sibling-tool
    ln -s "$dir" "$BATS_TEST_TMPDIR/bin-link"

    local shadowed
    shadowed="$(PATH="$dir:$BATS_TEST_TMPDIR/bin-link:$PATH" shadow_from_path dockerd-rootless.sh)"

    run env PATH="$shadowed" bash -c 'type -a -p dockerd-rootless.sh'
    [ -z "$output" ]
    run env PATH="$shadowed" bash -c 'command -v sibling-tool'
    [ "$status" -eq 0 ]
}

@test "shadow_from_path: a shadowed directory keeps its dotfiles" {
    local dir="$BATS_TEST_TMPDIR/host-bin"
    make_executable "$dir" dockerd-rootless.sh
    make_executable "$dir" .hidden-tool

    local shadowed
    shadowed="$(PATH="$dir:$PATH" shadow_from_path dockerd-rootless.sh)"

    local shadow_dir="${shadowed%%:*}"
    [ "$shadow_dir" != "$dir" ]
    [ -L "$shadow_dir/.hidden-tool" ]
    [ ! -e "$shadow_dir/dockerd-rootless.sh" ]
}

@test "shadow_from_path: directories without the name, empty entries and missing directories are kept in order" {
    local with="$BATS_TEST_TMPDIR/with"
    local without="$BATS_TEST_TMPDIR/without"
    make_executable "$with" dockerd-rootless.sh
    make_executable "$without" other-tool
    local missing="$BATS_TEST_TMPDIR/missing"

    local shadowed
    shadowed="$(PATH="$without::$missing:$with:$without:$PATH" shadow_from_path dockerd-rootless.sh)"

    local entries
    IFS=: read -r -a entries <<< "$shadowed"
    [ "${entries[0]}" = "$without" ]
    [ -z "${entries[1]}" ]
    [ "${entries[2]}" = "$missing" ]
    [ "${entries[3]}" != "$with" ]
    [ ! -e "${entries[3]}/dockerd-rootless.sh" ]
    [ "${entries[4]}" = "$without" ]
}

# ---------------------------------------------------------------------------
# Toolchain report (ADR 0109, #991)
# ---------------------------------------------------------------------------

# make_fake_toolchain <stdout line> <exit code>
# Writes a fake toolchain script that prints <stdout line> and exits with <exit code>.
make_fake_toolchain() {
    cat > "$BATS_TEST_TMPDIR/toolchain.sh" <<FAKE
#!/bin/bash
printf '%s\n' '$1'
exit $2
FAKE
    chmod +x "$BATS_TEST_TMPDIR/toolchain.sh"
}

@test "toolchain: the entrypoint writes the script's FOUNDRY_TOOLCHAIN line to stderr" {
    set_required_env
    make_fake_git
    make_fake_claude

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$stderr" == *$'\nFOUNDRY_TOOLCHAIN [{"name":"node","version":"22.22.3"}]\n'* ]]
    [[ "$output" != *"FOUNDRY_TOOLCHAIN"* ]]
}

@test "toolchain: the line is written once, before rootless dockerd starts" {
    set_required_env
    export FOUNDRY_NESTED_DOCKER=1
    make_fake_git
    make_fake_claude
    make_fake_docker_unhealthy
    make_fake_dockerd_record_start

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(grep -c '^FOUNDRY_TOOLCHAIN ' <<< "$stderr")" -eq 1 ]
    local toolchain_line dockerd_line
    toolchain_line="$(grep -n '^FOUNDRY_TOOLCHAIN ' <<< "$stderr" | cut -d: -f1)"
    dockerd_line="$(grep -n 'Starting rootless dockerd' <<< "$stderr" | head -n 1 | cut -d: -f1)"
    [ -n "$dockerd_line" ]
    [ "$toolchain_line" -lt "$dockerd_line" ]
}

@test "toolchain: a restricted run writes the line too" {
    set_required_env
    export WORKER_CAPABILITY="restricted"
    make_fake_git
    make_fake_claude

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$stderr" == *'FOUNDRY_TOOLCHAIN [{"name":"node","version":"22.22.3"}]'* ]]
}

@test "toolchain: a failing script is ignored and claude still runs" {
    set_required_env
    make_fake_git
    make_fake_claude
    make_fake_toolchain 'partial' 3

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/claude_called" ]
    [[ "$stderr" == *"Toolchain: not reported ($FOUNDRY_TOOLCHAIN_SCRIPT failed)"* ]]
    [[ "$stderr" != *"FOUNDRY_BOOTSTRAP_FAILED"* ]]
}

@test "toolchain: a missing script is ignored and claude still runs" {
    set_required_env
    make_fake_git
    make_fake_claude
    export FOUNDRY_TOOLCHAIN_SCRIPT="$BATS_TEST_TMPDIR/absent-toolchain.sh"

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/claude_called" ]
    [[ "$stderr" == *"Toolchain: not reported ($FOUNDRY_TOOLCHAIN_SCRIPT is missing)"* ]]
}

@test "package sources: a missing helper script stops the worker before claude runs" {
    set_required_env
    make_fake_git
    make_fake_claude
    export FOUNDRY_PACKAGE_SOURCES_SCRIPT="$BATS_TEST_TMPDIR/absent-package-sources.sh"

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 1 ]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
    [[ "$stderr" == *"ERROR: $FOUNDRY_PACKAGE_SOURCES_SCRIPT is missing"* ]]
}

# ---------------------------------------------------------------------------
# Package sources (ADR 0112): a FOUNDRY_NUGET_CONFIG Foundry passes is decoded to
# ~/.foundry/nuget.config and RestoreConfigFile points every restore at it, the C#
# LSP pre-restore included.  An unreadable value never fails the bootstrap.
# ---------------------------------------------------------------------------

# Fake claude that records whether it saw RestoreConfigFile and FOUNDRY_NUGET_CONFIG.
make_fake_claude_record_package_source_env() {
    local env_file="$BATS_TEST_TMPDIR/claude_env"
    local order_file="$BATS_TEST_TMPDIR/order"
    cat > "$FAKE_BIN_DIR/claude" <<EOF
#!/bin/bash
printf 'RestoreConfigFile=%s\n' "\${RestoreConfigFile-unset}" >> "${env_file}"
printf 'FOUNDRY_NUGET_CONFIG=%s\n' "\${FOUNDRY_NUGET_CONFIG-unset}" >> "${env_file}"
echo claude >> "${order_file}"
echo "claude-invoked" > "$BATS_TEST_TMPDIR/claude_called"
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/claude"
}

# Fake dotnet that records the RestoreConfigFile each restore ran with, and the
# content of that file at the time.
make_fake_dotnet_record_restore_config() {
    local order_file="$BATS_TEST_TMPDIR/order"
    local content_file="$BATS_TEST_TMPDIR/restore_config_content"
    cat > "$FAKE_BIN_DIR/dotnet" <<EOF
#!/bin/bash
printf 'dotnet RestoreConfigFile=%s\n' "\${RestoreConfigFile-unset}" >> "${order_file}"
if [[ -n "\${RestoreConfigFile:-}" && -f "\${RestoreConfigFile}" ]]; then
    cat "\${RestoreConfigFile}" > "${content_file}"
fi
exit 0
EOF
    chmod +x "$FAKE_BIN_DIR/dotnet"
}

@test "package sources: without FOUNDRY_NUGET_CONFIG no config is written and RestoreConfigFile stays unset" {
    set_required_env
    unset FOUNDRY_NUGET_CONFIG RestoreConfigFile
    make_fake_git
    make_fake_claude_record_package_source_env

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ ! -e "$HOME/.foundry/nuget.config" ]
    grep -qx 'RestoreConfigFile=unset' "$BATS_TEST_TMPDIR/claude_env"
    [[ "$stderr" != *"Package sources:"* ]]
}

@test "package sources: a valid FOUNDRY_NUGET_CONFIG is written 0600 and RestoreConfigFile points the LSP restore and claude at it" {
    set_required_env
    make_fake_git
    make_fake_csharp_ls
    make_fake_dotnet_record_restore_config
    make_fake_claude_record_package_source_env
    make_fixture_tree "$FOUNDRY_WORKSPACE_DIR" App.sln
    local config='<configuration><packageSources><add key="group" value="http://host.docker.internal:5287/package-sources/x/index.json" /></packageSources></configuration>'
    FOUNDRY_NUGET_CONFIG="$(printf '%s' "$config" | base64 -w 0)"
    export FOUNDRY_NUGET_CONFIG

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local file="$HOME/.foundry/nuget.config"
    [ "$(cat "$file")" = "$config" ]
    [ -n "$(find "$file" -perm 0600)" ]
    [ "$(cat "$BATS_TEST_TMPDIR/restore_config_content")" = "$config" ]
    [ "$(cat "$BATS_TEST_TMPDIR/order")" = "$(printf '%s\n' "dotnet RestoreConfigFile=$file" claude)" ]
    grep -qx "RestoreConfigFile=$file" "$BATS_TEST_TMPDIR/claude_env"
    grep -qx 'FOUNDRY_NUGET_CONFIG=unset' "$BATS_TEST_TMPDIR/claude_env"
}

@test "package sources: an undecodable FOUNDRY_NUGET_CONFIG warns and the run continues without the redirect" {
    set_required_env
    unset RestoreConfigFile
    make_fake_git
    make_fake_claude_record_package_source_env
    export FOUNDRY_NUGET_CONFIG='not base64 !!!'

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/claude_called" ]
    [[ "$stderr" == *"Package sources: FOUNDRY_NUGET_CONFIG unreadable"* ]]
    [[ "$stderr" != *"FOUNDRY_BOOTSTRAP_FAILED"* ]]
    [ ! -e "$HOME/.foundry/nuget.config" ]
    grep -qx 'RestoreConfigFile=unset' "$BATS_TEST_TMPDIR/claude_env"
    grep -qx 'FOUNDRY_NUGET_CONFIG=unset' "$BATS_TEST_TMPDIR/claude_env"
}

# ---------------------------------------------------------------------------
# Package proxy check: with FOUNDRY_PACKAGE_PROXY_URL set, the entrypoint requests
# the proxy once before the C# LSP pre-restore and claude.  Any HTTP response is
# reachable; none fails the bootstrap at stage=package-sources.
# ---------------------------------------------------------------------------

# Starts an HTTP listener on 127.0.0.1 that answers every request 404, records
# "proxy" in the order file and each request's headers in proxy_requests, and
# prints its port once it is listening.
start_package_proxy_listener() {
    local port_file="$BATS_TEST_TMPDIR/proxy_port"
    node -e '
        const fs = require("fs");
        const [orderFile, requestsFile, portFile] = process.argv.slice(1);
        const server = require("http").createServer((req, res) => {
            fs.appendFileSync(orderFile, "proxy\n");
            fs.appendFileSync(requestsFile, JSON.stringify({ url: req.url, headers: req.headers }) + "\n");
            res.writeHead(404);
            res.end();
        });
        server.listen(0, "127.0.0.1", () => fs.writeFileSync(portFile, String(server.address().port)));
    ' "$BATS_TEST_TMPDIR/order" "$BATS_TEST_TMPDIR/proxy_requests" "$port_file" > /dev/null 2>&1 3>&- &
    local _
    for _ in $(seq 1 100); do
        [ -s "$port_file" ] && break
        sleep 0.05
    done
    cat "$port_file"
}

@test "package proxy: without FOUNDRY_PACKAGE_PROXY_URL no request is made" {
    set_required_env
    unset FOUNDRY_PACKAGE_PROXY_URL
    make_fake_git
    make_fake_claude_record_package_source_env
    cat > "$FAKE_BIN_DIR/curl" <<EOF
#!/bin/bash
echo curl >> "$BATS_TEST_TMPDIR/curl_called"
exit 7
EOF
    chmod +x "$FAKE_BIN_DIR/curl"

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ ! -e "$BATS_TEST_TMPDIR/curl_called" ]
    [[ "$stderr" != *"stage=package-sources"* ]]
}

@test "package proxy: a listener that answers 404 is reachable and is asked once before the LSP restore and claude, with no credential" {
    set_required_env
    make_fake_git
    make_fake_csharp_ls
    make_fake_dotnet_record_restore_config
    make_fake_claude_record_package_source_env
    make_fixture_tree "$FOUNDRY_WORKSPACE_DIR" App.sln
    local port
    port="$(start_package_proxy_listener)"
    export FOUNDRY_PACKAGE_PROXY_URL="http://127.0.0.1:$port/package-sources/"
    FOUNDRY_NUGET_CONFIG="$(printf '%s' '<configuration><packageSourceCredentials><group><add key="ClearTextPassword" value="run-source-token" /></group></packageSourceCredentials></configuration>' | base64 -w 0)"
    export FOUNDRY_NUGET_CONFIG

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ -f "$BATS_TEST_TMPDIR/claude_called" ]
    [[ "$stderr" != *"FOUNDRY_BOOTSTRAP_FAILED"* ]]
    [ "$(head -n 1 "$BATS_TEST_TMPDIR/order")" = "proxy" ]
    [ "$(grep -c '^proxy$' "$BATS_TEST_TMPDIR/order")" -eq 1 ]
    grep -q '"url":"/package-sources/"' "$BATS_TEST_TMPDIR/proxy_requests"
    run ! grep -qi 'authorization' "$BATS_TEST_TMPDIR/proxy_requests"
    run ! grep -q 'run-source-token' "$BATS_TEST_TMPDIR/proxy_requests"
}

@test "package proxy: an undecodable FOUNDRY_NUGET_CONFIG still checks the proxy" {
    set_required_env
    make_fake_git
    make_fake_claude_record_package_source_env
    local port
    port="$(start_package_proxy_listener)"
    export FOUNDRY_PACKAGE_PROXY_URL="http://127.0.0.1:$port/package-sources/"
    export FOUNDRY_NUGET_CONFIG='not base64 !!!'

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$stderr" == *"Package sources: FOUNDRY_NUGET_CONFIG unreadable"* ]]
    [ "$(grep -c '^proxy$' "$BATS_TEST_TMPDIR/order")" -eq 1 ]
}

@test "package proxy: a closed port fails the bootstrap at stage package-sources naming the host and port, and claude never starts" {
    set_required_env
    make_fake_git
    make_fake_claude_record_package_source_env
    export FOUNDRY_PACKAGE_PROXY_URL="http://127.0.0.1:1/package-sources/"

    run --separate-stderr bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [ ! -e "$BATS_TEST_TMPDIR/claude_called" ]
    local sentinel
    sentinel="$(grep '^FOUNDRY_BOOTSTRAP_FAILED ' <<< "$stderr")"
    [ "$(wc -l <<< "$sentinel")" -eq 1 ]
    [[ "$sentinel" == "FOUNDRY_BOOTSTRAP_FAILED stage=package-sources detail="*"127.0.0.1:1 "* ]]
}

# ---------------------------------------------------------------------------
# Review checkout tests (ADR 0114)
#
# A review run (REVIEW_COMMIT, restricted only) checks the reviewed commit out
# detached from the base bundle's refs/foundry/review and lets claude read the
# review packet in /handoff/in/review, and nothing else on the Hand-off volume.
# ---------------------------------------------------------------------------

# make_review_bundle — writes the base bundle the Publisher writes for a review:
# HEAD and "main", plus refs/foundry/review at a commit on a side branch the bundle
# does not carry.  Exports REVIEW_COMMIT.
make_review_bundle() {
    local seed="$BATS_TEST_TMPDIR/seed"
    command git init --quiet -b main "$seed"
    command git -C "$seed" -c user.name=t -c user.email=t@t commit --quiet --allow-empty -m base
    command git -C "$seed" switch --quiet -c feat/2-reviewed
    command git -C "$seed" -c user.name=t -c user.email=t@t commit --quiet --allow-empty -m reviewed
    command git -C "$seed" switch --quiet main
    command git -C "$seed" update-ref refs/foundry/review feat/2-reviewed
    command git -C "$seed" bundle create "$FOUNDRY_HANDOFF_DIR/in/base.bundle" HEAD refs/heads/main refs/foundry/review > /dev/null 2>&1
    REVIEW_COMMIT="$(seed_sha feat/2-reviewed)"
    export REVIEW_COMMIT
}

prepare_review_test() {
    set_required_env
    export WORKER_CAPABILITY="restricted"
    /bin/mkdir -p "$FOUNDRY_HANDOFF_DIR/out" "$FOUNDRY_HANDOFF_DIR/in/review"
}

@test "review: a restricted run checks the reviewed commit out detached" {
    prepare_review_test
    make_review_bundle
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(workspace_git rev-parse HEAD)" = "$REVIEW_COMMIT" ]
    ! workspace_git symbolic-ref --quiet HEAD
    [ -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "review: the checkout runs git checkout --detach on the reviewed commit after the clone" {
    prepare_review_test
    export REVIEW_COMMIT="0123456789abcdef0123456789abcdef01234567"
    make_fake_git_record_args
    make_fake_claude_record_args

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    local clone_line checkout_line
    clone_line="$(grep -n '^clone ' "$BATS_TEST_TMPDIR/git_args" | cut -d: -f1)"
    checkout_line="$(grep -nx "checkout --quiet --detach $REVIEW_COMMIT" "$BATS_TEST_TMPDIR/git_args" | cut -d: -f1)"
    [ -n "$checkout_line" ]
    [ "$checkout_line" -gt "$clone_line" ]
    ! grep -q '^switch ' "$BATS_TEST_TMPDIR/git_args"
}

@test "review: both claude invocations get --add-dir on the review packet only" {
    prepare_review_test
    export REVIEW_COMMIT="0123456789abcdef0123456789abcdef01234567"
    make_fake_git
    make_fake_claude_record_args_and_env_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_args")" -eq 2 ]
    [[ "$(sed -n 1p "$BATS_TEST_TMPDIR/claude_args")" == *"--add-dir $FOUNDRY_HANDOFF_DIR/in/review"* ]]
    [[ "$(sed -n 2p "$BATS_TEST_TMPDIR/claude_args")" == *"--add-dir $FOUNDRY_HANDOFF_DIR/in/review"* ]]
    [ "$(grep -o -- '--add-dir [^ ]*' "$BATS_TEST_TMPDIR/claude_args" | sort -u)" = "--add-dir $FOUNDRY_HANDOFF_DIR/in/review" ]
}

@test "review: a review run reaches claude with no branch and writes no run bundle" {
    prepare_review_test
    export BRANCH_NAME="feat/2-leaked"
    make_review_bundle
    make_fake_claude_record_args_and_env_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(sort -u "$BATS_TEST_TMPDIR/claude_env")" = "GH_TOKEN=unset GITLAB_TOKEN=unset GIT_PAT=unset BRANCH_NAME=unset" ]
    [ ! -e "$(run_bundle)" ]
}

@test "review: a run without REVIEW_COMMIT passes no --add-dir and checks out no commit" {
    prepare_review_test
    make_fake_git_record_args
    make_fake_claude_record_args

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    ! grep -q -- '--add-dir' "$BATS_TEST_TMPDIR/claude_args"
    ! grep -q '^checkout ' "$BATS_TEST_TMPDIR/git_args"
}

# ---------------------------------------------------------------------------
# A restricted run reads the issue images Foundry downloaded to in/images
# through a scoped --add-dir, and nothing else on the Hand-off volume.
# ---------------------------------------------------------------------------

@test "images: a restricted run with in/images gets --add-dir on it in both claude invocations" {
    set_required_env
    export WORKER_CAPABILITY="restricted"
    mkdir -p "$FOUNDRY_HANDOFF_DIR/in/images"
    make_fake_git
    make_fake_claude_record_args_and_env_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_args")" -eq 2 ]
    [ "$(sed -n 1p "$BATS_TEST_TMPDIR/claude_args" | grep -o -- "--add-dir $FOUNDRY_HANDOFF_DIR/in/images" | wc -l)" -eq 1 ]
    [ "$(sed -n 2p "$BATS_TEST_TMPDIR/claude_args" | grep -o -- "--add-dir $FOUNDRY_HANDOFF_DIR/in/images" | wc -l)" -eq 1 ]
}

@test "images: the images directory is the only --add-dir, so in/base.bundle stays unreadable" {
    set_required_env
    export WORKER_CAPABILITY="restricted"
    mkdir -p "$FOUNDRY_HANDOFF_DIR/in/images"
    [ -e "$FOUNDRY_HANDOFF_DIR/in/base.bundle" ]
    make_fake_git
    make_fake_claude_record_args

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(grep -o -- '--add-dir [^ ]*' "$BATS_TEST_TMPDIR/claude_args" | sort -u)" = "--add-dir $FOUNDRY_HANDOFF_DIR/in/images" ]
}

@test "images: a restricted run without in/images passes no --add-dir" {
    set_required_env
    export WORKER_CAPABILITY="restricted"
    make_fake_git
    make_fake_claude_record_args

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    ! grep -q -- '--add-dir' "$BATS_TEST_TMPDIR/claude_args"
}

@test "images: a full run passes no --add-dir even with in/images" {
    set_required_env
    export WORKER_CAPABILITY="full"
    mkdir -p "$FOUNDRY_HANDOFF_DIR/in/images"
    make_fake_git
    make_fake_claude_record_args

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    ! grep -q -- '--add-dir' "$BATS_TEST_TMPDIR/claude_args"
}

@test "review: REVIEW_COMMIT on a full run fails bootstrap at stage=role before cloning" {
    set_required_env
    export WORKER_CAPABILITY="full"
    export REVIEW_COMMIT="0123456789abcdef0123456789abcdef01234567"
    make_fake_git_record_args
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=role detail=REVIEW_COMMIT is a read-only input and needs WORKER_CAPABILITY=restricted"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "review: a REVIEW_COMMIT that is not a 40-hex SHA fails bootstrap at stage=role before cloning" {
    prepare_review_test
    export REVIEW_COMMIT="HEAD~1"
    make_fake_git_record_args
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=role detail=REVIEW_COMMIT is not a 40-hex commit SHA"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "review: a reviewed commit missing from the bundle fails bootstrap at stage=review" {
    prepare_review_test
    make_base_bundle
    export REVIEW_COMMIT="0123456789abcdef0123456789abcdef01234567"
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=review"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

# ---------------------------------------------------------------------------
# No-subject run tests (RUN_SUBJECT=none, e.g. the retrospective)
#
# A run with no issue needs no CLONE_URL, ISSUE_NUMBER or base bundle.  It reads
# its input from /handoff/in/audit, and nothing else on the Hand-off volume, and
# gets a read-only checkout of SOURCE_COMMIT when the Publisher left a source
# bundle, else an empty workspace.
# ---------------------------------------------------------------------------

prepare_no_subject_test() {
    set_required_env
    unset CLONE_URL ISSUE_NUMBER
    export RUN_SUBJECT="none"
    export WORKER_CAPABILITY="restricted"
    rm -f "$FOUNDRY_HANDOFF_DIR/in/base.bundle"
    /bin/mkdir -p "$FOUNDRY_HANDOFF_DIR/in/audit"
    printf '{}\n' > "$FOUNDRY_HANDOFF_DIR/in/audit/packet.json"
}

# make_source_bundle — writes in/source.bundle the way the Publisher's audit mode
# does: one commit holding src/App.cs, as refs/foundry/source.  Exports SOURCE_COMMIT.
make_source_bundle() {
    local seed="$BATS_TEST_TMPDIR/seed"
    command git init --quiet -b main "$seed"
    /bin/mkdir -p "$seed/src"
    printf 'class App {}\n' > "$seed/src/App.cs"
    command git -C "$seed" add src/App.cs
    command git -C "$seed" -c user.name=t -c user.email=t@t commit --quiet -m source
    command git -C "$seed" update-ref refs/foundry/source HEAD
    command git -C "$seed" bundle create "$FOUNDRY_HANDOFF_DIR/in/source.bundle" refs/foundry/source > /dev/null 2>&1
    SOURCE_COMMIT="$(seed_sha HEAD)"
    export SOURCE_COMMIT
}

# make_fake_claude_record_cwd — a fake claude that records its working directory.
make_fake_claude_record_cwd() {
    cat > "$FAKE_BIN_DIR/claude" <<FAKE
#!/bin/bash
pwd > "$BATS_TEST_TMPDIR/claude_cwd"
printf '%s\n' '{"is_error":false,"result":"Completed","subtype":"success","type":"result"}'
exit 0
FAKE
    chmod +x "$FAKE_BIN_DIR/claude"
}

@test "no subject: a run without CLONE_URL, ISSUE_NUMBER or a base bundle reaches claude in an empty workspace" {
    prepare_no_subject_test
    make_fake_claude_record_cwd

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/claude_cwd")" = "$FOUNDRY_WORKSPACE_DIR" ]
    [ -z "$(ls -A "$FOUNDRY_WORKSPACE_DIR")" ]
    [[ "$output" == *"Source: none (the workspace is empty)"* ]]
    [[ "$output" == *"C# LSP: disabled (read-only workspace)"* ]]
}

@test "no subject: a run declaring no code intelligence still reports the read-only workspace as the LSP reason" {
    prepare_no_subject_test
    export WORKER_CODE_INTELLIGENCE=false
    make_fake_claude_record_cwd

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(grep -c '^C# LSP: ' <<< "$output")" -eq 1 ]
    [[ "$output" == *"C# LSP: disabled (read-only workspace)"* ]]
}

@test "no subject: both claude invocations get --add-dir on the audit input only" {
    prepare_no_subject_test
    make_source_bundle
    make_fake_claude_record_args_and_env_transient_then_success

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/claude_args")" -eq 2 ]
    [[ "$(sed -n 1p "$BATS_TEST_TMPDIR/claude_args")" == *"--add-dir $FOUNDRY_HANDOFF_DIR/in/audit"* ]]
    [[ "$(sed -n 2p "$BATS_TEST_TMPDIR/claude_args")" == *"--add-dir $FOUNDRY_HANDOFF_DIR/in/audit"* ]]
    [ "$(grep -o -- '--add-dir [^ ]*' "$BATS_TEST_TMPDIR/claude_args" | sort -u)" = "--add-dir $FOUNDRY_HANDOFF_DIR/in/audit" ]
    [[ "$(sed -n 1p "$BATS_TEST_TMPDIR/claude_args")" == *"--restricted --strict-mcp-config"* ]]
    [ "$(sort -u "$BATS_TEST_TMPDIR/claude_env")" = "GH_TOKEN=unset GITLAB_TOKEN=unset GIT_PAT=unset BRANCH_NAME=unset" ]
}

@test "no subject: a source bundle is checked out detached at SOURCE_COMMIT and made read-only" {
    prepare_no_subject_test
    make_source_bundle
    make_fake_claude_record_cwd

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/claude_cwd")" = "$FOUNDRY_WORKSPACE_DIR" ]
    [ "$(workspace_git rev-parse HEAD)" = "$SOURCE_COMMIT" ]
    ! workspace_git symbolic-ref --quiet HEAD
    [ "$(cat "$FOUNDRY_WORKSPACE_DIR/src/App.cs")" = "class App {}" ]
    [ -z "$(find "$FOUNDRY_WORKSPACE_DIR" -perm /222)" ]
    [ "$(git config --global user.name)" = "Foundry Worker" ]
    [ ! -e "$(run_bundle)" ]
}

@test "no subject: a source bundle without a 40-hex SOURCE_COMMIT fails bootstrap at stage=role before claude" {
    prepare_no_subject_test
    make_source_bundle
    export SOURCE_COMMIT="main"
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=role detail=SOURCE_COMMIT is not a 40-hex commit SHA"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "no subject: a SOURCE_COMMIT missing from the source bundle fails bootstrap at stage=source before claude" {
    prepare_no_subject_test
    make_source_bundle
    export SOURCE_COMMIT="0123456789abcdef0123456789abcdef01234567"
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=source"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

# make_target_bundle — writes in/target.bundle the way the Publisher's audit mode
# does: one commit holding lib/Target.cs, as refs/foundry/target.  Sets TARGET_SHA.
make_target_bundle() {
    local seed="$BATS_TEST_TMPDIR/target-seed"
    command git init --quiet -b trunk "$seed"
    /bin/mkdir -p "$seed/lib"
    printf 'class Target {}\n' > "$seed/lib/Target.cs"
    command git -C "$seed" add lib/Target.cs
    command git -C "$seed" -c user.name=t -c user.email=t@t commit --quiet -m target
    command git -C "$seed" update-ref refs/foundry/target HEAD
    command git -C "$seed" bundle create "$FOUNDRY_HANDOFF_DIR/in/target.bundle" refs/foundry/target > /dev/null 2>&1
    TARGET_SHA="$(command git -C "$seed" rev-parse HEAD)"
}

@test "no subject: a target bundle is checked out read-only at target/ beside the source checkout" {
    prepare_no_subject_test
    make_source_bundle
    make_target_bundle
    make_fake_claude_record_cwd

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/claude_cwd")" = "$FOUNDRY_WORKSPACE_DIR" ]
    [ "$(workspace_git rev-parse HEAD)" = "$SOURCE_COMMIT" ]
    [ "$(command git -C "$FOUNDRY_WORKSPACE_DIR/target" rev-parse HEAD)" = "$TARGET_SHA" ]
    ! command git -C "$FOUNDRY_WORKSPACE_DIR/target" symbolic-ref --quiet HEAD
    [ "$(cat "$FOUNDRY_WORKSPACE_DIR/target/lib/Target.cs")" = "class Target {}" ]
    [ "$(cat "$FOUNDRY_WORKSPACE_DIR/src/App.cs")" = "class App {}" ]
    [ -z "$(workspace_git status --porcelain)" ]
    [ -z "$(find "$FOUNDRY_WORKSPACE_DIR" -perm /222)" ]
}

@test "no subject: a target bundle without a source bundle is checked out read-only in an otherwise empty workspace" {
    prepare_no_subject_test
    make_target_bundle
    make_fake_claude_record_cwd

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(ls -A "$FOUNDRY_WORKSPACE_DIR")" = "target" ]
    [ "$(command git -C "$FOUNDRY_WORKSPACE_DIR/target" rev-parse HEAD)" = "$TARGET_SHA" ]
    [ -z "$(find "$FOUNDRY_WORKSPACE_DIR" -perm /222)" ]
}

@test "no subject: an unreadable target bundle fails bootstrap at stage=source before claude" {
    prepare_no_subject_test
    make_source_bundle
    printf 'not a bundle\n' > "$FOUNDRY_HANDOFF_DIR/in/target.bundle"
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=source detail=could not check out the target from the target bundle"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "no subject: a source tree holding a target/ path fails bootstrap at stage=source rather than mix the trees" {
    prepare_no_subject_test
    local seed="$BATS_TEST_TMPDIR/seed"
    command git init --quiet -b main "$seed"
    /bin/mkdir -p "$seed/target"
    printf 'x\n' > "$seed/target/own.txt"
    command git -C "$seed" add target/own.txt
    command git -C "$seed" -c user.name=t -c user.email=t@t commit --quiet -m source
    command git -C "$seed" update-ref refs/foundry/source HEAD
    command git -C "$seed" bundle create "$FOUNDRY_HANDOFF_DIR/in/source.bundle" refs/foundry/source > /dev/null 2>&1
    export SOURCE_COMMIT
    SOURCE_COMMIT="$(seed_sha HEAD)"
    make_target_bundle
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=source detail=could not check out the target from the target bundle"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "no subject: a missing audit input fails bootstrap at stage=clone before claude" {
    prepare_no_subject_test
    rm -rf "$FOUNDRY_HANDOFF_DIR/in/audit"
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=the audit input $FOUNDRY_HANDOFF_DIR/in/audit is missing"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "no subject: a full run fails bootstrap at stage=role before any git work" {
    prepare_no_subject_test
    export WORKER_CAPABILITY="full"
    make_fake_git_record_args
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=role detail=RUN_SUBJECT=none needs WORKER_CAPABILITY=restricted"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "no subject: REVIEW_COMMIT fails bootstrap at stage=role" {
    prepare_no_subject_test
    export REVIEW_COMMIT="0123456789abcdef0123456789abcdef01234567"
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=role detail=REVIEW_COMMIT cannot be set on a run with no subject"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

@test "subject: any RUN_SUBJECT other than none still needs ISSUE_NUMBER" {
    set_required_env
    export RUN_SUBJECT="issue"
    unset ISSUE_NUMBER
    make_fake_claude

    run bash "$ENTRYPOINT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"ISSUE_NUMBER is required"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/claude_called" ]
}

load_restore_dotnet_tools() {
    # shellcheck source=../package-sources.sh
    source "$PACKAGE_SOURCES"
}

@test "dotnet tools: a manifest is restored with --configfile pointing at the generated config" {
    load_restore_dotnet_tools
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" .config/dotnet-tools.json
    export RestoreConfigFile="$BATS_TEST_TMPDIR/nuget.config"

    restore_dotnet_tools "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ "$(cat "$BATS_TEST_TMPDIR/dotnet_calls")" = "tool restore --configfile $BATS_TEST_TMPDIR/nuget.config" ]
    grep -qx "Dotnet tools: restored" "$BATS_TEST_TMPDIR/log"
}

@test "dotnet tools: a manifest is restored without --configfile when no config was generated" {
    load_restore_dotnet_tools
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" .config/dotnet-tools.json
    unset RestoreConfigFile

    restore_dotnet_tools "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ "$(cat "$BATS_TEST_TMPDIR/dotnet_calls")" = "tool restore" ]
}

@test "dotnet tools: without a manifest no tool restore runs" {
    load_restore_dotnet_tools
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" src/App.slnx
    export RestoreConfigFile="$BATS_TEST_TMPDIR/nuget.config"

    restore_dotnet_tools "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ ! -e "$BATS_TEST_TMPDIR/dotnet_calls" ]
}

@test "dotnet tools: a failed restore is logged and does not fail the caller" {
    load_restore_dotnet_tools
    make_fake_dotnet
    local repo="$BATS_TEST_TMPDIR/repo"
    make_fixture_tree "$repo" .config/dotnet-tools.json
    export FAKE_DOTNET_FAIL_MATCH="nuget.config" FAKE_DOTNET_FAIL_EXIT=3 FAKE_DOTNET_FAIL_OUTPUT="error NU1301"
    export RestoreConfigFile="$BATS_TEST_TMPDIR/nuget.config"

    run restore_dotnet_tools "$repo"

    [ "$status" -eq 0 ]
    [[ "$output" == *"error NU1301"* ]]
    [[ "$output" == *"Dotnet tools: restore failed with exit code 3"* ]]
}

make_fake_playwright_node() {
    cat > "$FAKE_BIN_DIR/node" <<EOF2
#!/bin/bash
printf '%s browsers=%s\n' "\$*" "\${PLAYWRIGHT_BROWSERS_PATH:-unset}" >> "$BATS_TEST_TMPDIR/node_calls"
printf '%s\n' "\${PLAYWRIGHT_SKIP_BROWSER_GC:-unset}" >> "$BATS_TEST_TMPDIR/node_gc"
if [[ -n "\${FAKE_NODE_SLEEP:-}" ]]; then
    sleep "\${FAKE_NODE_SLEEP}"
fi
exit "\${FAKE_NODE_EXIT:-0}"
EOF2
    chmod +x "$FAKE_BIN_DIR/node"
}

setup_playwright_dotnet_repo() {
    load_restore_dotnet_tools
    make_fake_dotnet
    make_fake_playwright_node
    export NUGET_PACKAGES="$BATS_TEST_TMPDIR/packages"
    export PLAYWRIGHT_BROWSERS_PATH="$BATS_TEST_TMPDIR/image-browsers"
    mkdir -p "$PLAYWRIGHT_BROWSERS_PATH/chromium-1234"
    repo="$BATS_TEST_TMPDIR/repo"
    mkdir -p "$repo/tests/E2E"
}

@test "playwright dotnet: a referenced version is installed into a per-run dir that keeps the image builds" {
    setup_playwright_dotnet_repo
    printf '<Project><ItemGroup><PackageReference Include="Microsoft.Playwright.NUnit" Version="1.49.0" /></ItemGroup></Project>' > "$repo/tests/E2E/E2E.csproj"

    install_playwright_dotnet_browser "$repo" 2> "$BATS_TEST_TMPDIR/log"

    grep -qx "Playwright .NET: chromium for 1.49.0 installed" "$BATS_TEST_TMPDIR/log"
    [[ "$(cat "$BATS_TEST_TMPDIR/node_calls")" == "$NUGET_PACKAGES/microsoft.playwright/1.49.0/.playwright/package/cli.js install chromium browsers=$HOME/.foundry/playwright-browsers" ]]
    [ "$PLAYWRIGHT_BROWSERS_PATH" = "$HOME/.foundry/playwright-browsers" ]
    [ -L "$HOME/.foundry/playwright-browsers/chromium-1234" ]
}

@test "playwright dotnet: an installed browser is driven by the image's node, not the driver's bundled one" {
    setup_playwright_dotnet_repo
    printf '<PackageReference Include="Microsoft.Playwright" Version="1.49.0" />' > "$repo/tests/E2E/E2E.csproj"
    unset PLAYWRIGHT_NODEJS_PATH

    install_playwright_dotnet_browser "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ "$PLAYWRIGHT_NODEJS_PATH" = "$FAKE_BIN_DIR/node" ]
}

@test "playwright dotnet: a short version is installed from the package's normalised cache path" {
    setup_playwright_dotnet_repo
    printf '<PackageReference Include="Microsoft.Playwright" Version="1.49" />' > "$repo/tests/E2E/E2E.csproj"

    install_playwright_dotnet_browser "$repo" 2> "$BATS_TEST_TMPDIR/log"

    grep -qx "Playwright .NET: chromium for 1.49.0 installed" "$BATS_TEST_TMPDIR/log"
    [[ "$(cat "$BATS_TEST_TMPDIR/node_calls")" == "$NUGET_PACKAGES/microsoft.playwright/1.49.0/.playwright/package/cli.js install chromium "* ]]
}

@test "playwright dotnet: the install skips browser garbage collection so the linked image builds survive" {
    setup_playwright_dotnet_repo
    printf '<PackageReference Include="Microsoft.Playwright" Version="1.49.0" />' > "$repo/tests/E2E/E2E.csproj"

    install_playwright_dotnet_browser "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ "$(cat "$BATS_TEST_TMPDIR/node_gc")" = "1" ]
}

@test "playwright dotnet: the highest literal version across csproj and Directory.Packages.props wins" {
    setup_playwright_dotnet_repo
    printf '<PackageVersion Include="Microsoft.Playwright" Version="1.9.0" />' > "$repo/Directory.Packages.props"
    printf '<PackageReference Include="Microsoft.Playwright.Xunit" Version="1.10.1" />' > "$repo/tests/E2E/E2E.csproj"

    install_playwright_dotnet_browser "$repo" 2> "$BATS_TEST_TMPDIR/log"

    grep -qx "Playwright .NET: chromium for 1.10.1 installed" "$BATS_TEST_TMPDIR/log"
}

@test "playwright dotnet: the package is restored through the generated config when set" {
    setup_playwright_dotnet_repo
    printf '<PackageReference Include="Microsoft.Playwright" Version="1.49.0" />' > "$repo/tests/E2E/E2E.csproj"
    export RestoreConfigFile="$BATS_TEST_TMPDIR/nuget.config"

    install_playwright_dotnet_browser "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [[ "$(cat "$BATS_TEST_TMPDIR/dotnet_calls")" == "restore Driver.csproj --configfile $BATS_TEST_TMPDIR/nuget.config" ]]
}

@test "playwright dotnet: a version that is not a literal is logged and skipped" {
    setup_playwright_dotnet_repo
    printf '<PackageReference Include="Microsoft.Playwright" Version="$(PlaywrightVersion)" />' > "$repo/tests/E2E/E2E.csproj"
    local before="$PLAYWRIGHT_BROWSERS_PATH"

    install_playwright_dotnet_browser "$repo" 2> "$BATS_TEST_TMPDIR/log"

    grep -qx "Playwright .NET: version not resolved" "$BATS_TEST_TMPDIR/log"
    [ ! -e "$BATS_TEST_TMPDIR/node_calls" ]
    [ "$PLAYWRIGHT_BROWSERS_PATH" = "$before" ]
}

@test "playwright dotnet: a failed install is logged, leaves the browsers path alone and does not fail the caller" {
    setup_playwright_dotnet_repo
    printf '<PackageReference Include="Microsoft.Playwright" Version="1.49.0" />' > "$repo/tests/E2E/E2E.csproj"
    export FAKE_NODE_EXIT=7
    unset PLAYWRIGHT_NODEJS_PATH
    local before="$PLAYWRIGHT_BROWSERS_PATH"

    install_playwright_dotnet_browser "$repo" 2> "$BATS_TEST_TMPDIR/log"

    grep -qx "Playwright .NET: install for 1.49.0 failed with exit code 7" "$BATS_TEST_TMPDIR/log"
    [ "$PLAYWRIGHT_BROWSERS_PATH" = "$before" ]
    [ -z "${PLAYWRIGHT_NODEJS_PATH+set}" ]
}

@test "playwright dotnet: a slow install is cut off and logged" {
    setup_playwright_dotnet_repo
    printf '<PackageReference Include="Microsoft.Playwright" Version="1.49.0" />' > "$repo/tests/E2E/E2E.csproj"
    export FAKE_NODE_SLEEP=30

    run env PLAYWRIGHT_DOTNET_INSTALL_TIMEOUT_SECONDS=1 PACKAGE_SOURCES="$PACKAGE_SOURCES" repo="$repo" \
        bash -c 'source "$PACKAGE_SOURCES" && install_playwright_dotnet_browser "$repo"'

    [ "$status" -eq 0 ]
    [[ "$output" == *"Playwright .NET: install for 1.49.0 exceeded 1s"* ]]
}

@test "playwright dotnet: without a Microsoft.Playwright reference nothing is installed" {
    setup_playwright_dotnet_repo
    printf '<PackageReference Include="Newtonsoft.Json" Version="13.0.1" />' > "$repo/tests/E2E/E2E.csproj"
    local before="$PLAYWRIGHT_BROWSERS_PATH"

    install_playwright_dotnet_browser "$repo" 2> "$BATS_TEST_TMPDIR/log"

    [ ! -e "$BATS_TEST_TMPDIR/dotnet_calls" ]
    [ ! -e "$BATS_TEST_TMPDIR/node_calls" ]
    [ "$PLAYWRIGHT_BROWSERS_PATH" = "$before" ]
}

# ---------------------------------------------------------------------------
# End-of-run description check: a branch run that exited 0 with a verdict schema
# is checked for a missing verdict, a missing owed screenshot set and unusable
# listed screenshots, and resumed once with "claude -c" when it has a gap.
# ---------------------------------------------------------------------------

# make_fake_claude_calls — a claude stub whose call <n> writes its arguments, one
# per line, to claude_args_<n>, then sources $BATS_TEST_TMPDIR/claude_call_<n>
# (see claude_call) in the workspace, or exits 0 silently when there is none.
# The sourced script may use verdict_result <json> and error_result.
make_fake_claude_calls() {
    cat > "$FAKE_BIN_DIR/claude" <<FAKE
#!/bin/bash
echo call >> "$BATS_TEST_TMPDIR/claude_calls"
n="\$(wc -l < "$BATS_TEST_TMPDIR/claude_calls")"
printf '%s\n' "\$@" > "$BATS_TEST_TMPDIR/claude_args_\$n"
verdict_result() { printf '{"type":"result","is_error":false,"subtype":"success","result":"Done","uuid":"u-%s","structured_output":%s}\n' "\$n" "\$1"; }
error_result() { printf '{"type":"result","is_error":true,"subtype":"error_during_execution","result":"Failed","uuid":"u-%s"}\n' "\$n"; }
script="$BATS_TEST_TMPDIR/claude_call_\$n"
[ -f "\$script" ] || exit 0
source "\$script"
FAKE
    chmod +x "$FAKE_BIN_DIR/claude"
}

# claude_call <n> <script> — what the stub's call <n> does.
claude_call() {
    printf '%s\n' "$2" > "$BATS_TEST_TMPDIR/claude_call_$1"
}

claude_call_count() {
    wc -l < "$BATS_TEST_TMPDIR/claude_calls"
}

# done_verdict [pullRequest extra members] — a done verdict as compact JSON.
done_verdict() {
    printf '{"outcome":"done","friction":[],"pullRequest":{"summary":"s","changes":["c"],"verification":["v"]%s}}' "${1:+,$1}"
}

# write_png <name> — a valid PNG signature in the run's screenshot directory.
write_png() {
    printf '\x89PNG\r\n\x1a\n rest' > "$FOUNDRY_HANDOFF_DIR/out/screenshots/$1"
}

prepare_description_check_test() {
    set_required_env
    make_fake_git
    make_fake_dockerd_absent
    write_verdict_fixture
    make_fake_claude_calls
    export BRANCH_NAME="feat/1-fresh"
    export WORKER_TIMEOUT_MINUTES=60
    unset WORKER_OWES_SCREENSHOTS WORKER_DESCRIPTION_ITEMS WORKER_CRITERIA FOUNDRY_DESCRIPTION_RESUME_SECONDS
    /bin/mkdir -p "$FOUNDRY_HANDOFF_DIR/out/screenshots"
}

# last_stdout_result — the last result event line the run wrote.
last_stdout_result() {
    printf '%s\n' "$output" | grep '"type":"result"' | tail -n 1
}

@test "description check: a run without a verdict is resumed once with the transient resume's flags" {
    prepare_description_check_test
    claude_call 1 'printf "%s\n" "{\"type\":\"result\",\"is_error\":false,\"result\":\"Done\"}"'
    claude_call 2 "verdict_result '$(done_verdict)'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 2 ]
    grep -qx -- '-c' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -qx -- '--json-schema' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -qx -- 'stream-json' "$BATS_TEST_TMPDIR/claude_args_2"
    ! grep -qx -- '--append-system-prompt-file' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -q '^- No verdict: ' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -q '^Fix only these gaps' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -q 'give your complete verdict again' "$BATS_TEST_TMPDIR/claude_args_2"
    [ "$(grep -c '^FOUNDRY_DESCRIPTION_CHECK ' <<< "$output")" -eq 1 ]
    grep -qx 'FOUNDRY_DESCRIPTION_CHECK gaps=no_verdict resumed=yes' <<< "$output"
}

@test "description check: an owed set with no screenshots and no skip reason is a gap" {
    prepare_description_check_test
    export WORKER_OWES_SCREENSHOTS=1
    claude_call 1 "verdict_result '$(done_verdict)'"
    claude_call 2 "verdict_result '$(done_verdict '"screenshotsSkipped":"no rendered UI changed"')'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 2 ]
    grep -q '^- No screenshots: ' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -q 'screenshotsSkipped' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -qx 'FOUNDRY_DESCRIPTION_CHECK gaps=no_screenshots resumed=yes' <<< "$output"
}

@test "description check: an owed set with a skip reason is no gap" {
    prepare_description_check_test
    export WORKER_OWES_SCREENSHOTS=1
    claude_call 1 "verdict_result '$(done_verdict '"screenshotsSkipped":"Chromium failed to start"')'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 1 ]
    [[ "$output" != *"FOUNDRY_DESCRIPTION_CHECK"* ]]
}

@test "description check: a run that owes no set may list no screenshots" {
    prepare_description_check_test
    claude_call 1 "verdict_result '$(done_verdict)'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 1 ]
    [[ "$output" != *"FOUNDRY_DESCRIPTION_CHECK"* ]]
}

@test "description check: an owed set of usable listed screenshots is no gap" {
    prepare_description_check_test
    export WORKER_OWES_SCREENSHOTS=1
    write_png before.png
    claude_call 1 "verdict_result '$(done_verdict '"screenshots":[{"file":"before.png","caption":"Before"}]')'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 1 ]
    [[ "$output" != *"FOUNDRY_DESCRIPTION_CHECK"* ]]
}

@test "description check: a run that answers every listed description item has no gap" {
    prepare_description_check_test
    export WORKER_DESCRIPTION_ITEMS=2
    claude_call 1 "verdict_result '$(done_verdict '"descriptionItems":[{"id":"D2","text":"Two"},{"id":"D1","text":"One"}]')'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 1 ]
    [[ "$output" != *"FOUNDRY_DESCRIPTION_CHECK"* ]]
}

@test "description check: each unanswered description item is named, under one gap" {
    prepare_description_check_test
    export WORKER_DESCRIPTION_ITEMS=3
    claude_call 1 "verdict_result '$(done_verdict '"descriptionItems":[{"id":"D1","text":"One"},{"id":"D3","text":""},{"id":"D9","text":"Unlisted"}]')'"
    claude_call 2 "verdict_result '$(done_verdict '"descriptionItems":[{"id":"D1","text":"One"},{"id":"D2","text":"Two"},{"id":"D3","text":"Three"}]')'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 2 ]
    ! grep -q '^- Missing description item D1:' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -qx -- '- Missing description item D2: answer it in pullRequest.descriptionItems as the system prompt lists it, or say plainly why it could not be done.' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -q '^- Missing description item D3: ' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -qx 'FOUNDRY_DESCRIPTION_CHECK gaps=missing_description_item resumed=yes' <<< "$output"
}

@test "description check: a resume that answers the missing description item is the run's last result" {
    prepare_description_check_test
    export WORKER_DESCRIPTION_ITEMS=1
    claude_call 1 "verdict_result '$(done_verdict)'"
    claude_call 2 "verdict_result '$(done_verdict '"descriptionItems":[{"id":"D1","text":"Could not run it: no live model credential."}]')'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 2 ]
    [[ "$(last_stdout_result)" == *'"uuid":"u-2"'* ]]
    [ "$(grep -c '^FOUNDRY_DESCRIPTION_CHECK ' <<< "$output")" -eq 1 ]
}

@test "description check: a missing description item follows the screenshot gaps" {
    prepare_description_check_test
    export WORKER_OWES_SCREENSHOTS=1 WORKER_DESCRIPTION_ITEMS=1
    claude_call 1 "verdict_result '$(done_verdict)'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    grep -qx 'FOUNDRY_DESCRIPTION_CHECK gaps=no_screenshots,missing_description_item resumed=yes' <<< "$output"
}

@test "description check: a description item count outside 1 to 8 is ignored" {
    prepare_description_check_test
    claude_call 1 "verdict_result '$(done_verdict)'"

    for count in 0 9 x; do
        rm -f "$BATS_TEST_TMPDIR/claude_calls"
        export WORKER_DESCRIPTION_ITEMS="$count"
        run bash "$ENTRYPOINT"

        [ "$status" -eq 0 ]
        [ "$(claude_call_count)" -eq 1 ]
        [[ "$output" != *"FOUNDRY_DESCRIPTION_CHECK"* ]]
    done
}

# write_test_file <path> — a file in the checkout a criterion test can name.
write_test_file() {
    /bin/mkdir -p "$(dirname "$FOUNDRY_WORKSPACE_DIR/$1")"
    printf 'test\n' > "$FOUNDRY_WORKSPACE_DIR/$1"
}

@test "description check: a run that answers every listed criterion has no gap" {
    prepare_description_check_test
    write_test_file tests/a.bats
    export WORKER_CRITERIA=2
    claude_call 1 "verdict_result '$(done_verdict '"criterionTests":[{"id":"AC2","noTest":"A person checks it."},{"id":"AC1","tests":[{"file":"tests/a.bats","name":"retries"}]}]')'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 1 ]
    [[ "$output" != *"FOUNDRY_DESCRIPTION_CHECK"* ]]
}

@test "description check: each criterion without a test or a reason is named, under one gap" {
    prepare_description_check_test
    write_test_file tests/a.bats
    export WORKER_CRITERIA=4
    claude_call 1 "verdict_result '$(done_verdict '"criterionTests":[{"id":"AC1","tests":[{"file":"tests/a.bats","name":"retries"}]},{"id":"AC2","tests":[]},{"id":"AC3","noTest":" "},{"id":"AC9","noTest":"Unlisted."}]')'"
    claude_call 2 "verdict_result '$(done_verdict '"criterionTests":[{"id":"AC1","noTest":"r"},{"id":"AC2","noTest":"r"},{"id":"AC3","noTest":"r"},{"id":"AC4","noTest":"r"}]')'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 2 ]
    ! grep -q '^- Missing test for criterion AC1:' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -qx -- '- Missing test for criterion AC2: name the tests that cover it in pullRequest.criterionTests, or say in noTest why no test does.' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -q '^- Missing test for criterion AC3: ' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -q '^- Missing test for criterion AC4: ' "$BATS_TEST_TMPDIR/claude_args_2"
    ! grep -q '^- Missing test for criterion AC9:' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -qx 'FOUNDRY_DESCRIPTION_CHECK gaps=missing_criterion_test resumed=yes' <<< "$output"
    [ "$(grep -c '^FOUNDRY_DESCRIPTION_CHECK ' <<< "$output")" -eq 1 ]
    [[ "$(last_stdout_result)" == *'"uuid":"u-2"'* ]]
}

@test "description check: each unusable criterion test file is named with why, under one gap" {
    prepare_description_check_test
    write_test_file tests/a.bats
    /bin/mkdir -p "$FOUNDRY_WORKSPACE_DIR/tests/dir" "$BATS_TEST_TMPDIR/elsewhere"
    printf 'x\n' > "$BATS_TEST_TMPDIR/elsewhere/b.bats"
    ln -s "$BATS_TEST_TMPDIR/elsewhere/b.bats" "$FOUNDRY_WORKSPACE_DIR/tests/link.bats"
    local tests='{"file":"tests/a.bats","name":"ok"},{"file":"tests/missing.bats","name":"m"},{"file":"tests/dir","name":"d"}'
    local more='{"file":"/etc/passwd","name":"abs"},{"file":"tests/../tests/a.bats","name":"dots"},{"file":"tests/link.bats","name":"link"}'
    claude_call 1 "verdict_result '$(done_verdict "\"criterionTests\":[{\"id\":\"AC1\",\"tests\":[$tests]},{\"id\":\"AC2\",\"tests\":[$more]}]")'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 2 ]
    local args="$BATS_TEST_TMPDIR/claude_args_2"
    ! grep -q '^- Unusable test file tests/a.bats:' "$args"
    grep -qx -- '- Unusable test file tests/missing.bats: not a regular file in the checkout. Give the test'"'"'s file relative to the repository root, or remove it from pullRequest.criterionTests.' "$args"
    grep -q '^- Unusable test file tests/dir: not a regular file in the checkout\.' "$args"
    grep -q '^- Unusable test file /etc/passwd: an absolute path\.' "$args"
    grep -q '^- Unusable test file tests/\.\./tests/a\.bats: a path with a \.\. segment\.' "$args"
    grep -q '^- Unusable test file tests/link.bats: outside the checkout\.' "$args"
    grep -qx 'FOUNDRY_DESCRIPTION_CHECK gaps=unusable_test_file resumed=yes' <<< "$output"
}

@test "description check: a criterion count outside 1 to 40 is ignored" {
    prepare_description_check_test
    claude_call 1 "verdict_result '$(done_verdict)'"

    for count in 0 41 x 01; do
        rm -f "$BATS_TEST_TMPDIR/claude_calls"
        export WORKER_CRITERIA="$count"
        run bash "$ENTRYPOINT"

        [ "$status" -eq 0 ]
        [ "$(claude_call_count)" -eq 1 ]
        [[ "$output" != *"FOUNDRY_DESCRIPTION_CHECK"* ]]
    done
}

@test "description check: forty criteria are each checked" {
    prepare_description_check_test
    export WORKER_CRITERIA=40
    claude_call 1 "verdict_result '$(done_verdict)'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    grep -q '^- Missing test for criterion AC1: ' "$BATS_TEST_TMPDIR/claude_args_2"
    grep -q '^- Missing test for criterion AC40: ' "$BATS_TEST_TMPDIR/claude_args_2"
    [ "$(grep -c '^- Missing test for criterion ' "$BATS_TEST_TMPDIR/claude_args_2")" -eq 40 ]
}

@test "description check: criterion gaps follow a missing description item and the run is resumed once" {
    prepare_description_check_test
    export WORKER_DESCRIPTION_ITEMS=1 WORKER_CRITERIA=1
    claude_call 1 "verdict_result '$(done_verdict '"criterionTests":[{"id":"AC2","tests":[{"file":"tests/none.bats","name":"n"}]}]')'"
    claude_call 2 "verdict_result '$(done_verdict)'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 2 ]
    grep -qx 'FOUNDRY_DESCRIPTION_CHECK gaps=missing_description_item,missing_criterion_test,unusable_test_file resumed=yes' <<< "$output"
    [ "$(grep -c '^FOUNDRY_DESCRIPTION_CHECK ' <<< "$output")" -eq 1 ]
}

@test "description check: a needs_input verdict owes no criterion test" {
    prepare_description_check_test
    export WORKER_CRITERIA=2
    claude_call 1 "verdict_result '{\"outcome\":\"needs_input\",\"friction\":[],\"questions\":[]}'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 1 ]
    [[ "$output" != *"FOUNDRY_DESCRIPTION_CHECK"* ]]
}

@test "description check: a needs_input verdict owes no description item" {
    prepare_description_check_test
    export WORKER_DESCRIPTION_ITEMS=2
    claude_call 1 "verdict_result '{\"outcome\":\"needs_input\",\"friction\":[],\"questions\":[]}'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 1 ]
    [[ "$output" != *"FOUNDRY_DESCRIPTION_CHECK"* ]]
}

@test "description check: each unusable listed screenshot is named with why, under one gap" {
    prepare_description_check_test
    local shots="$FOUNDRY_HANDOFF_DIR/out/screenshots"
    write_png ok.png
    /bin/mkdir "$shots/folder.png"
    printf 'GIF89a' > "$shots/gif.png"
    write_png big.png
    truncate -s 10485761 "$shots/big.png"
    write_png exact.png
    truncate -s 10485760 "$shots/exact.png"
    ln -s "$shots/ok.png" "$shots/link.png"
    local listed='"screenshots":[{"file":"ok.png","caption":"a"},{"file":"gone.png","caption":"b"},{"file":"folder.png","caption":"c"},{"file":"gif.png","caption":"d"},{"file":"big.png","caption":"e"},{"file":"exact.png","caption":"f"},{"file":"link.png","caption":"g"}]'
    claude_call 1 "verdict_result '$(done_verdict "$listed")'"
    claude_call 2 "verdict_result '$(done_verdict)'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 2 ]
    local prompt="$BATS_TEST_TMPDIR/claude_args_2"
    [ "$(grep -c '^- Unusable screenshot ' "$prompt")" -eq 5 ]
    grep -q '^- Unusable screenshot gone.png: missing\.' "$prompt"
    grep -q '^- Unusable screenshot folder.png: not a regular file\.' "$prompt"
    grep -q '^- Unusable screenshot link.png: not a regular file\.' "$prompt"
    grep -q '^- Unusable screenshot gif.png: not a PNG\.' "$prompt"
    grep -q '^- Unusable screenshot big.png: over 10 MiB\.' "$prompt"
    grep -qx 'FOUNDRY_DESCRIPTION_CHECK gaps=unusable_screenshot resumed=yes' <<< "$output"
}

@test "description check: an owed set whose only listed file is unusable is not also missing" {
    prepare_description_check_test
    export WORKER_OWES_SCREENSHOTS=1
    claude_call 1 "verdict_result '$(done_verdict '"screenshots":[{"file":"gone.png","caption":"b"}]')'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    grep -qx 'FOUNDRY_DESCRIPTION_CHECK gaps=unusable_screenshot resumed=yes' <<< "$output"
}

@test "description check: a needs_input verdict has no gap" {
    prepare_description_check_test
    export WORKER_OWES_SCREENSHOTS=1
    claude_call 1 "verdict_result '{\"outcome\":\"needs_input\",\"friction\":[],\"questions\":[{\"question\":\"q\"}],\"pullRequest\":{\"screenshots\":[{\"file\":\"gone.png\",\"caption\":\"x\"}]}}'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 1 ]
    [[ "$output" != *"FOUNDRY_DESCRIPTION_CHECK"* ]]
}

@test "description check: the newest verdict is checked, not an earlier one" {
    prepare_description_check_test
    export WORKER_OWES_SCREENSHOTS=1
    claude_call 1 "verdict_result '$(done_verdict '"screenshotsSkipped":"no UI"')'
verdict_result '$(done_verdict)'
printf '%s\n' '{\"type\":\"result\",\"is_error\":false,\"result\":\"background task done\"}'"
    claude_call 2 "verdict_result '$(done_verdict '"screenshotsSkipped":"no UI"')'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    grep -qx 'FOUNDRY_DESCRIPTION_CHECK gaps=no_screenshots resumed=yes' <<< "$output"
}

@test "description check: a resume that still leaves a gap is not checked again" {
    prepare_description_check_test
    claude_call 1 'printf "%s\n" "{\"type\":\"result\",\"is_error\":false,\"result\":\"Done\"}"'
    claude_call 2 'printf "%s\n" "{\"type\":\"result\",\"is_error\":false,\"result\":\"Still done\"}"'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 2 ]
    [ "$(grep -c '^FOUNDRY_DESCRIPTION_CHECK ' <<< "$output")" -eq 1 ]
    [[ "$(last_stdout_result)" == *'"result":"Still done"'* ]]
}

@test "description check: a successful resume's result is the run's last one" {
    prepare_description_check_test
    export WORKER_OWES_SCREENSHOTS=1
    claude_call 1 "verdict_result '$(done_verdict)'"
    claude_call 2 "write_png() { printf '\\x89PNG\\r\\n\\x1a\\n' > \"$FOUNDRY_HANDOFF_DIR/out/screenshots/\$1\"; }
write_png after.png
verdict_result '$(done_verdict '"screenshots":[{"file":"after.png","caption":"After"}]')'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$(last_stdout_result)" == *'"uuid":"u-2"'* ]]
    [[ "$output" != *"keeping the earlier result"* ]]
}

@test "description check: a failed resume prints the earlier result line again, byte for byte, and exits 0" {
    prepare_description_check_test
    export WORKER_OWES_SCREENSHOTS=1
    claude_call 1 "verdict_result '$(done_verdict)'"
    claude_call 2 'error_result; exit 1'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 2 ]
    [ "$(last_stdout_result)" = "{\"type\":\"result\",\"is_error\":false,\"subtype\":\"success\",\"result\":\"Done\",\"uuid\":\"u-1\",\"structured_output\":$(done_verdict)}" ]
    [ "$(grep -c '"uuid":"u-1"' <<< "$output")" -eq 2 ]
}

@test "description check: a resume that exits 0 with an error result falls back to the earlier result" {
    prepare_description_check_test
    export WORKER_OWES_SCREENSHOTS=1
    claude_call 1 "verdict_result '$(done_verdict)'"
    claude_call 2 'error_result; exit 0'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$(last_stdout_result)" == *'"uuid":"u-1"'* ]]
}

@test "description check: a resume that writes no result falls back to the earlier result" {
    prepare_description_check_test
    export WORKER_OWES_SCREENSHOTS=1
    claude_call 1 "verdict_result '$(done_verdict)'"
    claude_call 2 'exit 0'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$(last_stdout_result)" == *'"uuid":"u-1"'* ]]
}

@test "description check: a resume past its limit is stopped and the earlier result kept" {
    prepare_description_check_test
    export WORKER_OWES_SCREENSHOTS=1
    export FOUNDRY_DESCRIPTION_RESUME_SECONDS=2
    export FOUNDRY_CLAUDE_STOP_TIMEOUT_SECONDS=2
    claude_call 1 "verdict_result '$(done_verdict)'"
    claude_call 2 "echo \$\$ > \"$BATS_TEST_TMPDIR/resume_pid\"; trap 'echo term > \"$BATS_TEST_TMPDIR/resume_got_term\"; exit 143' TERM; sleep 60 & wait"

    local started=$SECONDS
    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    (( SECONDS - started < 30 ))
    [ -f "$BATS_TEST_TMPDIR/resume_got_term" ]
    [[ "$output" == *"claude still running after the 2s limit; stopping it"* ]]
    [[ "$(last_stdout_result)" == *'"uuid":"u-1"'* ]]
}

@test "description check: a resume that ignores TERM at its limit is killed" {
    prepare_description_check_test
    export FOUNDRY_DESCRIPTION_RESUME_SECONDS=1
    export FOUNDRY_CLAUDE_STOP_TIMEOUT_SECONDS=1
    claude_call 1 "verdict_result '$(done_verdict '"screenshots":[{"file":"gone.png","caption":"b"}]')'"
    claude_call 2 "echo \$\$ > \"$BATS_TEST_TMPDIR/resume_pid\"; trap '' TERM; while true; do sleep 0.2; done"

    local started=$SECONDS
    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    (( SECONDS - started < 30 ))
    ! kill -0 "$(cat "$BATS_TEST_TMPDIR/resume_pid")" 2> /dev/null
    [[ "$(last_stdout_result)" == *'"uuid":"u-1"'* ]]
}

@test "description check: a resume stopped by the idle stop keeps the earlier result" {
    prepare_description_check_test
    export WORKER_OWES_SCREENSHOTS=1
    export FOUNDRY_CLAUDE_POST_RESULT_IDLE_SECONDS=2
    export FOUNDRY_CLAUDE_STOP_TIMEOUT_SECONDS=2
    claude_call 1 "verdict_result '$(done_verdict)'"
    claude_call 2 "verdict_result '$(done_verdict '"screenshotsSkipped":"no UI"')'; sleep 60"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [[ "$output" == *"claude idle"* ]]
    [[ "$(last_stdout_result)" == *'"uuid":"u-1"'* ]]
}

@test "description check: with less than 20 minutes of the timeout left no resume starts" {
    prepare_description_check_test
    export WORKER_TIMEOUT_MINUTES=19
    claude_call 1 'printf "%s\n" "{\"type\":\"result\",\"is_error\":false,\"result\":\"Done\"}"'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 1 ]
    grep -qx 'FOUNDRY_DESCRIPTION_CHECK gaps=no_verdict resumed=no' <<< "$output"
}

@test "description check: without a valid timeout no resume starts" {
    prepare_description_check_test
    claude_call 1 'printf "%s\n" "{\"type\":\"result\",\"is_error\":false,\"result\":\"Done\"}"'
    local minutes
    for minutes in "" "0" "abc" "-5"; do
        rm -f "$BATS_TEST_TMPDIR/claude_calls"
        WORKER_TIMEOUT_MINUTES="$minutes" run bash "$ENTRYPOINT"
        [ "$status" -eq 0 ]
        [ "$(claude_call_count)" -eq 1 ]
        grep -qx 'FOUNDRY_DESCRIPTION_CHECK gaps=no_verdict resumed=no' <<< "$output"
    done
}

@test "description check: a run without BRANCH_NAME is not checked" {
    prepare_description_check_test
    unset BRANCH_NAME
    claude_call 1 'printf "%s\n" "{\"type\":\"result\",\"is_error\":false,\"result\":\"Done\"}"'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 1 ]
    [[ "$output" != *"FOUNDRY_DESCRIPTION_CHECK"* ]]
}

@test "description check: a run that exited non-zero is not checked" {
    prepare_description_check_test
    claude_call 1 'error_result; exit 1'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 1 ]
    [ "$(claude_call_count)" -eq 1 ]
    [[ "$output" != *"FOUNDRY_DESCRIPTION_CHECK"* ]]
}

@test "description check: a role without a verdict schema is not checked" {
    prepare_description_check_test
    rm -f "$FOUNDRY_ROLES_DIR/implement/verdict.schema.json"
    claude_call 1 'printf "%s\n" "{\"type\":\"result\",\"is_error\":false,\"result\":\"Done\"}"'

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 1 ]
    [[ "$output" != *"FOUNDRY_DESCRIPTION_CHECK"* ]]
}

@test "description check: a successful transient resume is followed by the check and its own attempt" {
    prepare_description_check_test
    claude_call 1 'printf "%s\n" "{\"is_error\":true,\"api_error_status\":503,\"result\":\"API Error\",\"type\":\"result\"}"; exit 1'
    claude_call 2 'printf "%s\n" "{\"type\":\"result\",\"is_error\":false,\"result\":\"Done\"}"'
    claude_call 3 "verdict_result '$(done_verdict)'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(claude_call_count)" -eq 3 ]
    grep -q '^- No verdict: ' "$BATS_TEST_TMPDIR/claude_args_3"
    [[ "$(last_stdout_result)" == *'"uuid":"u-3"'* ]]
}

@test "description check: a successful resume's commits are swept and bundled" {
    prepare_run_bundle_test
    make_fake_dockerd_absent
    write_verdict_fixture
    make_fake_claude_calls
    export BRANCH_NAME="feat/1-fresh"
    export WORKER_TIMEOUT_MINUTES=60
    make_base_bundle
    claude_call 1 'git commit -q --allow-empty -m "work"; printf "%s\n" "{\"type\":\"result\",\"is_error\":false,\"result\":\"Done\"}"'
    claude_call 2 "git commit -q --allow-empty -m 'resume work'; echo dirty > untracked.txt; verdict_result '$(done_verdict)'"

    run bash "$ENTRYPOINT"

    [ "$status" -eq 0 ]
    [ "$(bundle_run_commits main)" = "$(printf '%s\n' "wip: uncommitted changes at run end" "resume work" "work")" ]
    [ "$(grep -c 'Run bundle:' <<< "$output")" -eq 1 ]
}

@test "description check: SIGTERM during the resume takes the stop path and exits 143" {
    prepare_description_check_test
    claude_call 1 'printf "%s\n" "{\"type\":\"result\",\"is_error\":false,\"result\":\"Done\"}"'
    claude_call 2 "touch \"$BATS_TEST_TMPDIR/resume_started\"; trap 'exit 143' TERM; sleep 60 & wait"

    bash "$ENTRYPOINT" > "$BATS_TEST_TMPDIR/stdout" 2> "$BATS_TEST_TMPDIR/stderr" 3>&- &
    local pid=$!
    wait_for_file "$BATS_TEST_TMPDIR/resume_started"
    local started=$SECONDS
    kill -TERM "$pid"
    local exit_status=0
    wait "$pid" || exit_status=$?

    [ "$exit_status" -eq 143 ]
    (( SECONDS - started < 30 ))
    grep -q "SIGTERM received" "$BATS_TEST_TMPDIR/stderr"
}

# ---------------------------------------------------------------------------
# End line: once the script runs as node, every way it ends by itself writes
# FOUNDRY_ENTRYPOINT_END status=<exit code> as its last stderr line.  Foundry
# reads a 255 exit without that line as a host or Docker stop.
# ---------------------------------------------------------------------------

last_stderr_line() {
    tail -n 1 "$BATS_TEST_TMPDIR/stderr"
}

@test "end line: a normal end writes status=0 as the last stderr line" {
    set_required_env
    make_fake_git
    make_fake_claude

    run_entrypoint_split

    [ "$ENTRYPOINT_STATUS" -eq 0 ]
    [ "$(last_stderr_line)" = "FOUNDRY_ENTRYPOINT_END status=0" ]
}

@test "end line: a claude that exits 255 ends the entrypoint with 255 and writes status=255" {
    set_required_env
    make_fake_git
    make_fake_claude_script "result_error; exit 255"

    run_entrypoint_split

    [ "$ENTRYPOINT_STATUS" -eq 255 ]
    [ "$(last_stderr_line)" = "FOUNDRY_ENTRYPOINT_END status=255" ]
}

@test "end line: a bootstrap failure writes its exit status as the last stderr line" {
    set_required_env
    make_fake_git_clone_fail

    run_entrypoint_split

    [ "$ENTRYPOINT_STATUS" -ne 0 ]
    grep -q "FOUNDRY_BOOTSTRAP_FAILED stage=clone" "$BATS_TEST_TMPDIR/stderr"
    [ "$(last_stderr_line)" = "FOUNDRY_ENTRYPOINT_END status=$ENTRYPOINT_STATUS" ]
}

@test "end line: a failed managed-settings check, the first non-root step, writes the line" {
    set_required_env
    export FAKE_MANAGED_STAT="1000 644"

    run_entrypoint_split

    [ "$ENTRYPOINT_STATUS" -eq 1 ]
    [ "$(last_stderr_line)" = "FOUNDRY_ENTRYPOINT_END status=1" ]
}

@test "end line: a SIGTERM stop writes status=143 as the last stderr line" {
    set_required_env
    make_fake_git
    make_fake_claude_script "touch \"$BATS_TEST_TMPDIR/claude_started\"; trap 'exit 143' TERM; sleep 60 & wait"

    bash "$ENTRYPOINT" > "$BATS_TEST_TMPDIR/stdout" 2> "$BATS_TEST_TMPDIR/stderr" 3>&- &
    local pid=$!
    wait_for_file "$BATS_TEST_TMPDIR/claude_started"
    kill -TERM "$pid"
    local exit_status=0
    wait "$pid" || exit_status=$?

    [ "$exit_status" -eq 143 ]
    [ "$(last_stderr_line)" = "FOUNDRY_ENTRYPOINT_END status=143" ]
}

@test "end line: the run's temp directory is still removed at exit" {
    set_required_env
    make_fake_git
    make_fake_claude
    export TMPDIR="$BATS_TEST_TMPDIR/tmp"
    /bin/mkdir -p "$TMPDIR"

    run_entrypoint_split

    [ "$ENTRYPOINT_STATUS" -eq 0 ]
    [ -z "$(find "$TMPDIR" -mindepth 1 -maxdepth 1 -type d)" ]
}
