#!/bin/bash
set -euo pipefail

# ---------------------------------------------------------------------------
# Dependency scan.
#
# Foundry runs this from the worker image, in a container that holds no
# provider, model or package credential, to audit a reviewed change's .NET
# dependencies.  It clones the Publisher's base bundle from the Hand-off volume,
# and audits two commits: the merge base of BASE_DEFAULT_SHA and REVIEW_COMMIT
# ("base"), then REVIEW_COMMIT itself ("head").  Restoring runs repository-
# controlled MSBuild code, which is why the container is token-free.
#
# It reports raw findings only; Foundry works out which ones the change
# introduced.  Stdout carries only these lines (everything else goes to stderr):
#
#   FOUNDRY_SCAN_FINDING dotnet <base|head>\t<id>\t<version>\t<severity>\t<advisory url>\t<project>
#   FOUNDRY_SCAN_STATUS dotnet <base|head> <scanned|not_applicable|failed> [<reason>]
#
# Exactly one status line per commit; <reason> is restore, tool_error or
# malformed_output and follows only "failed".  A commit's findings precede its
# status line and are printed only for a "scanned" commit.  <project> is the
# project path relative to the repository root.  The script exits 0 whenever it
# printed both status lines.
#
# Inputs: REVIEW_COMMIT and BASE_DEFAULT_SHA (40-hex SHAs), optional
# FOUNDRY_NUGET_CONFIG and FOUNDRY_PACKAGE_PROXY_URL (as for the worker, ADR 0112).
# FOUNDRY_HANDOFF_DIR, FOUNDRY_SCAN_DIR and FOUNDRY_PACKAGE_SOURCES_SCRIPT only
# redirect paths for the bats suite.
# ---------------------------------------------------------------------------

# No credential is ever needed here; drop any that leaked into the environment
# before anything, repository code included, can read it.
unset GH_TOKEN GITLAB_TOKEN GIT_PAT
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

# Report lines go to the original stdout through fd 3; everything else,
# git and dotnet included, writes to stderr.
exec 3>&1 1>&2

readonly SCAN_TOOL=dotnet
readonly SCAN_RESTORE_TIMEOUT_SECONDS="${SCAN_RESTORE_TIMEOUT_SECONDS:-600}"
readonly SCAN_LIST_TIMEOUT_SECONDS="${SCAN_LIST_TIMEOUT_SECONDS:-300}"
readonly HANDOFF_DIR="${FOUNDRY_HANDOFF_DIR:-/handoff}"
readonly BASE_BUNDLE="$HANDOFF_DIR/in/base.bundle"
# /workspace is a node-owned writable volume (ADR 0088).
readonly SCAN_DIR="${FOUNDRY_SCAN_DIR:-/workspace/scan}"

export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1

# report_status <commit> <status> [<reason>]
report_status() {
    printf 'FOUNDRY_SCAN_STATUS %s %s %s%s\n' "$SCAN_TOOL" "$1" "$2" "${3:+ $3}" >&3
}

# fail_scan <message> — reports both commits failed (tool_error) and exits 0,
# for a problem that prevents scanning either commit.
fail_scan() {
    echo "Scan: $1" >&2
    report_status base failed tool_error
    report_status head failed tool_error
    exit 0
}

package_sources_script="${FOUNDRY_PACKAGE_SOURCES_SCRIPT:-/opt/foundry/package-sources.sh}"
if [[ ! -r "$package_sources_script" ]]; then
    fail_scan "the package-sources helper $package_sources_script is missing"
fi
# shellcheck source=../package-sources.sh
source "$package_sources_script"

readonly SHA_PATTERN='^[0-9a-f]{40}$'
if [[ ! "${REVIEW_COMMIT:-}" =~ $SHA_PATTERN ]]; then
    fail_scan "REVIEW_COMMIT is not a 40-character commit SHA"
fi
if [[ ! "${BASE_DEFAULT_SHA:-}" =~ $SHA_PATTERN ]]; then
    fail_scan "BASE_DEFAULT_SHA is not a 40-character commit SHA"
fi
if [[ ! -r "$BASE_BUNDLE" ]]; then
    fail_scan "the base bundle $BASE_BUNDLE is missing"
fi

git clone --quiet --no-checkout "$BASE_BUNDLE" "$SCAN_DIR" || fail_scan "could not clone $BASE_BUNDLE"
# The reviewed commit is carried only as refs/foundry/review, which a clone does not copy.
git -C "$SCAN_DIR" fetch --quiet "$BASE_BUNDLE" refs/foundry/review \
    || fail_scan "could not fetch refs/foundry/review from $BASE_BUNDLE"
merge_base="$(git -C "$SCAN_DIR" merge-base "$BASE_DEFAULT_SHA" "$REVIEW_COMMIT")" \
    || fail_scan "no merge base of $BASE_DEFAULT_SHA and $REVIEW_COMMIT"

# dotnet reports absolute project paths, resolved; both spellings of the root are stripped.
repo_root="$(cd "$SCAN_DIR" && pwd -P)" || fail_scan "could not resolve $SCAN_DIR"
work_dir="$(mktemp -d)" || fail_scan "could not create a work directory"
trap 'rm -rf "$work_dir"' EXIT

# dotnet resolves the SDK from global.json relative to the working directory.
cd "$repo_root"

