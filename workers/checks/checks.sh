#!/bin/bash
set -uo pipefail

# ---------------------------------------------------------------------------
# Checks Run (ADR 0146).
#
# Foundry runs this from the worker image, in a container that holds no
# provider or Claude credential, to run a repository's own Checks Script,
# .foundry/checks.sh, against one pull request head commit.  It clones the
# Publisher's base bundle from the Hand-off volume, checks out REVIEW_COMMIT
# (carried as refs/foundry/review) and runs `bash .foundry/checks.sh` there.
#
# Everything goes to stderr except exactly one result line on stdout:
#
#   FOUNDRY_CHECKS_RESULT exit <code>             the script's exit code (124: it ran out of time)
#   FOUNDRY_CHECKS_RESULT missing_script          the commit has no .foundry/checks.sh
#   FOUNDRY_CHECKS_RESULT setup_failed <reason>   bad input, or the bundle could not be cloned or checked out
#   FOUNDRY_CHECKS_RESULT daemon_failed exit <code>
#                                                 the nested Docker daemon did not start and the script
#                                                 exited non-zero with <code>
#
# The script runs with fd 3 closed, so only this wrapper writes the result
# line's stream, and with stdin from /dev/null.  The wrapper exits 0 whenever
# it printed the result line.
#
# The host owns the run's time limit and passes it in as
# FOUNDRY_CHECKS_DEADLINE_SECONDS (default 1740); the clone counts against it.
#
# Inputs: REVIEW_COMMIT (40-hex SHA); optional FOUNDRY_NUGET_CONFIG and
# FOUNDRY_PACKAGE_PROXY_URL (as for the worker, ADR 0112); FOUNDRY_NESTED_DOCKER=1
# starts a rootless Docker daemon first (ADR 0110).  FOUNDRY_HANDOFF_DIR,
# FOUNDRY_CHECKS_DIR and FOUNDRY_PACKAGE_SOURCES_SCRIPT only redirect paths for
# the bats suite.
# ---------------------------------------------------------------------------

# No credential is ever needed here; drop any that leaked into the environment
# before anything, repository code included, can read it.
unset GH_TOKEN GITLAB_TOKEN GIT_PAT CLAUDE_CODE_OAUTH_TOKEN
while IFS= read -r _name; do
    if [[ "$_name" == ANTHROPIC_* ]]; then
        unset "$_name"
    fi
done < <(compgen -e)
unset _name

# Root phase: nothing here needs root, so drop to node at once (ADR 0088: the
# container keeps only SETUID/SETGID, for this drop).
if [[ "$(id -u)" -eq 0 ]]; then
    _node_home="$(getent passwd node | cut -d: -f6)"
    export HOME="${_node_home:-/home/node}" USER=node LOGNAME=node
    unset _node_home
    exec setpriv --reuid=node --regid=node --init-groups --inh-caps=-all "$0" "$@"
fi

# The result line goes to the original stdout through fd 3; everything else,
# git and the Checks Script included, writes to stderr.
exec 3>&1 1>&2

readonly HANDOFF_DIR="${FOUNDRY_HANDOFF_DIR:-/handoff}"
readonly BASE_BUNDLE="$HANDOFF_DIR/in/base.bundle"
# /workspace is a node-owned writable volume (ADR 0088).
readonly CHECKS_DIR="${FOUNDRY_CHECKS_DIR:-/workspace/checks}"
readonly CHECKS_SCRIPT=".foundry/checks.sh"
readonly DEADLINE_DEFAULT_SECONDS=1740
readonly SHA_PATTERN='^[0-9a-f]{40}$'

# report <result...> — prints the one result line and exits 0.
report() {
    printf 'FOUNDRY_CHECKS_RESULT %s\n' "$*" >&3
    exit 0
}

# setup_failed <reason token> <message>
setup_failed() {
    echo "Checks: $2" >&2
    report setup_failed "$1"
}

deadline_seconds="${FOUNDRY_CHECKS_DEADLINE_SECONDS:-$DEADLINE_DEFAULT_SECONDS}"
if [[ ! "$deadline_seconds" =~ ^[0-9]+$ ]]; then
    setup_failed bad_input "FOUNDRY_CHECKS_DEADLINE_SECONDS is not a non-negative integer"
