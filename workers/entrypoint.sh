#!/bin/bash
set -euo pipefail

# fail_bootstrap, write_package_source_config and check_package_proxy live in a
# file shared with the dependency scan (scan/scan.sh).  FOUNDRY_PACKAGE_SOURCES_SCRIPT
# only redirects it for the bats suite.  Without it not even a bootstrap failure
# can be reported, so a missing file stops the worker at once.
readonly PACKAGE_SOURCES_SCRIPT="${FOUNDRY_PACKAGE_SOURCES_SCRIPT:-/opt/foundry/package-sources.sh}"
if [[ ! -r "$PACKAGE_SOURCES_SCRIPT" ]]; then
    echo "ERROR: $PACKAGE_SOURCES_SCRIPT is missing; the worker image is incomplete." >&2
    exit 1
fi
# shellcheck source=package-sources.sh
source "$PACKAGE_SOURCES_SCRIPT"

# ---------------------------------------------------------------------------
# prepare_csharp_lsp <workspace_root>
#
# Decides whether claude loads the baked csharp-lsp plugin and records the
# decision in the CSHARP_LSP_PLUGIN_ARGS array, which both claude invocations
# (the initial -p run and the transient-error -c resume) expand verbatim.
#
# csharp-ls snapshots the workspace when it starts and never picks up a later
# restore, so loading it against an unrestored repo yields silently partial
# results.  This therefore restores first and fails closed to "no LSP" (the
# agent falls back to grep) on any problem, with one exception.  A full-capability
# run whose repository declares Package Sources (PACKAGE_SOURCES_DECLARED, set by
# write_package_source_config) restores through Foundry, so a restore that fails
# other than by running out of time emits the bootstrap-failure sentinel
# (stage=package-restore) and returns non-zero: a run that cannot restore writes
# code it can never build.  A repository without Package Sources can fail restore
# for its own reasons (a Windows-only project), so it keeps "no LSP".
#
# Restore targets mirror csharp-ls's own discovery: every *.sln / *.slnx found
# recursively (excluding node_modules), else every *.csproj / *.fsproj.  The
# superset is restored so whichever solution csharp-ls picks is covered.  All
# restores share one overall CSHARP_LSP_RESTORE_TIMEOUT_SECONDS budget.
#
# Prints exactly one "C# LSP: enabled" or "C# LSP: disabled (<reason>)" line
# to stderr; restore output also goes to stderr so stdout stays stream-json.
# ---------------------------------------------------------------------------
prepare_csharp_lsp() {
    local root="$1"
    CSHARP_LSP_PLUGIN_ARGS=()

    if ! command -v csharp-ls > /dev/null 2>&1; then
        echo "C# LSP: disabled (csharp-ls not on PATH)" >&2
        return 0
    fi
    if ! command -v dotnet > /dev/null 2>&1; then
        echo "C# LSP: disabled (dotnet not on PATH)" >&2
        return 0
    fi

    local -a targets=()
    mapfile -d '' -t targets < <(find_build_files "$root" '*.sln' '*.slnx')
    if (( ${#targets[@]} == 0 )); then
        mapfile -d '' -t targets < <(find_build_files "$root" '*.csproj' '*.fsproj')
    fi
    if (( ${#targets[@]} == 0 )); then
        echo "C# LSP: disabled (no solution or project files)" >&2
        return 0
    fi

    # The restore writes to a file rather than a pipe: MSBuild node processes can
    # outlive dotnet and would hold a pipe open past the timeout.
    local restore_log
    restore_log="$(mktemp 2> /dev/null)" || restore_log=/dev/null

    local deadline=$(( SECONDS + CSHARP_LSP_RESTORE_TIMEOUT_SECONDS ))
    local target relative remaining rc error_line
    for target in "${targets[@]}"; do
        remaining=$(( deadline - SECONDS ))
        if (( remaining <= 0 )); then
            echo "C# LSP: disabled (restore exceeded ${CSHARP_LSP_RESTORE_TIMEOUT_SECONDS}s)" >&2
            remove_restore_log "$restore_log"
            return 0
        fi
        relative="${target#"$root"/}"
        echo "C# LSP: restoring $relative" >&2
        rc=0
        timeout --kill-after=10 "$remaining" dotnet restore "$target" > "$restore_log" 2>&1 || rc=$?
        cat "$restore_log" >&2
        if (( rc == 124 || rc == 137 )); then
            echo "C# LSP: disabled (restore exceeded ${CSHARP_LSP_RESTORE_TIMEOUT_SECONDS}s)" >&2
            remove_restore_log "$restore_log"
            return 0
        elif (( rc != 0 )); then
            if [[ "${WORKER_CAPABILITY:-}" == "full" && -n "${PACKAGE_SOURCES_DECLARED:-}" ]]; then
                error_line="$(grep -m 1 -F 'error' "$restore_log")" || error_line=""
                error_line="${error_line#"${error_line%%[![:space:]]*}"}"
                error_line="${error_line%"${error_line##*[![:space:]]}"}"
                remove_restore_log "$restore_log"
                fail_bootstrap "package-restore" "$relative: ${error_line:-dotnet restore exited $rc}"
                return 1
            fi
            echo "C# LSP: disabled (dotnet restore failed for $relative with exit code ${rc})" >&2
            remove_restore_log "$restore_log"
            return 0
        fi
    done
    remove_restore_log "$restore_log"

    CSHARP_LSP_PLUGIN_ARGS=(--plugin-dir "$CSHARP_LSP_PLUGIN_DIR")
    echo "C# LSP: enabled" >&2
}

remove_restore_log() {
    if [[ "$1" != /dev/null ]]; then
        rm -f "$1"
    fi
}

# find_build_files <root> <name-pattern>...: prints, NUL-separated and sorted, every
# file under <root> (node_modules pruned) whose name matches one of the patterns.
find_build_files() {
    local root="$1"
    shift
    local -a names=()
    local pattern
    for pattern in "$@"; do
        (( ${#names[@]} > 0 )) && names+=(-o)
        names+=(-name "$pattern")
    done
    find "$root" -name node_modules -prune -o -type f \( "${names[@]}" \) -print0 | sort -z
}

# ---------------------------------------------------------------------------
# prepare_language_plugins <languages_dir> <workspace_root>
#
# Decides which language plugins (ADR 0135) claude loads, recorded in the
# LANGUAGE_PLUGIN_ARGS array that both claude invocations (the initial -p run
# and the transient-error -c resume) expand verbatim.  A language plugin carries
# the Language Skills its Language Rules name, so it is loaded only for roles
# that carry Language Rules (WORKER_LANGUAGE_RULES=on) and only when the
# repository holds that language's project files: for C#, a *.sln, *.slnx or
# *.csproj.  Whether csharp-ls or the restore worked does not matter.  A plugin
# missing from the image prints a warning and is skipped: the guidance is
# advisory, so its absence never stops a run.
# ---------------------------------------------------------------------------
prepare_language_plugins() {
    local languages_dir="$1"
    local root="$2"
    LANGUAGE_PLUGIN_ARGS=()

    [[ "${WORKER_LANGUAGE_RULES:-}" == "on" ]] || return 0

    local -a project_files=()
    mapfile -d '' -t project_files < <(find_build_files "$root" '*.sln' '*.slnx' '*.csproj')
    (( ${#project_files[@]} > 0 )) || return 0

    local plugin_dir="$languages_dir/csharp"
    if [[ ! -f "$plugin_dir/.claude-plugin/plugin.json" ]]; then
        echo "WARNING: language plugin $plugin_dir is missing from this image; continuing without it." >&2
        return 0
    fi
    LANGUAGE_PLUGIN_ARGS=(--plugin-dir "$plugin_dir")
    echo "Language plugins: csharp" >&2
}

# ---------------------------------------------------------------------------
# prepare_role_plugins <roles_dir> <role>
#
# Resolves the run's Worker Role (ADR 0095) to the plugin directories claude
# loads, recorded in the ROLE_PLUGIN_ARGS array that both claude invocations
# (the initial -p run and the transient-error -c resume) expand verbatim: the
# role's own plugin, then the shared plugin loaded for every role.
#
# Fails closed: a role name that is not a plain lowercase slug, or a role (or
# the shared plugin) with no plugin manifest under <roles_dir>, emits the
# bootstrap-failure sentinel (stage=role) and returns non-zero, so a run never
# starts without the instructions Foundry dispatched it with.
# ---------------------------------------------------------------------------
# ---------------------------------------------------------------------------
# prepare_package_sources
#
# Workers hold no package credential, so a repository's private Package Sources
# restore through Foundry's Package Source Proxy (ADR 0112).  When Foundry passes
# FOUNDRY_NUGET_CONFIG (the generated nuget.config, base64-encoded), it is written
# to ~/.foundry/nuget.config (0600; /home/node is a writable volume, ADR 0088)
# and RestoreConfigFile is exported with that path.  The tracked nuget.config is
# left alone.
#
# Runs before prepare_csharp_lsp, so the C# LSP pre-restore uses it too.  A value
# that does not decode prints one warning and the run continues without the
# redirect.
#
# When Foundry passes FOUNDRY_PACKAGE_PROXY_URL, the proxy is then checked with
# check_package_proxy, whether or not the config decoded; an unreachable proxy
# emits the bootstrap-failure sentinel (stage=package-sources) and returns
# non-zero, because a run that cannot restore writes code it can never build.
# ---------------------------------------------------------------------------
prepare_package_sources() {
    write_package_source_config
    if [[ -n "${FOUNDRY_PACKAGE_PROXY_URL:-}" ]]; then
        check_package_proxy "$FOUNDRY_PACKAGE_PROXY_URL" || return 1
    fi
}

prepare_role_plugins() {
    local roles_dir="$1"
    local role="$2"
    ROLE_PLUGIN_ARGS=()

    if [[ ! "$role" =~ ^[a-z][a-z0-9-]*$ ]] || [[ "$role" == "shared" ]]; then
        echo "ERROR: WORKER_ROLE '$role' is not a valid worker role name." >&2
        fail_bootstrap "role" "WORKER_ROLE is not a valid worker role name"
        return 1
    fi

    local plugin_dir
    for plugin_dir in "$roles_dir/$role" "$roles_dir/shared"; do
        if [[ ! -f "$plugin_dir/.claude-plugin/plugin.json" ]]; then
            echo "ERROR: worker role plugin $plugin_dir is missing from this image." >&2
            fail_bootstrap "role" "worker role plugin $plugin_dir is missing from this image; rebuild the worker image"
            return 1
        fi
        ROLE_PLUGIN_ARGS+=(--plugin-dir "$plugin_dir")
    done

    echo "Worker role: $role" >&2
}

# ---------------------------------------------------------------------------
# prepare_role_verdict_schema <roles_dir> <role>
#
# Resolves the run's verdict schema (ADR 0094) into the VERDICT_SCHEMA_ARGS
# array that both claude invocations (the initial -p run and the transient-error
# -c resume) expand verbatim: --json-schema with the role's verdict.schema.json,
# or nothing when the role has no schema.
#
# A role schema references shared definitions (e.g. "#/$defs/questions") from
# <roles_dir>/shared/verdict.defs.json; their $defs are merged into the role
# schema (the role's own $defs win on a name clash) so the CLI receives one
# self-contained schema, compacted to a single line.
#
# Fails closed: a schema (or the shared definitions) that is not a JSON object, or
# a schema with a top-level allOf, anyOf or oneOf, emits the bootstrap-failure
# sentinel (stage=role) and returns non-zero. The CLI sends the schema to the API
# as a tool input_schema, which rejects those keywords at the top level (nested
# ones are accepted).
# ---------------------------------------------------------------------------
prepare_role_verdict_schema() {
    local roles_dir="$1"
    local role="$2"
    VERDICT_SCHEMA_ARGS=()

    local schema_file="$roles_dir/$role/verdict.schema.json"
    if [[ ! -f "$schema_file" ]]; then
        return 0
    fi

    local defs_file="$roles_dir/shared/verdict.defs.json"
    local defs_json='{}'
    if [[ -f "$defs_file" ]]; then
        if ! defs_json="$(jq -ce 'if type == "object" then . else error("not an object") end' "$defs_file" 2>/dev/null)"; then
            echo "ERROR: $defs_file is not a JSON object." >&2
            fail_bootstrap "role" "shared verdict definitions $defs_file are not a JSON object; rebuild the worker image"
            return 1
        fi
    fi

    local schema
    if ! schema="$(jq -ce --argjson shared "$defs_json" '
            if type != "object" then error("not an object") else . end
            | if ($shared["$defs"] // {}) == {} then .
              else .["$defs"] = (($shared["$defs"] // {}) + (.["$defs"] // {})) end
        ' "$schema_file" 2>/dev/null)"; then
        echo "ERROR: $schema_file is not a JSON object." >&2
        fail_bootstrap "role" "verdict schema $schema_file is not a JSON object; rebuild the worker image"
        return 1
    fi

    local forbidden
    forbidden="$(jq -r '[keys[] | select(. == "allOf" or . == "anyOf" or . == "oneOf")] | join(", ")' <<<"$schema")"
    if [[ -n "$forbidden" ]]; then
        echo "ERROR: $schema_file has a top-level $forbidden." >&2
        fail_bootstrap "role" "verdict schema $schema_file has a top-level $forbidden, which the Claude API rejects in a tool input_schema; express conditions with a top-level if/then/else and rebuild the worker image"
        return 1
    fi

    VERDICT_SCHEMA_ARGS=(--json-schema "$schema")
    echo "Verdict schema: $role" >&2
}

# ---------------------------------------------------------------------------
# prepare_capability_profile <capability>
#
# Resolves the run's capability profile (ADR 0098) — never its role name — into
# the CAPABILITY_CLAUDE_ARGS array both claude invocations (the initial -p run
# and the transient-error -c resume) expand verbatim, and CAPABILITY_USES_DOCKER,
# which gates the start_rootless_dockerd call:
#   full       — --dangerously-skip-permissions, and the nested rootless Docker
#                daemon (CAPABILITY_USES_DOCKER=true) when the operator enabled
#                nested Docker, which Foundry signals with FOUNDRY_NESTED_DOCKER=1
#                (ADR 0110).
#   restricted — --restricted --strict-mcp-config, never the permission skip.
#                The branch is unset so no branch reaches the run (and no Run
#                bundle is written) even if one was set, and no Docker daemon
#                starts (CAPABILITY_USES_DOCKER=false): with no command tools the
#                run could never use one.  Provider tokens are unset for every
#                capability before this runs (ADR 0100).
#
# Fails closed: any other value emits the bootstrap-failure sentinel
# (stage=role) and returns non-zero.
# ---------------------------------------------------------------------------
prepare_capability_profile() {
    local capability="$1"
    CAPABILITY_CLAUDE_ARGS=()
    CAPABILITY_USES_DOCKER=false

    case "$capability" in
        full)
            CAPABILITY_CLAUDE_ARGS=(--dangerously-skip-permissions)
            if [[ "${FOUNDRY_NESTED_DOCKER:-}" == "1" ]]; then
                CAPABILITY_USES_DOCKER=true
            fi
            ;;
        restricted)
            CAPABILITY_CLAUDE_ARGS=(--restricted --strict-mcp-config)
            unset BRANCH_NAME
            ;;
        *)
            echo "ERROR: WORKER_CAPABILITY '$capability' is not a worker capability (restricted or full)." >&2
            fail_bootstrap "role" "WORKER_CAPABILITY is not a worker capability"
            return 1
            ;;
    esac

    echo "Worker capability: $capability" >&2
}

# ---------------------------------------------------------------------------
# prepare_review_inputs <capability> <review_dir>
#
# A review run (ADR 0114) sets REVIEW_COMMIT: the commit to check out detached
# from the base bundle's refs/foundry/review.  Records in REVIEW_CLAUDE_ARGS,
# which both claude invocations expand verbatim, --add-dir <review_dir> so the
# restricted run can Read the review packet, and only that directory of the
# Hand-off volume; without REVIEW_COMMIT the array is empty.
#
# Fails closed (stage=role, non-zero): the reviewed commit is a read-only input,
# so it never combines with the full capability, and it must be a full SHA.
# ---------------------------------------------------------------------------
prepare_review_inputs() {
    local capability="$1"
    local review_dir="$2"
    REVIEW_CLAUDE_ARGS=()

    if [[ -z "${REVIEW_COMMIT:-}" ]]; then
        return 0
    fi
    if [[ "$capability" != "restricted" ]]; then
        echo "ERROR: REVIEW_COMMIT is set on a $capability run; a review commit is read-only and needs WORKER_CAPABILITY=restricted." >&2
        fail_bootstrap "role" "REVIEW_COMMIT is a read-only input and needs WORKER_CAPABILITY=restricted"
        return 1
    fi
    if [[ ! "$REVIEW_COMMIT" =~ ^[0-9a-f]{40}$ ]]; then
        echo "ERROR: REVIEW_COMMIT '$REVIEW_COMMIT' is not a 40-hex commit SHA." >&2
        fail_bootstrap "role" "REVIEW_COMMIT is not a 40-hex commit SHA"
        return 1
    fi

    REVIEW_CLAUDE_ARGS=(--add-dir "$review_dir")
    echo "Review commit: $REVIEW_COMMIT" >&2
}

# ---------------------------------------------------------------------------
# prepare_image_inputs <capability> <images_dir>
#
# A restricted run can Read only its working directories.  Foundry downloads the
# issue images a run's text links to into in/images on the Hand-off volume, and
# creates the directory only when at least one image was fetched, so its
# existence is the one signal.  Records --add-dir for that directory alone in
# IMAGES_CLAUDE_ARGS, which both claude invocations carry; the rest of the volume
# (in/base.bundle included) stays outside the working directories.  A full run or
# a missing directory leaves the array empty.
# ---------------------------------------------------------------------------
prepare_image_inputs() {
    local capability="$1"
    local images_dir="$2"
    IMAGES_CLAUDE_ARGS=()

    if [[ "$capability" == "restricted" && -d "$images_dir" ]]; then
        IMAGES_CLAUDE_ARGS=(--add-dir "$images_dir")
    fi
}

# ---------------------------------------------------------------------------
# prepare_no_subject_inputs <capability> <audit_dir>
#
# A run with no subject (RUN_SUBJECT=none, e.g. the retrospective) has no issue
# and no base bundle.  Records in AUDIT_CLAUDE_ARGS, which both claude
# invocations expand verbatim, --add-dir <audit_dir> so the run can Read its
# input files, and only that directory of the Hand-off volume; for any other
# run the array is empty.
#
# Fails closed (stage=role, non-zero): such a run only reads, so it never
# combines with the full capability, and it reviews no commit.
# ---------------------------------------------------------------------------
prepare_no_subject_inputs() {
    local capability="$1"
    local audit_dir="$2"
    AUDIT_CLAUDE_ARGS=()

    if [[ "$RUN_HAS_NO_SUBJECT" != true ]]; then
        return 0
    fi
    if [[ "$capability" != "restricted" ]]; then
        echo "ERROR: RUN_SUBJECT=none is set on a $capability run; a run with no subject needs WORKER_CAPABILITY=restricted." >&2
        fail_bootstrap "role" "RUN_SUBJECT=none needs WORKER_CAPABILITY=restricted"
        return 1
    fi
    if [[ -n "${REVIEW_COMMIT:-}" ]]; then
        echo "ERROR: REVIEW_COMMIT is set on a run with no subject (RUN_SUBJECT=none)." >&2
        fail_bootstrap "role" "REVIEW_COMMIT cannot be set on a run with no subject (RUN_SUBJECT=none)"
        return 1
    fi

    AUDIT_CLAUDE_ARGS=(--add-dir "$audit_dir")
    echo "Run subject: none" >&2
}

# ---------------------------------------------------------------------------
# prepare_source_checkout <workspace_dir> <source_bundle>
#
# A run with no subject gets an empty workspace, or, when the Publisher left
# <source_bundle>, a checkout of SOURCE_COMMIT from the bundle's
# refs/foundry/source.  make_workspace_read_only then makes it read-only, after
# prepare_target_checkout has placed the target beside it.
#
# Fails closed: a bundle without a 40-hex SOURCE_COMMIT emits the
# bootstrap-failure sentinel (stage=role), and a git failure emits it at
# stage=source; both return non-zero.
# ---------------------------------------------------------------------------
prepare_source_checkout() {
    local workspace_dir="$1"
    local source_bundle="$2"

    mkdir -p "$workspace_dir"
    if [[ ! -e "$source_bundle" ]]; then
        echo "Source: none (the workspace is empty)" >&2
        return 0
    fi
    if [[ ! "${SOURCE_COMMIT:-}" =~ ^[0-9a-f]{40}$ ]]; then
        echo "ERROR: SOURCE_COMMIT '${SOURCE_COMMIT:-}' is not a 40-hex commit SHA; the source bundle cannot be checked out." >&2
        fail_bootstrap "role" "SOURCE_COMMIT is not a 40-hex commit SHA"
        return 1
    fi

    # Called as `|| exit 1`, so errexit and the ERR trap are off in here: each
    # step reports its own failure.
    if ! git -c init.defaultBranch=source init --quiet "$workspace_dir" \
        || ! git -C "$workspace_dir" fetch --quiet --no-tags "$source_bundle" refs/foundry/source:refs/foundry/source \
        || ! git -C "$workspace_dir" checkout --quiet --detach "$SOURCE_COMMIT"; then
        fail_bootstrap "source" "could not check out SOURCE_COMMIT $SOURCE_COMMIT from the source bundle"
        return 1
    fi
    echo "Source: $SOURCE_COMMIT (read-only)" >&2
}

# ---------------------------------------------------------------------------
# prepare_target_checkout <workspace_dir> <target_bundle>
#
# When the Publisher left <target_bundle> (the default branch of the repository
# a suggestion targets), checks its refs/foundry/target out, detached, at
# <workspace_dir>/target, beside the source checkout, and hides target/ from the
# source's git status.  Without the bundle it does nothing.
#
# Fails closed at stage=source, returning non-zero: an unreadable bundle, a git
# failure, or a source tree that already holds a target/ path, which the two
# trees would otherwise share.
# ---------------------------------------------------------------------------
prepare_target_checkout() {
    local workspace_dir="$1"
    local target_bundle="$2"
    local target_dir="$workspace_dir/target"

    if [[ ! -e "$target_bundle" ]]; then
        return 0
    fi
    if [[ -e "$target_dir" ]]; then
        echo "ERROR: the source checkout already holds $target_dir; the target cannot be placed there." >&2
        fail_bootstrap "source" "could not check out the target from the target bundle"
        return 1
    fi

    # Called as `|| exit 1`, so errexit and the ERR trap are off in here: each
    # step reports its own failure.
    if ! git -c init.defaultBranch=target init --quiet "$target_dir" \
        || ! git -C "$target_dir" fetch --quiet --no-tags "$target_bundle" refs/foundry/target:refs/foundry/target \
        || ! git -C "$target_dir" checkout --quiet --detach refs/foundry/target; then
        fail_bootstrap "source" "could not check out the target from the target bundle"
        return 1
    fi
    if [[ -d "$workspace_dir/.git" ]]; then
        if ! mkdir -p "$workspace_dir/.git/info" \
            || ! printf '/target/\n' >> "$workspace_dir/.git/info/exclude"; then
            fail_bootstrap "source" "could not check out the target from the target bundle"
            return 1
        fi
    fi
    echo "Target: $(git -C "$target_dir" rev-parse HEAD) at $target_dir (read-only)" >&2
}

# ---------------------------------------------------------------------------
# make_workspace_read_only <workspace_dir> <source_bundle> <target_bundle>
#
# Once the source and the target are checked out, makes the whole workspace
# read-only with chmod -R a-w, so nothing may write in it after: git's identity
# goes to ~/.gitconfig and claude's session state to ~/.claude, both outside it.
# An empty workspace (neither bundle) is left as it is.  A chmod failure emits
# the bootstrap-failure sentinel at stage=source and returns non-zero.
# ---------------------------------------------------------------------------
make_workspace_read_only() {
    local workspace_dir="$1"

    if [[ ! -e "$2" && ! -e "$3" ]]; then
        return 0
    fi
    if ! chmod -R a-w "$workspace_dir"; then
        fail_bootstrap "source" "could not make the source checkout read-only"
        return 1
    fi
}

# ---------------------------------------------------------------------------
# clear_docker_environment
#
# Unsets DOCKER_HOST and every TESTCONTAINERS_* variable, swept by prefix so newly
# introduced Testcontainers settings are covered too: no inherited ambient value
# reaches claude. The grep's no-match status is absorbed with `|| true` so the
# sweep is safe under set -e / pipefail.
# ---------------------------------------------------------------------------
clear_docker_environment() {
    unset DOCKER_HOST
    local _tc_name
    while IFS= read -r _tc_name; do
        unset "$_tc_name"
    done < <(compgen -e | grep '^TESTCONTAINERS_' || true)
}

# ---------------------------------------------------------------------------
# start_rootless_dockerd
#
# Starts rootless dockerd in the background and polls until its socket is ready.
# Exports DOCKER_HOST so subsequent commands (e.g. Testcontainers) can reach it, and
# TESTCONTAINERS_HOST_OVERRIDE=127.0.0.1 so they connect to published ports there.
# Is a no-op when dockerd-rootless.sh is not on PATH (non-Docker image builds).
#
# Tunable via env vars (defaults chosen for typical container cold-start):
#   DOCKER_RETRY_COUNT — number of readiness poll attempts  (default: 30)
#   DOCKER_RETRY_SLEEP — seconds between attempts           (default: 1)
# ---------------------------------------------------------------------------
start_rootless_dockerd() {
    # Swept first so no inherited value survives any exit path (success, no-dockerd, or
    # daemon failure/degraded mode). On success the function re-exports what it needs
    # below; on all other paths they stay unset.
    clear_docker_environment

    if ! command -v dockerd-rootless.sh > /dev/null 2>&1; then
        return 0
    fi

    local uid
    uid="$(id -u)"

    local retry_count="${DOCKER_RETRY_COUNT:-30}"
    # Validate retry_count: must be a non-negative integer no greater than 300
    [[ "$retry_count" =~ ^[0-9]+$ ]] && [ "$retry_count" -le 300 ] || retry_count=30

    local retry_sleep="${DOCKER_RETRY_SLEEP:-1}"
    # Validate retry_sleep: must be a non-negative integer no greater than 60
    [[ "$retry_sleep" =~ ^[0-9]+$ ]] && [ "$retry_sleep" -le 60 ] || retry_sleep=1

    # Derive the home directory from the OS passwd database rather than $HOME so that
    # neither XDG_RUNTIME_DIR nor HOME from the environment can redirect the runtime dir.
    # getent is OS-sourced and cannot be influenced by dispatcher-controlled env vars.
    # /run is root-owned; the unprivileged node user (uid 1000) cannot create dirs there,
    # so the runtime dir lives under the passwd-sourced home where node has write access.
    local _runtime_home
    _runtime_home="$(getent passwd "$(id -u)" | cut -d: -f6)"
    export XDG_RUNTIME_DIR="${_runtime_home}/.runtime"
    mkdir -p "$XDG_RUNTIME_DIR"
    chmod 700 "$XDG_RUNTIME_DIR"

    # Derive socket path from XDG_RUNTIME_DIR so it matches the actual runtime dir in use
    local socket="unix://${XDG_RUNTIME_DIR}/docker.sock"

    # Write daemon output into the runtime dir (owned by node) to avoid /tmp symlink attacks
    local daemon_log="${XDG_RUNTIME_DIR}/dockerd-rootless.log"

    echo "Starting rootless dockerd (uid=${uid}, socket=${socket})..." >&2

    # Launch daemon in background; capture PID so we can detect early exits
    dockerd-rootless.sh > "$daemon_log" 2>&1 &
    local daemon_pid=$!

    local attempt=0
    while [ "$attempt" -lt "$retry_count" ]; do
        # Poll daemon readiness — check the API, not just socket-file existence
        if docker -H "$socket" version > /dev/null 2>&1; then
            export DOCKER_HOST="$socket"
            # Testcontainers inside a container resolves the host to the default bridge
            # gateway (172.17.0.1), which under rootless dockerd lives in rootlesskit's network
            # namespace; published ports are forwarded only to the worker's own localhost, so
            # the gateway refuses connections (breaking Ryuk and every mapped-port client).
            # IPv4 loopback is pinned because the name localhost may resolve to ::1 first,
            # and clients without address fallback then fail against an IPv4-only forwarder.
            export TESTCONTAINERS_HOST_OVERRIDE=127.0.0.1
            # DOCKER_HOST is a unix:// URI. Testcontainers .NET (ResourceReaper / Ryuk) derives
            # the Docker socket bind-mount path from the scheme — when the scheme is "unix" it
            # extracts the absolute path from the URI, so no TESTCONTAINERS_DOCKER_SOCKET_OVERRIDE
            # is required. Ryuk therefore mounts the correct rootless-socket path automatically.
            # Source: UnixSocketMount in testcontainers-dotnet/Containers/ResourceReaper.cs
            echo "Rootless dockerd is ready (attempt $((attempt + 1))/${retry_count})" >&2
            return 0
        fi

        # Detect daemon crash before sleeping
        if ! kill -0 "$daemon_pid" 2>/dev/null; then
            echo "ERROR: dockerd-rootless.sh (pid ${daemon_pid}) exited unexpectedly. Log:" >&2
            cat "$daemon_log" >&2
            return 1
        fi

        attempt=$((attempt + 1))
        sleep "$retry_sleep"
    done

    echo "ERROR: Timed out waiting for rootless dockerd after ${retry_count} attempts (${retry_count}s). Log:" >&2
    cat "$daemon_log" >&2
    return 1
}

# ---------------------------------------------------------------------------
# Claude Code's Linux managed-settings path.  Settings here outrank user,
# project, local and --settings values, and their hooks cannot be removed or
# disabled from any other file (ADR 0086).
# ---------------------------------------------------------------------------
readonly MANAGED_SETTINGS_FILE=/etc/claude-code/managed-settings.json

# ---------------------------------------------------------------------------
# render_managed_settings <output_path>
#
# Renders Foundry's worker policy — $CLAUDE_SETTINGS_JSON (deny lists, model) —
# to <output_path>.  The parent directory is made mode 0755 and the file mode 0644:
# world-readable, because Claude Code starts without a managed source it cannot
# read, so a root-only file would silently drop the policy.  When run as root
# (production) both are chowned root:root, so the unprivileged worker can read
# but never write, chmod or replace them.
#
# Fails closed: an empty, missing or non-object $CLAUDE_SETTINGS_JSON emits
# the bootstrap-failure sentinel (stage=managed-settings) and returns non-zero.
# ---------------------------------------------------------------------------
render_managed_settings() {
    local output_path="$1"
    local output_dir
    output_dir="$(dirname "$output_path")"

    local settings_json="${CLAUDE_SETTINGS_JSON:-}"
    if [[ -z "$settings_json" ]]; then
        echo "ERROR: CLAUDE_SETTINGS_JSON is empty or missing; refusing to start a worker without its managed settings." >&2
        fail_bootstrap "managed-settings" "CLAUDE_SETTINGS_JSON is empty or missing; the worker policy cannot be rendered"
        return 1
    fi

    if ! command -v jq > /dev/null 2>&1; then
        fail_bootstrap "managed-settings" "jq is not installed; cannot render $output_path"
        return 1
    fi

    if ! printf '%s' "$settings_json" | jq -e 'type == "object"' > /dev/null 2>&1; then
        echo "ERROR: CLAUDE_SETTINGS_JSON is not a JSON object." >&2
        fail_bootstrap "managed-settings" "CLAUDE_SETTINGS_JSON is not a JSON object; the worker policy cannot be rendered"
        return 1
    fi

    # allowManagedHooksOnly would also block the target repository's own hooks; managed hooks
    # are tamper-proof without it, so it is never carried into the managed file.
    if ! settings_json="$(printf '%s' "$settings_json" | jq 'del(.allowManagedHooksOnly)')"; then
        fail_bootstrap "managed-settings" "could not render $output_path"
        return 1
    fi

    local is_root=false
    [[ "$(id -u)" -eq 0 ]] && is_root=true

    if ! mkdir -p "$output_dir" || ! chmod 0755 "$output_dir" \
        || { $is_root && ! chown 0:0 "$output_dir"; }; then
        fail_bootstrap "managed-settings" "could not create $output_dir"
        return 1
    fi

    # Write via a temp file in the same directory and atomically rename it into place.
    local settings_tmp
    if ! settings_tmp="$(mktemp "${output_dir}/.managed-settings.XXXXXX")"; then
        fail_bootstrap "managed-settings" "could not create a temp file in $output_dir"
        return 1
    fi
    if ! printf '%s\n' "$settings_json" > "$settings_tmp" \
        || ! chmod 0644 "$settings_tmp" \
        || { $is_root && ! chown 0:0 "$settings_tmp"; } \
        || ! mv -f "$settings_tmp" "$output_path"; then
        rm -f "$settings_tmp"
        fail_bootstrap "managed-settings" "could not write $output_path"
        return 1
    fi

    echo "Managed settings rendered to $output_path" >&2
}

# ---------------------------------------------------------------------------
# verify_managed_settings <path>
#
# Non-root invariant: <path> must exist, be owned by uid 0 and carry no group
# or other write bit.  Otherwise emits the bootstrap-failure sentinel
# (stage=managed-settings) and returns non-zero — this catches a container
# started directly as a non-root user (e.g. `--user node`) or from a stale
# image that skipped the root render phase.
# ---------------------------------------------------------------------------
verify_managed_settings() {
    local path="$1"
    local rebuild_hint="rebuild the worker image (docker build -t foundry-worker:local workers/) and start it as root so the entrypoint can render the managed settings"

    local stat_out
    if ! stat_out="$(stat -L -c '%u %a' -- "$path" 2> /dev/null)" || [[ -z "$stat_out" ]]; then
        echo "ERROR: managed settings file $path is missing." >&2
        fail_bootstrap "managed-settings" "managed settings file $path is missing; $rebuild_hint"
        return 1
    fi

    local owner mode
    read -r owner mode <<< "$stat_out"
    if [[ "$owner" != "0" ]]; then
        echo "ERROR: managed settings file $path is owned by uid $owner, not root." >&2
        fail_bootstrap "managed-settings" "managed settings file $path is not owned by root (uid $owner); $rebuild_hint"
        return 1
    fi
    if [[ ! "$mode" =~ ^[0-7]+$ ]] || (( (8#$mode & 8#022) != 0 )); then
        echo "ERROR: managed settings file $path has mode $mode; it must not be group- or other-writable." >&2
        fail_bootstrap "managed-settings" "managed settings file $path is group- or other-writable (mode $mode); $rebuild_hint"
        return 1
    fi
}

# ---------------------------------------------------------------------------
# Root phase: render the managed settings, then drop to node.
#
# The image starts as root only so this phase can write the root-owned managed
# file.  Nothing else — clone, dockerd, claude — runs as root: the script
# re-executes itself as node with no inheritable capabilities.  Foundry starts the
# container with every capability dropped except SETUID/SETGID for this drop
# (ADR 0088); the bounding set is not narrowed further here because a Docker-
# enabled worker's setuid newuidmap/newgidmap need the extra capabilities its
# run spec adds back.  The root filesystem is read-only, so the managed file is
# written to the root-owned tmpfs Foundry mounts at /etc/claude-code.
# ---------------------------------------------------------------------------
if [[ "$(id -u)" -eq 0 ]]; then
    render_managed_settings "$MANAGED_SETTINGS_FILE" || exit 1
    unset CLAUDE_SETTINGS_JSON
    # Docker derives HOME from the starting user (root); point it, and the
    # login names, at node's passwd entry so ~ resolves as before.
    _node_home="$(getent passwd node | cut -d: -f6)"
    export HOME="${_node_home:-/home/node}" USER=node LOGNAME=node
    unset _node_home
    exec setpriv --reuid=node --regid=node --init-groups --inh-caps=-all "$0" "$@"
fi

# on_exit — removes the run's temp directory, then writes the end line as the
# last stderr line and keeps the exit status.  Foundry reads a 255 exit without
# the end line as a host or Docker stop that cut the container off, so every
# end of the non-root phase must write it; bash keeps one EXIT handler, so the
# cleanup lives here too.
# shellcheck disable=SC2329 # invoked by the EXIT trap below.
on_exit() {
    local status=$?
    rm -rf "${CLAUDE_TMP_DIR:-}" || true
    echo "FOUNDRY_ENTRYPOINT_END status=$status" >&2
    exit "$status"
}
trap on_exit EXIT

# Non-root phase: before any other work, prove the root phase ran.
verify_managed_settings "$MANAGED_SETTINGS_FILE" || exit 1

# Foundry no longer writes user settings.  Remove any left over (the config dir
# is container-local, but a custom CLAUDE_CONFIG_DIR may point elsewhere) so
# settings injected there never outlive the next worker start.
if ! rm -f ~/.claude/settings.json || { [[ -n "${CLAUDE_CONFIG_DIR:-}" ]] && ! rm -f "${CLAUDE_CONFIG_DIR}/settings.json"; }; then
    fail_bootstrap "managed-settings" "could not remove the stale user settings file ~/.claude/settings.json"
    exit 1
fi

# Required environment variables
# Valid auth: EITHER ANTHROPIC_API_KEY (API-key mode) OR a credential file in the
# CLI's credential store (OAuth volume mode, written by claude /login).  The CLI
# resolves that store from CLAUDE_SECURESTORAGE_CONFIG_DIR, falling back to
# CLAUDE_CONFIG_DIR.  Foundry sets only the former: the shared credential volume
# holds just the credentials, while the Claude config dir (~/.claude) stays
# container-local so one worker cannot plant CLAUDE.md, skills, agents, commands
# or settings that another worker loads (ADR 0090).
_cred_dir="${CLAUDE_SECURESTORAGE_CONFIG_DIR:-${CLAUDE_CONFIG_DIR:-}}"
if [[ -z "${ANTHROPIC_API_KEY:-}" ]] && [[ -z "$_cred_dir" || ! -f "$_cred_dir/.credentials.json" ]]; then
    echo "Authentication required: set ANTHROPIC_API_KEY (API-key mode) or mount a credentials file at \$CLAUDE_SECURESTORAGE_CONFIG_DIR/.credentials.json (OAuth mode)" >&2
    exit 1
fi
unset _cred_dir
# RUN_SUBJECT=none marks a run with no issue and no repository clone (the
# retrospective); any other value, or none, is a run on an issue.
if [[ "${RUN_SUBJECT:-}" == "none" ]]; then
    readonly RUN_HAS_NO_SUBJECT=true
else
    readonly RUN_HAS_NO_SUBJECT=false
    : "${CLONE_URL:?CLONE_URL is required}"
    : "${ISSUE_NUMBER:?ISSUE_NUMBER is required}"
fi
: "${WORKER_PROMPT:?WORKER_PROMPT is required}"
: "${WORKER_ROLE:?WORKER_ROLE is required}"
: "${WORKER_CAPABILITY:?WORKER_CAPABILITY is required}"

# No worker holds a provider credential, for any capability (ADR 0100): Foundry
# sets none, and any that leaked into the environment is dropped here so neither
# claude nor a repository build script it starts can push or call the provider.
unset GH_TOKEN GITLAB_TOKEN GIT_PAT

prepare_package_sources || exit 1

# Resolve the run's role plugins before any clone work so a role this image
# does not carry fails fast at stage=role.  The roles directory is baked into the
# image (ADR 0095); FOUNDRY_ROLES_DIR only redirects it for the bats suite.
readonly WORKER_ROLES_DIR="${FOUNDRY_ROLES_DIR:-/opt/foundry/roles}"

# The repository is always cloned to /workspace in the container; FOUNDRY_WORKSPACE_DIR
# only redirects the root for the bats suite, which also runs inside a live worker.
readonly WORKSPACE_DIR="${FOUNDRY_WORKSPACE_DIR:-/workspace}"
prepare_role_plugins "$WORKER_ROLES_DIR" "$WORKER_ROLE" || exit 1
prepare_role_verdict_schema "$WORKER_ROLES_DIR" "$WORKER_ROLE" || exit 1
prepare_capability_profile "$WORKER_CAPABILITY" || exit 1

# The worker holds no provider credential (ADR 0100): the Publisher fetched the
# repository before this container started and left it as a git bundle on the
# run's Hand-off volume, which is cloned here.  FOUNDRY_HANDOFF_DIR only
# redirects the volume's mount point for the bats suite.
readonly HANDOFF_DIR="${FOUNDRY_HANDOFF_DIR:-/handoff}"
# Foundry uploads the system prompt as a file rather than an env var or argv, so
# no process command line carries issue text an agent's `ps | grep` could match
# (ADR 0138).  There is no fallback: a missing file means Foundry and the image
# disagree on how the prompt travels.
readonly SYSTEM_PROMPT_FILE="$HANDOFF_DIR/in/system-prompt.md"
if [[ ! -s "$SYSTEM_PROMPT_FILE" ]]; then
    fail_bootstrap "system-prompt" "system prompt file $SYSTEM_PROMPT_FILE is missing or empty; rebuild the worker image"
    exit 1
fi
readonly BASE_BUNDLE="$HANDOFF_DIR/in/base.bundle"
# A run with no subject reads its input from in/audit and, when the Publisher
# could bundle them, the source from in/source.bundle and a target repository's
# default branch from in/target.bundle.
readonly AUDIT_DIR="$HANDOFF_DIR/in/audit"
readonly SOURCE_BUNDLE="$HANDOFF_DIR/in/source.bundle"
readonly TARGET_BUNDLE="$HANDOFF_DIR/in/target.bundle"
prepare_no_subject_inputs "$WORKER_CAPABILITY" "$AUDIT_DIR" || exit 1
prepare_review_inputs "$WORKER_CAPABILITY" "$HANDOFF_DIR/in/review" || exit 1
prepare_image_inputs "$WORKER_CAPABILITY" "$HANDOFF_DIR/in/images"

# Arm the bootstrap ERR trap before the first bootstrap step.
# Each step updates BOOTSTRAP_STAGE so the trap reports the correct stage.
# The trap is disarmed before start_rootless_dockerd — failures there are
# out of scope for bootstrap classification (see issue #221).
BOOTSTRAP_STAGE="clone"
trap 'fail_bootstrap "$BOOTSTRAP_STAGE" "bootstrap failed at stage $BOOTSTRAP_STAGE"' ERR

if [[ "$RUN_HAS_NO_SUBJECT" == true ]]; then
    if [[ ! -d "$AUDIT_DIR" ]]; then
        echo "ERROR: the audit input $AUDIT_DIR is missing; the Publisher did not prepare this run." >&2
        fail_bootstrap "clone" "the audit input $AUDIT_DIR is missing"
        exit 1
    fi
    prepare_source_checkout "$WORKSPACE_DIR" "$SOURCE_BUNDLE" || exit 1
    prepare_target_checkout "$WORKSPACE_DIR" "$TARGET_BUNDLE" || exit 1
    make_workspace_read_only "$WORKSPACE_DIR" "$SOURCE_BUNDLE" "$TARGET_BUNDLE" || exit 1
    cd "$WORKSPACE_DIR"
else
    if [[ ! -r "$BASE_BUNDLE" ]]; then
        echo "ERROR: the base bundle $BASE_BUNDLE is missing; the Publisher did not prepare this run." >&2
        fail_bootstrap "clone" "the base bundle $BASE_BUNDLE is missing"
        exit 1
    fi

    # The bundle's HEAD is the default branch, so the clone checks it out.  origin
    # is then pointed at the credential-less clone URL, and origin/HEAD at the
    # default branch, so `git merge origin/HEAD` works without a fetch.
    git clone --quiet "$BASE_BUNDLE" "$WORKSPACE_DIR"
    DEFAULT_BRANCH="$(git -C "$WORKSPACE_DIR" symbolic-ref --short HEAD)"
    git -C "$WORKSPACE_DIR" remote set-url origin "$CLONE_URL"
    git -C "$WORKSPACE_DIR" remote set-head origin "$DEFAULT_BRANCH"

    cd "$WORKSPACE_DIR"

    # A review run reads the reviewed commit, never a branch: the bundle carries it
    # only as refs/foundry/review, which a clone does not copy, so it is fetched
    # from the bundle before the detached checkout.  BRANCH_NAME is unset for a
    # restricted run, so the branch step below does nothing.
    if [[ -n "${REVIEW_COMMIT:-}" ]]; then
        BOOTSTRAP_STAGE="review"
        git fetch --quiet "$BASE_BUNDLE" refs/foundry/review
        git checkout --quiet --detach "$REVIEW_COMMIT"
    fi
fi

BOOTSTRAP_STAGE="branch"
if [[ -n "${BRANCH_NAME:-}" ]]; then
    if [[ ! "$BRANCH_NAME" =~ ^[a-zA-Z0-9_/.-]+$ ]]; then
        echo "ERROR: BRANCH_NAME contains invalid characters: $BRANCH_NAME" >&2
        fail_bootstrap "branch" "invalid BRANCH_NAME characters"
        exit 1
    fi
    git switch -- "$BRANCH_NAME" || git switch -c "$BRANCH_NAME"
fi

# A fixed identity leaves the agent nothing to invent when it commits: without
# one it improvised a Claude persona and credited Claude in trailers and PR text.
# --global writes ~/.gitconfig, which lives on the writable /home/node volume.
BOOTSTRAP_STAGE="git-identity"
git config --global user.name "Foundry Worker"
git config --global user.email foundry-worker@foundry.invalid
# The agent catches the branch up by rebase (ADR 0101); without a terminal, `git rebase --continue`
# would wait forever on the editor it opens for each commit message.
export GIT_EDITOR=true

# Disarm the bootstrap ERR trap — failures beyond this point (rootless-dockerd
# startup, claude invocation) are out of scope for bootstrap classification.
trap - ERR

# Report the toolchain this container has (ADR 0109) on one FOUNDRY_TOOLCHAIN stderr line, which
# Foundry stores on the run.  The report is informational: a missing or failing script only loses
# the line, never the run.  FOUNDRY_TOOLCHAIN_SCRIPT only redirects the script for the bats suite.
readonly TOOLCHAIN_SCRIPT="${FOUNDRY_TOOLCHAIN_SCRIPT:-/opt/foundry/toolchain.sh}"
if [[ ! -x "$TOOLCHAIN_SCRIPT" ]]; then
    echo "Toolchain: not reported ($TOOLCHAIN_SCRIPT is missing)" >&2
elif ! "$TOOLCHAIN_SCRIPT" >&2; then
    echo "Toolchain: not reported ($TOOLCHAIN_SCRIPT failed)" >&2
fi

# Only a profile that can run commands gets the daemon (ADR 0098), and only when the
# operator enabled nested Docker (ADR 0110); any other run skips it silently, with the
# inherited Docker environment still swept.
if [[ "$CAPABILITY_USES_DOCKER" != true ]]; then
    clear_docker_environment
elif ! start_rootless_dockerd; then
    echo "WARNING: rootless dockerd unavailable; continuing in degraded mode (unit tests only, no Docker daemon). DOCKER_HOST left unset; integration tests will execute where a daemon exists (CI / native-Linux host)." >&2
    echo "FOUNDRY_DOCKER_UNAVAILABLE detail=rootless dockerd failed to start" >&2
fi

# ---------------------------------------------------------------------------
# is_transient_api_error <stream_json_output>
#
# Returns 0 (true) when the captured claude stream-json output classifies as a
# transient API error, 1 (false) otherwise.
#
# Mirrors ContainerOutputParser.IsTransientApiError in C# — the detection
# criteria MUST stay in sync between here and that class.
#
# Classification inspects only the LAST result event — the last JSON line
# (first non-space character '{') carrying "type":"result" — matching
# ExtractLastResultLine in C#.  Every other stream-json event (assistant,
# user, system, ...) and earlier lines that happen to contain 5xx statuses or
# error phrases do NOT trigger a resume.
#
# Transient when EITHER:
#   - api_error_status is in the 500–599 range (numeric or string), OR
#   - is_error is true AND the result line contains one of these phrases:
#       "API Error: Connection closed mid-response"
#       "API Error: 529 Overloaded"
#
# Note: the phrase check runs against the whole result line rather than just
# the "result" field value (a minor widening vs C# which extracts only the
# result string).  This is benign: both phrases are API Error messages that
# only appear inside the result field in practice.
# ---------------------------------------------------------------------------
is_transient_api_error() {
    local output="$1"

    # Extract the last result event line — mirrors the last result event Parse reads in
    # ContainerOutputParser.cs.  The "type" key is not necessarily first in
    # the object, so match it anywhere on a line that starts with '{'.
    local last_json_line
    last_json_line="$(printf '%s\n' "$output" | grep -E '^[[:space:]]*\{' | grep -E '"type":[[:space:]]*"result"' | tail -n 1)"

    # No result event found — cannot be a transient API error.
    if [[ -z "$last_json_line" ]]; then
        return 1
    fi

    # Extract api_error_status value from the result line (numeric or quoted numeric)
    local status_raw
    status_raw="$(printf '%s' "$last_json_line" | grep -o '"api_error_status":[[:space:]]*[0-9"]*' | grep -o '[0-9]\{3,\}' | head -1)"

    if [[ -n "$status_raw" ]] && [ "$status_raw" -ge 500 ] 2>/dev/null && [ "$status_raw" -le 599 ] 2>/dev/null; then
        return 0
    fi

    # Check is_error flag (true) combined with known transient phrases
    if printf '%s' "$last_json_line" | grep -q '"is_error":[[:space:]]*true'; then
        if printf '%s' "$last_json_line" | grep -qF 'API Error: Connection closed mid-response'; then
            return 0
        fi
        if printf '%s' "$last_json_line" | grep -qF 'API Error: 529 Overloaded'; then
            return 0
        fi
    fi

    return 1
}

restore_dotnet_tools "$WORKSPACE_DIR"
install_playwright_dotnet_browser "$WORKSPACE_DIR"

# Restore the repo and decide on the C# LSP plugin immediately before claude
# starts, after every bootstrap step, so the repo-controlled MSBuild evaluation
# sees exactly the environment the agent sees.
readonly CSHARP_LSP_RESTORE_TIMEOUT_SECONDS=300
readonly CSHARP_LSP_PLUGIN_DIR=/opt/claude-plugins/csharp-lsp
if [[ "$RUN_HAS_NO_SUBJECT" == true ]]; then
    # A restore writes obj/ folders, which the read-only source checkout refuses.
    CSHARP_LSP_PLUGIN_ARGS=()
    echo "C# LSP: disabled (read-only workspace)" >&2
elif [[ "${WORKER_CODE_INTELLIGENCE:-true}" == false ]]; then
    # Foundry sets this from WorkerRole.LoadsCodeIntelligence; an older Foundry
    # sets nothing, which keeps the restore.
    CSHARP_LSP_PLUGIN_ARGS=()
    echo "C# LSP: disabled (role declares no code intelligence)" >&2
else
    prepare_csharp_lsp "$WORKSPACE_DIR" || exit 1
fi

# The language plugins (ADR 0135) are decided from the same project-file discovery;
# the Language Rules themselves reach the run through the shared plugin's hook.
# FOUNDRY_LANGUAGES_DIR only redirects the baked folder for the bats suite.
readonly WORKER_LANGUAGES_DIR="${FOUNDRY_LANGUAGES_DIR:-/opt/foundry/languages}"
prepare_language_plugins "$WORKER_LANGUAGES_DIR" "$WORKSPACE_DIR"

# ---------------------------------------------------------------------------
# Run bundle (ADR 0100, ADR 0101)
#
# The worker holds no provider credential, so it never pushes.  When claude
# exits — or the container is stopped with SIGTERM — finalize_run commits any
# uncommitted non-ignored changes and writes the run's commits to
# $HANDOFF_DIR/out/run.bundle, which the Publisher pushes.  Only runs with a
# branch (full-capability implement runs) do this; restricted runs have none.
# While claude runs, checkpoints (below) keep a recent bundle there for a run
# that never reaches finalize_run.
#
# Nothing here may change the run's exit status: every problem is a warning
# on stderr and the entrypoint still exits with claude's status.
# ---------------------------------------------------------------------------
readonly SWEEP_COMMIT_MESSAGE="wip: uncommitted changes at run end"

# workspace_git <args...> — git in the workspace with the repository's hooks
# and commit signing off, so agent-written configuration cannot block the sweep.
workspace_git() {
    git -C "$WORKSPACE_DIR" -c core.hooksPath=/dev/null -c commit.gpgSign=false "$@"
}

# sweep_work_tree — when the work tree is dirty, commits every tracked change
# and untracked non-ignored file (git add -A honours .gitignore) as one commit.
sweep_work_tree() {
    local porcelain
    if ! porcelain="$(workspace_git status --porcelain)"; then
        echo "WARNING: could not read the work tree status; no sweep commit made" >&2
        return 1
    fi
    if [[ -z "$porcelain" ]]; then
        return 0
    fi
    if ! workspace_git add -A >&2 \
        || ! workspace_git -c user.name="Foundry Worker" -c user.email=foundry-worker@foundry.invalid \
            commit --quiet --no-verify -m "$SWEEP_COMMIT_MESSAGE" >&2; then
        echo "WARNING: could not commit the uncommitted changes at run end; they are not in the run bundle" >&2
        return 1
    fi
    echo "Swept uncommitted changes into one commit" >&2
}

# run_range_exclusions — sets RUN_RANGE_EXCLUSIONS to the refs a Run bundle
# excludes: origin/<branch> when the base bundle carried the branch, then
# origin/HEAD.  Excluding origin/HEAD keeps every default-branch commit the run
# merged or rebased onto out of the bundle.
run_range_exclusions() {
    RUN_RANGE_EXCLUSIONS=()
    if workspace_git rev-parse --verify --quiet "refs/remotes/origin/${BRANCH_NAME}^{commit}" > /dev/null; then
        RUN_RANGE_EXCLUSIONS+=("refs/remotes/origin/$BRANCH_NAME")
    fi
    RUN_RANGE_EXCLUSIONS+=(refs/remotes/origin/HEAD)
}

# replace_run_bundle <range...> — writes a bundle of <range> to
# $HANDOFF_DIR/out/run.bundle so that a reader sees the old bundle or the new
# one, never a partial one, also after a power loss: written beside its final
# name, flushed, renamed over it, then the directory flushed (rename(2) is
# atomic within one file system, but only a synced directory makes it durable).
# World-readable, because the Publisher runs as another user.  Prints nothing of
# its own; on failure the temp file is removed and the old bundle stays.
replace_run_bundle() {
    local out_dir="$HANDOFF_DIR/out"
    local bundle_tmp
    mkdir -p "$out_dir" 2> /dev/null || true
    bundle_tmp="$(mktemp "$out_dir/.run.bundle.XXXXXX")" || return 1
    if ! workspace_git bundle create --quiet "$bundle_tmp" "$@" >&2 \
        || ! chmod 0644 "$bundle_tmp" \
        || ! sync "$bundle_tmp" \
        || ! mv -f "$bundle_tmp" "$out_dir/run.bundle"; then
        rm -f "$bundle_tmp"
        return 1
    fi
    # The new bundle is in place; a failed flush leaves nothing to roll back.
    sync "$out_dir" 2> /dev/null || true
}

# write_run_bundle — writes $HANDOFF_DIR/out/run.bundle holding exactly the Run
# commits: HEAD --not origin/<branch> origin/HEAD, or HEAD --not origin/HEAD for
# a Fresh run whose branch is not in the base bundle.  It replaces any
# checkpoint.  No bundle is written (and any stale one is removed) when the
# range is empty.
write_run_bundle() {
    local out_dir="$HANDOFF_DIR/out"
    local bundle="$out_dir/run.bundle"

    mkdir -p "$out_dir" 2> /dev/null || true
    if [[ ! -d "$out_dir" || ! -w "$out_dir" ]]; then
        echo "WARNING: $out_dir is missing or not writable; no run bundle written" >&2
        return 1
    fi
    if ! rm -f "$bundle"; then
        echo "WARNING: could not remove a stale $bundle; no run bundle written" >&2
        return 1
    fi

    run_range_exclusions
    local range=(HEAD --not "${RUN_RANGE_EXCLUSIONS[@]}")

    local count
    if ! count="$(workspace_git rev-list --count "${range[@]}")" || [[ ! "$count" =~ ^[0-9]+$ ]]; then
        echo "WARNING: could not count the run's commits; no run bundle written" >&2
        return 1
    fi
    if (( count == 0 )); then
        echo "Run bundle: none (no run commits)" >&2
        return 0
    fi

    if ! replace_run_bundle "${range[@]}"; then
        echo "WARNING: writing the run bundle failed; no run bundle written" >&2
        return 1
    fi
    echo "Run bundle: ${count} commit(s)" >&2
}

# ---------------------------------------------------------------------------
# Checkpoints.  A hard kill (OOM, SIGKILL, a host crash) never reaches
# finalize_run, so while claude runs a background loop rewrites out/run.bundle
# every CHECKPOINT_INTERVAL_SECONDS from a snapshot of the work tree.  The
# snapshot goes through a copy of the index and a commit no branch points at,
# so the agent's HEAD, branch, index and work tree are never touched.  Its tip
# is refs/foundry/checkpoint, which the Publisher takes as a bundle's single
# tip.  finalize_run's bundle replaces the checkpoint at a normal end.
# ---------------------------------------------------------------------------
readonly CHECKPOINT_REF="refs/foundry/checkpoint"
readonly CHECKPOINT_COMMIT_MESSAGE="wip: checkpoint of an unfinished run"
readonly CHECKPOINT_INTERVAL_SECONDS="${FOUNDRY_CHECKPOINT_INTERVAL_SECONDS:-600}"
CHECKPOINT_LOOP_PID=""

# workspace_operation_in_progress <git_dir> — true while a rebase, merge,
# cherry-pick or revert is half done, when the work tree may hold conflict
# markers and HEAD may not be on the run's branch.
workspace_operation_in_progress() {
    local git_dir="$1" marker
    for marker in rebase-merge rebase-apply MERGE_HEAD CHERRY_PICK_HEAD REVERT_HEAD; do
        if [[ -e "$git_dir/$marker" ]]; then
            return 0
        fi
    done
    return 1
}

# write_checkpoint — snapshots the work tree onto $CHECKPOINT_REF and writes it
# as out/run.bundle.  Skipped, leaving the previous bundle, during a rebase,
# merge or cherry-pick, when the range has no commits and the tree is clean, or
# when nothing changed since the last checkpoint.  A failing step prints one
# warning and returns 1, leaving the previous bundle and checkpoint ref.
write_checkpoint() {
    local git_dir
    if ! git_dir="$(workspace_git rev-parse --absolute-git-dir 2> /dev/null)"; then
        echo "WARNING: checkpoint skipped: could not find the workspace's git directory" >&2
        return 1
    fi
    if workspace_operation_in_progress "$git_dir"; then
        echo "Checkpoint: skipped (a rebase, merge or cherry-pick is in progress)" >&2
        return 0
    fi

    local head head_tree
    if ! head="$(workspace_git rev-parse --verify --quiet 'HEAD^{commit}')" \
        || ! head_tree="$(workspace_git rev-parse --verify --quiet 'HEAD^{tree}')"; then
        echo "WARNING: checkpoint skipped: could not read HEAD" >&2
        return 1
    fi

    # git writes its index through a lock file and a rename, so the copy is the
    # old index or the new one.  git add on the copy rehashes only changed files.
    local index_copy="$CLAUDE_TMP_DIR/checkpoint-index" tree
    rm -f "$index_copy"
    if [[ -e "$git_dir/index" ]] && ! cp "$git_dir/index" "$index_copy" 2> /dev/null; then
        echo "WARNING: checkpoint skipped: could not copy the index" >&2
        return 1
    fi
    if ! GIT_INDEX_FILE="$index_copy" workspace_git add -A > /dev/null 2>&1 \
        || ! tree="$(GIT_INDEX_FILE="$index_copy" workspace_git write-tree 2> /dev/null)"; then
        rm -f "$index_copy"
        echo "WARNING: checkpoint skipped: could not snapshot the work tree" >&2
        return 1
    fi
    rm -f "$index_copy"

    local previous=""
    previous="$(workspace_git rev-parse --verify --quiet "${CHECKPOINT_REF}^{commit}")" || previous=""

    local tip
    if [[ "$tree" == "$head_tree" ]]; then
        if [[ "$previous" == "$head" ]]; then
            echo "Checkpoint: skipped (no change since the last checkpoint)" >&2
            return 0
        fi
        tip="$head"
    else
        # Commit ids differ on every commit-tree (timestamps), so the snapshot is
        # compared by its tree and parent.
        if [[ -n "$previous" ]] \
            && [[ "$(workspace_git rev-parse --verify --quiet "${previous}^{tree}")" == "$tree" ]] \
            && [[ "$(workspace_git rev-parse --verify --quiet "${previous}^1")" == "$head" ]]; then
            echo "Checkpoint: skipped (no change since the last checkpoint)" >&2
            return 0
        fi
        if ! tip="$(workspace_git -c user.name="Foundry Worker" -c user.email=foundry-worker@foundry.invalid \
            commit-tree "$tree" -p "$head" -m "$CHECKPOINT_COMMIT_MESSAGE" 2> /dev/null)"; then
            echo "WARNING: checkpoint skipped: could not commit the snapshot" >&2
            return 1
        fi
    fi

    run_range_exclusions
    local count
    if ! count="$(workspace_git rev-list --count "$tip" --not "${RUN_RANGE_EXCLUSIONS[@]}" 2> /dev/null)" \
        || [[ ! "$count" =~ ^[0-9]+$ ]]; then
        echo "WARNING: checkpoint skipped: could not count the run's commits" >&2
        return 1
    fi
    if (( count == 0 )); then
        echo "Checkpoint: skipped (no run commits)" >&2
        return 0
    fi

    if ! workspace_git update-ref "$CHECKPOINT_REF" "$tip" 2> /dev/null; then
        echo "WARNING: checkpoint skipped: could not update $CHECKPOINT_REF" >&2
        return 1
    fi
    if ! replace_run_bundle "$CHECKPOINT_REF" --not "${RUN_RANGE_EXCLUSIONS[@]}" 2> /dev/null; then
        # Put the ref back, so the next checkpoint does not take this unwritten
        # snapshot for the bundle on disk and skip.
        if [[ -n "$previous" ]]; then
            workspace_git update-ref "$CHECKPOINT_REF" "$previous" 2> /dev/null || true
        else
            workspace_git update-ref -d "$CHECKPOINT_REF" 2> /dev/null || true
        fi
        echo "WARNING: checkpoint skipped: writing the checkpoint bundle failed; the previous bundle stays" >&2
        return 1
    fi
    echo "Checkpoint: ${count} commit(s)" >&2
}

# start_checkpoint_loop — for a run with a branch, writes a checkpoint every
# CHECKPOINT_INTERVAL_SECONDS in the background.  Sets CHECKPOINT_LOOP_PID.  A
# TERM ends its sleep at once, but lets a checkpoint being written finish, so no
# half-written temp file or moved ref is left for finalize_run.
start_checkpoint_loop() {
    if [[ -z "${BRANCH_NAME:-}" ]]; then
        return 0
    fi
    (
        stopping=""
        sleeper=""
        trap 'stopping=yes; kill "${sleeper:-}" 2> /dev/null || true' TERM
        while [[ -z "$stopping" ]]; do
            sleep "$CHECKPOINT_INTERVAL_SECONDS" &
            sleeper=$!
            # A TERM that came before $! was set found no sleep to kill.
            if [[ -n "$stopping" ]]; then
                kill "$sleeper" 2> /dev/null || true
                break
            fi
            wait "$sleeper" || true
            sleeper=""
            if [[ -n "$stopping" ]]; then
                break
            fi
            write_checkpoint || true
        done
        exit 0
    ) &
    CHECKPOINT_LOOP_PID=$!
}

# end_checkpoint_loop — stops the checkpoint loop and waits for it, so
# finalize_run never races a checkpoint.
end_checkpoint_loop() {
    [[ -n "$CHECKPOINT_LOOP_PID" ]] || return 0
    kill -TERM "$CHECKPOINT_LOOP_PID" 2> /dev/null || true
    wait "$CHECKPOINT_LOOP_PID" 2> /dev/null || true
    CHECKPOINT_LOOP_PID=""
}

# finalize_run — the sweep then the bundle, for runs with a branch only.
finalize_run() {
    if [[ -z "${BRANCH_NAME:-}" ]]; then
        return 0
    fi
    sweep_work_tree || true
    write_run_bundle || true
}

# ---------------------------------------------------------------------------
# Invoke claude in headless stream-json mode.  stream-json emits one event per
# line as the run progresses, so stdout goes through a FIFO to a line reader
# (watch_claude_output) that copies each line to the container log as it is
# produced and to CLAUDE_OUTPUT_FILE for transient-error classification.
# stderr streams through live.  --verbose is mandatory: the CLI rejects
# stream-json with --print unless --verbose is also set.  When the role has a
# verdict schema, --json-schema (VERDICT_SCHEMA_ARGS) makes the result event
# carry the role's verdict as structured_output (ADR 0094).
#
# Post-result idle stop (#945): claude -p does not exit after its result event
# while a background task it started (a Bash command, a Monitor watch, a
# background subagent) is still running, and such a task may never end.  So
# once the reader sees a result event followed by no stdout line for
# CLAUDE_POST_RESULT_IDLE_SECONDS, it stops claude's process group (TERM, then
# KILL after CLAUDE_STOP_TIMEOUT_SECONDS) and the run exits with the status the
# LAST result reports: 0 for "is_error": false, otherwise 1.  RunVerdictReader
# reads the verdict from the newest result that carries a structured_output.  Any later stream line (a
# finished background task starting a new turn) cancels the timer; only the
# next result starts it again.  A run that never writes a result is left to
# Foundry's TimeoutMinutes.  claude runs in its own process group (setsid) so
# the stop reaches its background tasks too, and the reader drains the FIFO
# before the run is finalized, so the sweep never races a leftover task.
#
# claude runs in the background and the shell waits on it, so the SIGTERM trap
# (docker stop at a timeout or cancel) runs while claude is still alive: it
# forwards TERM to claude, waits for it (bounded by CLAUDE_STOP_TIMEOUT_SECONDS,
# then KILL), sweeps and bundles, and exits 143.  Otherwise the exit status is
# claude's own, read from `wait` on its PID rather than from a pipeline, unless
# the idle stop decided it.
#
# If the first run classifies as a transient API error (mirrors
# ContainerOutputParser.IsTransientApiError), resume the interrupted session
# ONCE via "claude -c" with the same output flags before giving up.  The
# resume's result event becomes the last result in the log — if it also fails
# transiently, Foundry's outer retry bound (#368) still applies.  The resume
# gets its own idle stop.
# ---------------------------------------------------------------------------
# The turn budget is a cost breaker for a runaway run; the transient-error resume
# gets the same budget, so both read it from here (#798).
readonly CLAUDE_MAX_TURNS=300
# How long a stopped claude gets to exit before it is killed, leaving the rest of
# the container's stop grace period for the sweep and the bundle.
readonly CLAUDE_STOP_TIMEOUT_SECONDS="${FOUNDRY_CLAUDE_STOP_TIMEOUT_SECONDS:-20}"
# How long claude may write nothing after a result event before it is stopped.
# 30 minutes matches the CLI's own documented default limit for background
# commands, which a background task that never ends can outlive.
readonly CLAUDE_POST_RESULT_IDLE_SECONDS="${FOUNDRY_CLAUDE_POST_RESULT_IDLE_SECONDS:-1800}"
CLAUDE_TMP_DIR="$(mktemp -d)"
CLAUDE_OUTPUT_FILE="$CLAUDE_TMP_DIR/output"
CLAUDE_STDOUT_FIFO="$CLAUDE_TMP_DIR/stdout.fifo"
# Written by the reader when the idle stop fires: the exit status the last
# result reports.
CLAUDE_IDLE_STOP_STATUS_FILE="$CLAUDE_TMP_DIR/idle-stop-status"
# Written by the run-limit watchdog when it stops claude.
CLAUDE_LIMIT_STOP_FILE="$CLAUDE_TMP_DIR/limit-stop"
CLAUDE_PID=""
# Seconds a run_claude call may take before its watchdog stops claude's process
# group; empty for no limit.  Set only around the description resume.
CLAUDE_RUN_LIMIT_SECONDS=""
CLAUDE_WATCHDOG_PID=""

# result_exit_status <line> — prints 0 or 1 when <line> is a JSON result event
# (0 when its "is_error" is false), and nothing for any other line, JSON or not.
result_exit_status() {
    # Every result event names its type; skipping lines that cannot be one
    # spares a jq process per stream line.
    if [[ "$1" != *'"result"'* ]]; then
        return 0
    fi
    jq -r 'select(type == "object" and .type == "result") | if .is_error == false then 0 else 1 end' \
        <<< "$1" 2> /dev/null || true
}

# stop_claude_group <pgid> — TERM to claude's process group, then KILL once
# CLAUDE_STOP_TIMEOUT_SECONDS pass with any member still alive.
stop_claude_group() {
    local pgid="$1"
    kill -TERM -- "-$pgid" 2> /dev/null || true
    local deadline=$(( SECONDS + CLAUDE_STOP_TIMEOUT_SECONDS ))
    while kill -0 -- "-$pgid" 2> /dev/null && (( SECONDS < deadline )); do
        sleep 0.2
    done
    kill -KILL -- "-$pgid" 2> /dev/null || true
}

# watch_claude_output <claude_pid> — reads claude's stdout line by line from
# stdin, copying each line to stdout and CLAUDE_OUTPUT_FILE, and runs the
# post-result idle stop.  Lines read after the stop are still copied; the exit
# status has already been decided.
watch_claude_output() {
    local claude_pid="$1"
    local line="" partial="" result_status="" line_status="" stopped="" rc=0 idle_since=0
    : > "$CLAUDE_OUTPUT_FILE"
    while true; do
        rc=0
        if [[ -n "$result_status" && -z "$stopped" ]]; then
            idle_since=$SECONDS
            IFS= read -r -t "$CLAUDE_POST_RESULT_IDLE_SECONDS" line || rc=$?
        else
            IFS= read -r line || rc=$?
        fi
        if (( rc > 128 )); then
            # Timed out; a partly read line stays buffered for the next read.
            partial+="$line"
            echo "claude idle $(( SECONDS - idle_since ))s after its result (limit ${CLAUDE_POST_RESULT_IDLE_SECONDS}s); stopping it" >&2
            printf '%s' "$result_status" > "$CLAUDE_IDLE_STOP_STATUS_FILE"
            stopped=1
            stop_claude_group "$claude_pid"
            continue
        fi
        line="$partial$line"
        partial=""
        if (( rc != 0 )) && [[ -z "$line" ]]; then
            break
        fi
        printf '%s\n' "$line"
        printf '%s\n' "$line" >> "$CLAUDE_OUTPUT_FILE"
        line_status="$(result_exit_status "$line")"
        if [[ -n "$line_status" ]]; then
            result_status="$line_status"
        elif [[ -n "$result_status" ]]; then
            # Another turn has started; only its own result re-arms the timer.
            result_status=""
        fi
        if (( rc != 0 )); then
            break
        fi
    done
}

# cgroup_value <file> [field] — prints the container cgroup's <file> as it holds
# it, or the value of <field> in its "key value" lines; ? when the file or the
# field cannot be read.  Never fails, so it is safe under set -e.
cgroup_value() {
    local path="/sys/fs/cgroup/$1" field="${2:-}" content="" key="" value=""
    if ! content="$(cat -- "$path" 2> /dev/null)" || [[ -z "$content" ]]; then
        printf '?'
        return 0
    fi
    if [[ -z "$field" ]]; then
        # Only the first word, so a malformed file cannot split the marker line.
        read -r value _ <<< "$content"
        printf '%s' "${value:-?}"
        return 0
    fi
    while read -r key value _; do
        if [[ "$key" == "$field" && -n "$value" ]]; then
            printf '%s' "$value"
            return 0
        fi
    done <<< "$content"
    printf '?'
}

# report_claude_signaled <status> — when <status> says claude died from a signal,
# writes one FOUNDRY_CLAUDE_SIGNALED line to stderr with the container's cgroup
# pid and memory counters: the PID limit and a kernel OOM kill of claude alone
# are the usual causes, and nothing else in the log names them (#963).
report_claude_signaled() {
    local status="$1"
    if (( status <= 128 )); then
        return 0
    fi
    printf 'FOUNDRY_CLAUDE_SIGNALED signal=%s status=%s pids_current=%s pids_peak=%s pids_max=%s pids_refused=%s mem_current=%s mem_peak=%s mem_max=%s oom_kill=%s\n' \
        "$(( status - 128 ))" "$status" \
        "$(cgroup_value pids.current)" "$(cgroup_value pids.peak)" "$(cgroup_value pids.max)" \
        "$(cgroup_value pids.events max)" \
        "$(cgroup_value memory.current)" "$(cgroup_value memory.peak)" "$(cgroup_value memory.max)" \
        "$(cgroup_value memory.events oom_kill)" >&2
}

# Language Skills loaded so far; run_claude adds each call's loads, because
# watch_claude_output truncates CLAUDE_OUTPUT_FILE at the start of every call.
LANGUAGE_SKILLS_LOADED=()

# language_skills_loaded <stream_json_file> <languages_dir> — prints, one per
# line, the bare name of each Language Skill a successful Skill tool call in the
# stream-json output loaded: its input.skill, less any "<plugin>:" prefix, names
# a directory under <languages_dir>/*/skills/, and the tool_result with the same
# tool_use_id is not an error.  Non-JSON lines are skipped; never fails.
language_skills_loaded() {
    local output_file="$1" languages_dir="$2"
    [[ -s "$output_file" ]] || return 0
    local -A language_skills=()
    local skill_dir name
    for skill_dir in "$languages_dir"/*/skills/*/; do
        [[ -d "$skill_dir" ]] || continue
        skill_dir="${skill_dir%/}"
        language_skills["${skill_dir##*/}"]=1
    done
    (( ${#language_skills[@]} > 0 )) || return 0
    jq -nrR '
        [inputs | fromjson? | select(type == "object")] as $events
        | [$events[] | select(.type == "user") | .message.content? | arrays | .[]
            | select(type == "object" and .type == "tool_result" and .is_error == true) | .tool_use_id] as $failed
        | $events[] | select(.type == "assistant") | .message.content? | arrays | .[]
        | select(type == "object" and .type == "tool_use" and .name == "Skill")
        | select(.id as $id | any($failed[]; . == $id) | not)
        | .input.skill? | strings | sub("^[^:]*:"; "")
    ' < "$output_file" 2> /dev/null | while IFS= read -r name; do
        if [[ -n "$name" && -n "${language_skills[$name]:-}" ]]; then
            printf '%s\n' "$name"
        fi
    done || true
}

# join_names <name...> — prints the names de-duplicated, sorted ordinally and
# comma-separated; nothing when there are none.
join_names() {
    (( $# > 0 )) || return 0
    printf '%s\n' "$@" | LC_ALL=C sort -u | paste -sd, -
}

# report_language_rules — for roles that carry Language Rules, writes one
# FOUNDRY_LANGUAGE_RULES line to stderr: the rules the Language Rules hook
# recorded as loaded and as failed in its delivery log, and the Language Skills
# the run loaded.  Called once, on the normal exit path only, so a stopped run
# reports nothing and Foundry stores its loads as unknown.
report_language_rules() {
    [[ "${WORKER_LANGUAGE_RULES:-}" == "on" ]] || return 0
    # The hook's own default: workers/roles/shared/hooks/load-language-rules.sh.
    local delivery_log="${FOUNDRY_LANGUAGE_RULES_DIR:-/tmp/foundry-language-rules}/delivery.log"
    local -a loaded=() failed=()
    local kind name
    if [[ -f "$delivery_log" ]]; then
        while IFS=$'\t' read -r kind name _ || [[ -n "$kind" ]]; do
            [[ -n "$name" ]] || continue
            case "$kind" in
                loaded) loaded+=("$name") ;;
                failed) failed+=("$name") ;;
            esac
        done < "$delivery_log"
    fi
    printf 'FOUNDRY_LANGUAGE_RULES loaded=%s skills=%s failed=%s\n' \
        "$(join_names "${loaded[@]}")" "$(join_names "${LANGUAGE_SKILLS_LOADED[@]}")" "$(join_names "${failed[@]}")" >&2
}

# start_claude_watchdog <pgid> <seconds> — in the background, stops claude's
# process group once <seconds> pass with claude still alive, and records the stop
# in CLAUDE_LIMIT_STOP_FILE.  Sets CLAUDE_WATCHDOG_PID.  A TERM before the limit
# ends the watchdog and its sleep together, so no orphaned sleep keeps the
# container's output open.
start_claude_watchdog() {
    local pgid="$1" seconds="$2"
    (
        sleeper=""
        trap 'kill "${sleeper:-}" 2> /dev/null; exit 0' TERM
        sleep "$seconds" &
        sleeper=$!
        wait "$sleeper"
        trap - TERM
        if kill -0 "$pgid" 2> /dev/null; then
            echo "claude still running after the ${seconds}s limit; stopping it" >&2
            : > "$CLAUDE_LIMIT_STOP_FILE"
            stop_claude_group "$pgid"
        fi
    ) &
    CLAUDE_WATCHDOG_PID=$!
}

# end_claude_watchdog — once claude has exited: waits for a watchdog that fired,
# so its stop reaches claude's background tasks, or ends one that did not.
end_claude_watchdog() {
    [[ -n "$CLAUDE_WATCHDOG_PID" ]] || return 0
    if [[ ! -e "$CLAUDE_LIMIT_STOP_FILE" ]]; then
        kill -TERM "$CLAUDE_WATCHDOG_PID" 2> /dev/null || true
    fi
    wait "$CLAUDE_WATCHDOG_PID" 2> /dev/null || true
    CLAUDE_WATCHDOG_PID=""
}

# run_claude <args...> — runs claude with <args> in its own process group, its
# stdout copied to the container log and CLAUDE_OUTPUT_FILE, and sets
# CLAUDE_STATUS to its exit status, or to the last result's status when the
# post-result idle stop ended it.  When claude died from a signal and the idle
# stop did not end it, it also writes the FOUNDRY_CLAUDE_SIGNALED marker.
# For roles that carry Language Rules it adds the call's Language Skill loads
# to LANGUAGE_SKILLS_LOADED.  With CLAUDE_RUN_LIMIT_SECONDS set, a watchdog
# stops claude once that many seconds pass.
run_claude() {
    rm -f "$CLAUDE_STDOUT_FIFO" "$CLAUDE_IDLE_STOP_STATUS_FILE" "$CLAUDE_LIMIT_STOP_FILE"
    mkfifo "$CLAUDE_STDOUT_FIFO"
    # A background job is never a process group leader in this non-interactive
    # shell, so setsid execs claude in place: its PID is its process group ID.
    setsid claude "$@" > "$CLAUDE_STDOUT_FIFO" &
    CLAUDE_PID=$!
    watch_claude_output "$CLAUDE_PID" < "$CLAUDE_STDOUT_FIFO" &
    local reader_pid=$!
    if [[ -n "$CLAUDE_RUN_LIMIT_SECONDS" ]]; then
        start_claude_watchdog "$CLAUDE_PID" "$CLAUDE_RUN_LIMIT_SECONDS"
    fi
    start_checkpoint_loop
    CLAUDE_STATUS=0
    wait "$CLAUDE_PID" || CLAUDE_STATUS=$?
    CLAUDE_PID=""
    end_checkpoint_loop
    end_claude_watchdog
    wait "$reader_pid" || true
    if [[ -s "$CLAUDE_IDLE_STOP_STATUS_FILE" ]]; then
        CLAUDE_STATUS="$(cat "$CLAUDE_IDLE_STOP_STATUS_FILE")"
    else
        report_claude_signaled "$CLAUDE_STATUS"
    fi
    if [[ "${WORKER_LANGUAGE_RULES:-}" == "on" ]]; then
        local skill
        while IFS= read -r skill; do
            LANGUAGE_SKILLS_LOADED+=("$skill")
        done < <(language_skills_loaded "$CLAUDE_OUTPUT_FILE" "$WORKER_LANGUAGES_DIR")
    fi
}

# on_sigterm — stops claude, then sweeps and bundles the run, and exits 143.
# shellcheck disable=SC2329 # invoked by the TERM trap below.
on_sigterm() {
    trap '' TERM
    echo "SIGTERM received: stopping claude, then sweeping and bundling the run" >&2
    if [[ -n "$CLAUDE_PID" ]]; then
        kill -TERM "$CLAUDE_PID" 2> /dev/null || true
        # A watchdog kills a claude that ignores TERM; killing the watchdog
        # subshell first means its pending kill never runs.
        ( sleep "$CLAUDE_STOP_TIMEOUT_SECONDS" && kill -KILL "$CLAUDE_PID" 2> /dev/null ) &
        local watchdog_pid=$!
        wait "$CLAUDE_PID" 2> /dev/null || true
        kill "$watchdog_pid" 2> /dev/null || true
    fi
    if [[ -n "$CLAUDE_WATCHDOG_PID" ]]; then
        kill -TERM "$CLAUDE_WATCHDOG_PID" 2> /dev/null || true
    fi
    end_checkpoint_loop
    finalize_run
    exit 143
}
trap on_sigterm TERM

# ---------------------------------------------------------------------------
# End-of-run description check.  Review sends a run back when its pull request
# description lacks something the run owed, and each round costs a revision run.
# So once a branch run whose role has a verdict schema has exited 0 (after any
# transient-error resume), the entrypoint reads its winning verdict and lists
# these gaps, in this order:
#   no_verdict           no result event carries a structured_output object, or
#                        the last result is an error
#   no_screenshots       WORKER_OWES_SCREENSHOTS=1, outcome done, no listed
#                        screenshot and no screenshotsSkipped
#   unusable_screenshot  outcome done and a listed file is missing, not a regular
#                        file, not a PNG or over 10 MiB (the Publisher's rules)
# A needs_input verdict has no gaps.  On a gap it writes one
# FOUNDRY_DESCRIPTION_CHECK line and resumes the session ONCE with "claude -c"
# and a prompt naming the gaps, unless less than
# DESCRIPTION_RESUME_MIN_SECONDS_LEFT of WORKER_TIMEOUT_MINUTES remain.  The
# resume is stopped after DESCRIPTION_RESUME_SECONDS.  A resume that exits 0
# with a last result whose is_error is false stands; on any other end the last
# result line from before it is printed again, byte for byte, so Foundry reads
# the run as if there had been no resume.  The run is never failed for a gap:
# what is still missing is named in the pull request and judged by review.
# Code decides whether to resume and the agent supplies the content (ADR 0094).
# ---------------------------------------------------------------------------
readonly DESCRIPTION_RESUME_SECONDS="${FOUNDRY_DESCRIPTION_RESUME_SECONDS:-900}"
# A resume can take DESCRIPTION_RESUME_SECONDS plus the stop and the sweep, so it
# starts only when Foundry's timeout leaves room for all of them.
readonly DESCRIPTION_RESUME_MIN_SECONDS_LEFT=1200
# Mirrors the Publisher's SCREENSHOT_MAX_BYTES and PNG_SIGNATURE
# (workers/publisher/publisher.sh).
readonly SCREENSHOT_MAX_BYTES=10485760
readonly PNG_SIGNATURE=89504e470d0a1a0a
DESCRIPTION_GAPS=()
DESCRIPTION_GAP_LINES=()

# winning_verdict <stream_json_file> — prints the run's verdict as compact JSON:
# the structured_output object of the newest result event that carries one,
# unless the last result event is an error.  Prints nothing when there is none.
# Mirrors ContainerOutputParser.ParseStructuredOutput.
winning_verdict() {
    jq -nrcR '
        [inputs | fromjson? | select(type == "object" and .type == "result")] as $results
        | if ($results | length) == 0 or $results[-1].is_error == true then empty
          else [$results[] | .structured_output | objects] | last // empty end
    ' < "$1" 2> /dev/null || true
}

# last_result_line <stream_json_file> — prints the last result event line exactly
# as claude wrote it; nothing when there is none.
last_result_line() {
    jq -nrR '
        reduce (inputs | . as $line | fromjson? | select(type == "object" and .type == "result") | $line) as $line
            (null; $line)
        | strings
    ' < "$1" 2> /dev/null || true
}

# screenshot_problem <name> — why the listed screenshot <name> under
# $HANDOFF_DIR/out/screenshots/ is unusable; nothing when it is usable.
screenshot_problem() {
    local path="$HANDOFF_DIR/out/screenshots/$1"
    if [[ ! -e "$path" && ! -L "$path" ]]; then
        printf 'missing'
    elif [[ -L "$path" || ! -f "$path" ]]; then
        printf 'not a regular file'
    elif [[ "$(head -c 8 -- "$path" | od -An -tx1 | tr -d ' \n')" != "$PNG_SIGNATURE" ]]; then
        printf 'not a PNG'
    elif (( $(wc -c < "$path") > SCREENSHOT_MAX_BYTES )); then
        printf 'over 10 MiB'
    fi
}

# test_file_problem — prints why the criterion test file $1, relative to the
# checkout, cannot be the file a test lives in; prints nothing when it can.
test_file_problem() {
    local file="$1" resolved root
    if [[ "$file" == /* ]]; then
        printf 'an absolute path'
    elif [[ "$file" =~ (^|/)\.\.(/|$) ]]; then
        printf 'a path with a .. segment'
    elif [[ ! -f "$WORKSPACE_DIR/$file" ]]; then
        printf 'not a regular file in the checkout'
    else
        resolved="$(realpath -e -- "$WORKSPACE_DIR/$file" 2>/dev/null)"
        root="$(realpath -e -- "$WORKSPACE_DIR" 2>/dev/null)"
        if [[ -z "$resolved" || -z "$root" || "$resolved" != "$root"/* ]]; then
            printf 'outside the checkout'
        fi
    fi
}

# check_description — fills DESCRIPTION_GAPS with the gap names the run's
# verdict in CLAUDE_OUTPUT_FILE leaves, and DESCRIPTION_GAP_LINES with one prompt
# line per gap (one per unusable file, per unanswered description item and per
# unanswered criterion).
check_description() {
    DESCRIPTION_GAPS=()
    DESCRIPTION_GAP_LINES=()
    local verdict
    verdict="$(winning_verdict "$CLAUDE_OUTPUT_FILE")"
    if [[ -z "$verdict" ]]; then
        DESCRIPTION_GAPS+=(no_verdict)
        DESCRIPTION_GAP_LINES+=("- No verdict: the run ended without the structured verdict the verdict schema asks for.")
        return 0
    fi
    if [[ "$(jq -r '.outcome | strings' <<< "$verdict")" != "done" ]]; then
        return 0
    fi

    local -a files=()
    local file
    while IFS= read -r file; do
        files+=("$file")
    done < <(jq -r '.pullRequest.screenshots? | arrays | .[] | .file? | strings' <<< "$verdict")
    local skipped
    skipped="$(jq -r '.pullRequest.screenshotsSkipped? | strings' <<< "$verdict")"
    local shots_dir="$HANDOFF_DIR/out/screenshots/"

    if [[ "${WORKER_OWES_SCREENSHOTS:-}" == "1" && ${#files[@]} -eq 0 && -z "$skipped" ]]; then
        DESCRIPTION_GAPS+=(no_screenshots)
        DESCRIPTION_GAP_LINES+=("- No screenshots: this run owes the screenshot set the system prompt describes, but pullRequest.screenshots lists none and pullRequest.screenshotsSkipped is empty. Take the screenshots, write them to $shots_dir and list them. If you cannot, set screenshotsSkipped to the step that failed, or to say that this run changed no rendered UI.")
    fi

    local problem unusable=""
    for file in "${files[@]}"; do
        problem="$(screenshot_problem "$file")"
        [[ -n "$problem" ]] || continue
        unusable=1
        DESCRIPTION_GAP_LINES+=("- Unusable screenshot $file: $problem. Write it to $shots_dir as a PNG of at most 10 MiB, or remove it from pullRequest.screenshots.")
    done
    if [[ -n "$unusable" ]]; then
        DESCRIPTION_GAPS+=(unusable_screenshot)
    fi

    # Item Dn is the n-th description item triage listed; a count outside 1-8 is not one dispatch sends.
    local items="${WORKER_DESCRIPTION_ITEMS:-}" id n missing=""
    if [[ "$items" =~ ^[1-8]$ ]]; then
        for ((n = 1; n <= items; n++)); do
            id="D$n"
            if jq -e --arg id "$id" \
                '[.pullRequest.descriptionItems? | arrays | .[] | objects | select(.id == $id and ((.text | strings | length) > 0))] | length > 0' \
                <<< "$verdict" > /dev/null; then
                continue
            fi
            missing=1
            DESCRIPTION_GAP_LINES+=("- Missing description item $id: answer it in pullRequest.descriptionItems as the system prompt lists it, or say plainly why it could not be done.")
        done
    fi
    if [[ -n "$missing" ]]; then
        DESCRIPTION_GAPS+=(missing_description_item)
    fi

    # Criterion ACn is the n-th acceptance criterion the system prompt lists; a count outside 1-40 is not one dispatch sends.
    local criteria="${WORKER_CRITERIA:-}" unanswered=""
    if [[ "$criteria" =~ ^([1-9]|[1-3][0-9]|40)$ ]]; then
        for ((n = 1; n <= criteria; n++)); do
            id="AC$n"
            if jq -e --arg id "$id" \
                '[.pullRequest.criterionTests? | arrays | .[] | objects | select(.id == $id)
                  | select(([.tests? | arrays | .[] | objects | select((.file | strings | length) > 0 and (.name | strings | length) > 0)] | length) > 0
                      or ((.noTest | strings | test("\\S")) // false))] | length > 0' \
                <<< "$verdict" > /dev/null; then
                continue
            fi
            unanswered=1
            DESCRIPTION_GAP_LINES+=("- Missing test for criterion $id: name the tests that cover it in pullRequest.criterionTests, or say in noTest why no test does.")
        done
    fi
    if [[ -n "$unanswered" ]]; then
        DESCRIPTION_GAPS+=(missing_criterion_test)
    fi

    # Any listed file is checked, as listed screenshots are, whether or not the run was asked for criterion tests.
    local -a test_files=()
    while IFS= read -r file; do
        test_files+=("$file")
    done < <(jq -r '[.pullRequest.criterionTests? | arrays | .[] | objects | .tests? | arrays | .[] | objects | .file? | strings] | unique | .[]' <<< "$verdict")
    local unusable_tests=""
    for file in "${test_files[@]}"; do
        problem="$(test_file_problem "$file")"
        [[ -n "$problem" ]] || continue
        unusable_tests=1
        DESCRIPTION_GAP_LINES+=("- Unusable test file $file: $problem. Give the test's file relative to the repository root, or remove it from pullRequest.criterionTests.")
    done
    if [[ -n "$unusable_tests" ]]; then
        DESCRIPTION_GAPS+=(unusable_test_file)
    fi
}

# description_resume_has_time — succeeds when at least
# DESCRIPTION_RESUME_MIN_SECONDS_LEFT of the run's WORKER_TIMEOUT_MINUTES remain,
# counted from the entrypoint's start.  A missing or malformed timeout allows no
# resume.
description_resume_has_time() {
    local minutes="${WORKER_TIMEOUT_MINUTES:-}"
    [[ "$minutes" =~ ^[1-9][0-9]{0,5}$ ]] || return 1
    (( minutes * 60 - SECONDS >= DESCRIPTION_RESUME_MIN_SECONDS_LEFT ))
}

# resume_for_description — resumes the session once with a prompt naming the
# gaps.  When the resume does not end cleanly with a successful result, prints
# the earlier last result line again so it is the run's last result.
resume_for_description() {
    local earlier_result
    earlier_result="$(last_result_line "$CLAUDE_OUTPUT_FILE")"
    local prompt
    prompt="$(printf '%s\n' \
        "Foundry checked your verdict before ending the run and found these gaps:" \
        "${DESCRIPTION_GAP_LINES[@]}" \
        "" \
        "Fix only these gaps; do not change anything else in the branch." \
        "Then give your complete verdict again, with every field that still holds, because Foundry reads only your newest verdict.")"

    # The flags of the transient-error resume, for the same reasons.
    CLAUDE_RUN_LIMIT_SECONDS="$DESCRIPTION_RESUME_SECONDS"
    run_claude -c -p "$prompt" \
        "${CAPABILITY_CLAUDE_ARGS[@]}" \
        "${REVIEW_CLAUDE_ARGS[@]}" \
        "${IMAGES_CLAUDE_ARGS[@]}" \
        "${AUDIT_CLAUDE_ARGS[@]}" \
        --output-format stream-json \
        --verbose \
        --max-turns "$CLAUDE_MAX_TURNS" \
        "${ROLE_PLUGIN_ARGS[@]}" \
        "${VERDICT_SCHEMA_ARGS[@]}" \
        "${CSHARP_LSP_PLUGIN_ARGS[@]}" \
        "${LANGUAGE_PLUGIN_ARGS[@]}"
    CLAUDE_RUN_LIMIT_SECONDS=""

    local resume_result
    resume_result="$(last_result_line "$CLAUDE_OUTPUT_FILE")"
    if (( CLAUDE_STATUS == 0 )) \
        && [[ ! -e "$CLAUDE_LIMIT_STOP_FILE" && ! -s "$CLAUDE_IDLE_STOP_STATUS_FILE" ]] \
        && [[ -n "$resume_result" && "$(result_exit_status "$resume_result")" == "0" ]]; then
        return 0
    fi
    echo "The description resume did not end with a successful result; keeping the earlier result" >&2
    if [[ -n "$earlier_result" ]]; then
        printf '%s\n' "$earlier_result"
    fi
}

# run_description_check — the end-of-run check for a branch run that exited 0
# with a verdict schema; at most once per container.
run_description_check() {
    if [[ -z "${BRANCH_NAME:-}" || "$run_status" != "0" || ${#VERDICT_SCHEMA_ARGS[@]} -eq 0 ]]; then
        return 0
    fi
    check_description
    if (( ${#DESCRIPTION_GAPS[@]} == 0 )); then
        return 0
    fi
    local resumed=no
    if description_resume_has_time; then
        resumed=yes
    fi
    printf 'FOUNDRY_DESCRIPTION_CHECK gaps=%s resumed=%s\n' "$(IFS=,; printf '%s' "${DESCRIPTION_GAPS[*]}")" "$resumed" >&2
    if [[ "$resumed" == "yes" ]]; then
        resume_for_description
    fi
}

run_claude -p "$WORKER_PROMPT" \
    --append-system-prompt-file "$SYSTEM_PROMPT_FILE" \
    "${CAPABILITY_CLAUDE_ARGS[@]}" \
    "${REVIEW_CLAUDE_ARGS[@]}" \
    "${IMAGES_CLAUDE_ARGS[@]}" \
    "${AUDIT_CLAUDE_ARGS[@]}" \
    --output-format stream-json \
    --verbose \
    --max-turns "$CLAUDE_MAX_TURNS" \
    "${ROLE_PLUGIN_ARGS[@]}" \
    "${VERDICT_SCHEMA_ARGS[@]}" \
    "${CSHARP_LSP_PLUGIN_ARGS[@]}" \
    "${LANGUAGE_PLUGIN_ARGS[@]}"
run_status=$CLAUDE_STATUS

if is_transient_api_error "$(cat "$CLAUDE_OUTPUT_FILE")"; then
    echo "Transient API error detected — resuming session once via claude -c" >&2
    # Resume the most recent conversation in cwd.  --append-system-prompt-file is
    # intentionally omitted: -c restores the original session (system prompt
    # included) and re-appending would duplicate it.  The C# LSP decision is
    # reused as-is (plugins are not part of the session); no second restore.
    # The language plugins are passed again for the same reason; the Language
    # Rules hook keeps its delivery state on disk, so nothing is injected twice.
    # The role plugins and the verdict schema are passed again for the same
    # reason, so the resume's result event carries the role's verdict too.
    run_claude -c -p "$WORKER_PROMPT" \
        "${CAPABILITY_CLAUDE_ARGS[@]}" \
        "${REVIEW_CLAUDE_ARGS[@]}" \
        "${IMAGES_CLAUDE_ARGS[@]}" \
        "${AUDIT_CLAUDE_ARGS[@]}" \
        --output-format stream-json \
        --verbose \
        --max-turns "$CLAUDE_MAX_TURNS" \
        "${ROLE_PLUGIN_ARGS[@]}" \
        "${VERDICT_SCHEMA_ARGS[@]}" \
        "${CSHARP_LSP_PLUGIN_ARGS[@]}" \
        "${LANGUAGE_PLUGIN_ARGS[@]}"
    run_status=$CLAUDE_STATUS
fi

run_description_check

# claude has exited: a stop request from here on must not cut the sweep or the
# bundle short.
trap '' TERM
report_language_rules
finalize_run
exit "$run_status"