write_package_source_config
proxy_reachable=true
if [[ -n "${FOUNDRY_PACKAGE_PROXY_URL:-}" ]] && ! check_package_proxy "$FOUNDRY_PACKAGE_PROXY_URL"; then
    proxy_reachable=false
fi

# Checks every project dotnet listed has a string path and, for every package
# carrying vulnerabilities, the fields a finding line is built from.
readonly LIST_SHAPE_FILTER='
    (.projects | type == "array")
    and all(.projects[];
        (.path | type == "string")
        and ((.frameworks // []) | type == "array")
        and all((.frameworks // [])[];
            ((.topLevelPackages // []) | type == "array")
            and ((.transitivePackages // []) | type == "array")
            and all(((.topLevelPackages // []) + (.transitivePackages // []))[];
                (.id | type == "string")
                and (.resolvedVersion | type == "string")
                and ((.vulnerabilities // []) | type == "array")
                and all((.vulnerabilities // [])[];
                    (.severity | type == "string") and (.advisoryurl | type == "string")))))'

readonly LIST_FINDINGS_FILTER='
    .projects[]
    | .path as $path
    | (reduce ($physical_root, $given_root) as $root ($path;
        if startswith($root + "/") then .[($root | length) + 1:] else . end)) as $project
    | (.frameworks // [])[]
    | ((.topLevelPackages // []) + (.transitivePackages // []))[]
    | . as $package
    | (.vulnerabilities // [])[]
    | [$package.id, $package.resolvedVersion, .severity, .advisoryurl, $project]
    | @tsv'

# scan_commit <label> <sha> — audits one commit and prints its findings, then its status line.
scan_commit() {
    local label="$1"
    local sha="$2"

    if [[ "$proxy_reachable" != true ]]; then
        report_status "$label" failed restore
        return 0
    fi

    echo "Scan: $label at $sha" >&2
    if ! git -C "$repo_root" checkout --quiet --detach --force "$sha" || ! git -C "$repo_root" clean -fdxq; then
        report_status "$label" failed tool_error
        return 0
    fi

    # Targets mirror prepare_csharp_lsp in entrypoint.sh: every *.sln / *.slnx
    # (excluding node_modules), else every *.csproj / *.fsproj.
    local -a targets=()
    mapfile -d '' -t targets < <(find "$repo_root" -name node_modules -prune -o -type f \( -name '*.sln' -o -name '*.slnx' \) -print0 | sort -z)
    if (( ${#targets[@]} == 0 )); then
        mapfile -d '' -t targets < <(find "$repo_root" -name node_modules -prune -o -type f \( -name '*.csproj' -o -name '*.fsproj' \) -print0 | sort -z)
    fi
    if (( ${#targets[@]} == 0 )); then
        echo "Scan: $label has no solution or project files" >&2
        report_status "$label" not_applicable
        return 0
    fi

    # Output goes to files rather than pipes: MSBuild node processes can outlive
    # dotnet and would hold a pipe open past the timeout.
    local log="$work_dir/$label.log"
    local listing="$work_dir/$label.json"
    local findings="$work_dir/$label.findings"
    : > "$findings"

    local deadline=$(( SECONDS + SCAN_RESTORE_TIMEOUT_SECONDS ))
    local target relative remaining rc
    for target in "${targets[@]}"; do
        relative="${target#"$repo_root"/}"
        remaining=$(( deadline - SECONDS ))
        if (( remaining <= 0 )); then
            echo "Scan: $label restore exceeded ${SCAN_RESTORE_TIMEOUT_SECONDS}s" >&2
            report_status "$label" failed restore
            return 0
        fi
        echo "Scan: restoring $relative" >&2
        rc=0
        timeout --kill-after=10 "$remaining" dotnet restore "$target" > "$log" 2>&1 || rc=$?
        cat "$log" >&2
        if (( rc != 0 )); then
            echo "Scan: dotnet restore failed for $relative with exit code $rc" >&2
            report_status "$label" failed restore
            return 0
        fi
    done

    for target in "${targets[@]}"; do
        relative="${target#"$repo_root"/}"
        echo "Scan: listing vulnerable packages of $relative" >&2
        rc=0
        timeout --kill-after=10 "$SCAN_LIST_TIMEOUT_SECONDS" \
            dotnet list "$target" package --vulnerable --include-transitive --format json > "$listing" 2> "$log" || rc=$?
        cat "$log" >&2
        if (( rc != 0 )); then
            cat "$listing" >&2
            echo "Scan: dotnet list package failed for $relative with exit code $rc" >&2
            report_status "$label" failed tool_error
            return 0
        fi
        if ! jq -e "$LIST_SHAPE_FILTER" "$listing" > /dev/null 2>&1 \
            || ! jq -r --arg physical_root "$repo_root" --arg given_root "$SCAN_DIR" "$LIST_FINDINGS_FILTER" "$listing" >> "$findings" 2> "$log"; then
            cat "$log" "$listing" >&2
            echo "Scan: dotnet list package printed unexpected output for $relative" >&2
            report_status "$label" failed malformed_output
            return 0
        fi
    done

    # The same package shows up once per framework and per solution that includes the project.
    local line
    while IFS= read -r line; do
        printf 'FOUNDRY_SCAN_FINDING %s %s\t%s\n' "$SCAN_TOOL" "$label" "$line" >&3
    done < <(LC_ALL=C sort -u "$findings")
    report_status "$label" scanned
}

scan_commit base "$merge_base"
scan_commit head "$REVIEW_COMMIT"