fi
# Base 10 so a leading zero is not read as octal.
readonly DEADLINE=$(( SECONDS + 10#$deadline_seconds ))

if [[ ! "${REVIEW_COMMIT:-}" =~ $SHA_PATTERN ]]; then
    setup_failed bad_input "REVIEW_COMMIT is not a 40-character commit SHA"
fi
if [[ ! -r "$BASE_BUNDLE" ]]; then
    setup_failed bundle_missing "the base bundle $BASE_BUNDLE is missing"
fi

package_sources_script="${FOUNDRY_PACKAGE_SOURCES_SCRIPT:-/opt/foundry/package-sources.sh}"
if [[ ! -r "$package_sources_script" ]]; then
    setup_failed bad_input "the package-sources helper $package_sources_script is missing"
fi
# shellcheck source=../package-sources.sh
source "$package_sources_script"

git clone --quiet --no-checkout "$BASE_BUNDLE" "$CHECKS_DIR" \
    || setup_failed clone_failed "could not clone $BASE_BUNDLE"
# The checked commit is carried only as refs/foundry/review, which a clone does not copy.
git -C "$CHECKS_DIR" fetch --quiet "$BASE_BUNDLE" refs/foundry/review \
    || setup_failed fetch_failed "could not fetch refs/foundry/review from $BASE_BUNDLE"
git -C "$CHECKS_DIR" checkout --quiet --detach "$REVIEW_COMMIT" \
    || setup_failed checkout_failed "could not check out $REVIEW_COMMIT"

cd "$CHECKS_DIR" || setup_failed checkout_failed "could not enter $CHECKS_DIR"

if [[ ! -f "$CHECKS_SCRIPT" ]]; then
    echo "Checks: $REVIEW_COMMIT has no $CHECKS_SCRIPT" >&2
    report missing_script
fi

export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1
write_package_source_config
if [[ -n "${FOUNDRY_PACKAGE_PROXY_URL:-}" ]]; then
    # An unreachable proxy is logged; the script's own restore then fails and says so.
    check_package_proxy "$FOUNDRY_PACKAGE_PROXY_URL" || true
fi

# start_rootless_dockerd — starts the nested rootless daemon as the worker
# entrypoint does and exports DOCKER_HOST once it answers; returns 1 when it
# does not start within DOCKER_RETRY_COUNT seconds.
start_rootless_dockerd() {
    unset DOCKER_HOST
    if ! command -v dockerd-rootless.sh > /dev/null 2>&1; then
        echo "Checks: dockerd-rootless.sh is not in the image" >&2
        return 1
    fi

    local retry_count="${DOCKER_RETRY_COUNT:-30}"
    [[ "$retry_count" =~ ^[0-9]+$ ]] && (( retry_count <= 300 )) || retry_count=30

    # HOME is node's passwd home, set in the root phase above.
    export XDG_RUNTIME_DIR="$HOME/.runtime"
    mkdir -p "$XDG_RUNTIME_DIR" && chmod 700 "$XDG_RUNTIME_DIR" || return 1
    local socket="unix://${XDG_RUNTIME_DIR}/docker.sock"
    local daemon_log="${XDG_RUNTIME_DIR}/dockerd-rootless.log"

    echo "Checks: starting rootless dockerd" >&2
    dockerd-rootless.sh > "$daemon_log" 2>&1 3>&- &
    local daemon_pid=$!

    local attempt
    for (( attempt = 0; attempt < retry_count; attempt++ )); do
        if docker -H "$socket" version > /dev/null 2>&1; then
            export DOCKER_HOST="$socket"
            # As in the entrypoint: published ports are forwarded only to this container's loopback.
            export TESTCONTAINERS_HOST_OVERRIDE=127.0.0.1
            echo "Checks: rootless dockerd is ready" >&2
            return 0
        fi
        if ! kill -0 "$daemon_pid" 2> /dev/null; then
            break
        fi
        sleep 1
    done

    echo "Checks: rootless dockerd did not start. Log:" >&2
    cat "$daemon_log" >&2
    return 1
}

daemon_started=true
if [[ "${FOUNDRY_NESTED_DOCKER:-}" == "1" ]] && ! start_rootless_dockerd; then
    daemon_started=false
fi

remaining=$(( DEADLINE - SECONDS ))
if (( remaining <= 0 )); then
    echo "Checks: no time left to run $CHECKS_SCRIPT" >&2
    report exit 124
fi

echo "Checks: running $CHECKS_SCRIPT at $REVIEW_COMMIT (deadline ${remaining}s)" >&2
rc=0
timeout --kill-after=10 "$remaining" bash "$CHECKS_SCRIPT" < /dev/null 3>&- || rc=$?
echo "Checks: $CHECKS_SCRIPT exited $rc" >&2

if [[ "$daemon_started" != true ]] && (( rc != 0 )); then
    report daemon_failed exit "$rc"
fi
report exit "$rc"
