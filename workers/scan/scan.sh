#!/bin/bash
set -euo pipefail

# ---------------------------------------------------------------------------
# Dependency scan.
#
# Foundry runs this from the worker image, in a container that holds no
# provider, model or package credential, to audit a reviewed change's .NET and
# npm dependencies.  It clones the Publisher's base bundle from the Hand-off
# volume, and audits REVIEW_COMMIT ("head") with every tool, then the merge base
# of BASE_DEFAULT_SHA and REVIEW_COMMIT ("base") with every tool whose head did
# not scan clean.  Base findings only mark head findings as pre-existing, so a
# tool scanned at head with no findings needs no base scan.  Restoring runs
# repository-controlled MSBuild code, which is why the container is token-free.
#
# It reports raw findings only; Foundry works out which ones the change
# introduced.  Stdout carries only these lines (everything else goes to stderr):
#
#   FOUNDRY_SCAN_FINDING <dotnet|npm> <base|head>\t<package>\t<version>\t<severity>\t<advisory url>\t<project>
#   FOUNDRY_SCAN_STATUS <dotnet|npm> <base|head> <scanned|not_applicable|failed> [<reason>]
#
# Exactly one head status line per tool, plus one base status line unless the
# tool's head was scanned with no findings; <reason> is restore, tool_error or
# malformed_output and follows only "failed".  A tool's findings for a commit
# precede its status line and are printed only for a "scanned" commit.
# <project> is the project path (dotnet) or package-lock.json path (npm)
# relative to the repository root.  The script exits 0 whenever it printed every
# status line.
#
# The host owns the scan's time limit and passes it in as FOUNDRY_SCAN_DEADLINE_SECONDS
# (default 840); every restore, list and audit runs under the smaller of its own cap
# and the time left, and a step with no time left is skipped and reported failed.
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

readonly SCAN_TOOLS=(dotnet npm)
readonly SCAN_RESTORE_TIMEOUT_SECONDS="${SCAN_RESTORE_TIMEOUT_SECONDS:-600}"
readonly SCAN_LIST_TIMEOUT_SECONDS="${SCAN_LIST_TIMEOUT_SECONDS:-300}"
readonly SCAN_AUDIT_TIMEOUT_SECONDS="${SCAN_AUDIT_TIMEOUT_SECONDS:-120}"
readonly HANDOFF_DIR="${FOUNDRY_HANDOFF_DIR:-/handoff}"
readonly BASE_BUNDLE="$HANDOFF_DIR/in/base.bundle"
# /workspace is a node-owned writable volume (ADR 0088).
readonly SCAN_DIR="${FOUNDRY_SCAN_DIR:-/workspace/scan}"

export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1

# report_status <tool> <commit> <status> [<reason>]
report_status() {
    printf 'FOUNDRY_SCAN_STATUS %s %s %s%s\n' "$1" "$2" "$3" "${4:+ $4}" >&3
}

# Tools whose head was scanned with no findings; their base is not scanned.
declare -A clean_head=()

# report_findings <tool> <commit> <findings file> — prints each distinct finding line.
report_findings() {
    local line
    while IFS= read -r line; do
        printf 'FOUNDRY_SCAN_FINDING %s %s\t%s\n' "$1" "$2" "$line" >&3
    done < <(LC_ALL=C sort -u "$3")
}

# report_scanned <tool> <commit> <findings file> — prints the tool's findings and
# its scanned status line, and records a head with no findings as clean.
report_scanned() {
    report_findings "$1" "$2" "$3"
    report_status "$1" "$2" scanned
    if [[ "$2" == head && ! -s "$3" ]]; then
        clean_head[$1]=true
    fi
}

# fail_commit <commit> <reason> — reports every tool failed for one commit.
fail_commit() {
    local tool
    for tool in "${SCAN_TOOLS[@]}"; do
        report_status "$tool" "$1" failed "$2"
    done
}

# fail_scan <message> — reports both commits failed (tool_error) for every tool
# and exits 0, for a problem that prevents scanning either commit.
fail_scan() {
    echo "Scan: $1" >&2
    fail_commit base tool_error
    fail_commit head tool_error
    exit 0
}

readonly SCAN_DEADLINE_DEFAULT_SECONDS=840
scan_deadline_seconds="${FOUNDRY_SCAN_DEADLINE_SECONDS:-$SCAN_DEADLINE_DEFAULT_SECONDS}"
if [[ ! "$scan_deadline_seconds" =~ ^[0-9]+$ ]]; then
    fail_scan "FOUNDRY_SCAN_DEADLINE_SECONDS is not a non-negative integer"
fi
# Base 10 so a leading zero is not read as octal.
readonly SCAN_DEADLINE=$(( SECONDS + 10#$scan_deadline_seconds ))
echo "Scan: deadline ${scan_deadline_seconds}s" >&2

# step_limit <cap> — prints the smaller of <cap> and the seconds left until the
# scan deadline; a value of 0 or less means no time is left.
step_limit() {
    local left=$(( SCAN_DEADLINE - SECONDS ))
    if (( left < $1 )); then
        echo "$left"
    else
        echo "$1"
    fi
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

# json_matches <filter> <file> — true when <file> holds exactly one JSON value
# for which <filter> is true.  Slurped, because jq -e succeeds on empty input.
json_matches() {
    jq -e -s "length == 1 and (.[0] | $1)" "$2" > /dev/null 2>&1
}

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

# A non-zero exit is tolerated only when every error-level problem (a missing or
# unknown level counts as an error) names a project that is not a .NET language project
# and that dotnet listed without frameworks, such as a Docker Compose .dcproj.  The
# decision never reads the problem text, which is localized.
readonly LIST_SKIPPABLE_FILTER='
    .projects as $projects
    | (.problems | type == "array")
    and ([.problems[] | select(.level != "warning")]
        | length > 0
        and all(.[];
            (.project | type == "string")
            and (.project | ascii_downcase | test("\\.(csproj|fsproj|vbproj)$") | not)
            and (.project as $skipped
                | any($projects[]; .path == $skipped and ((.frameworks // []) | length == 0)))))'

readonly LIST_SKIPPED_FILTER='
    [.problems[] | select(.level != "warning") | .project]
    | unique[]
    | reduce ($physical_root, $given_root) as $root (.;
        if startswith($root + "/") then .[($root | length) + 1:] else . end)'

# scan_dotnet <label> — audits the checked-out commit's .NET projects and prints
# their findings, then dotnet's status line.
scan_dotnet() {
    local label="$1"

    if [[ "$proxy_reachable" != true ]]; then
        report_status dotnet "$label" failed restore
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
        report_status dotnet "$label" not_applicable
        return 0
    fi

    # Output goes to files rather than pipes: MSBuild node processes can outlive
    # dotnet and would hold a pipe open past the timeout.
    local log="$work_dir/dotnet-$label.log"
    local listing="$work_dir/dotnet-$label.json"
    local findings="$work_dir/dotnet-$label.findings"
    : > "$findings"

    # `dotnet list package` fetches vulnerability data through the NuGet client, which ignores
    # the RestoreConfigFile MSBuild property, so both commands get the generated config explicitly.
    local -a restore_config=() list_config=()
    if [[ -n "${RestoreConfigFile:-}" ]]; then
        restore_config=(--configfile "$RestoreConfigFile")
        list_config=(--config "$RestoreConfigFile")
    fi

    local deadline=$(( SECONDS + SCAN_RESTORE_TIMEOUT_SECONDS ))
    local target relative remaining limit rc
    for target in "${targets[@]}"; do
        relative="${target#"$repo_root"/}"
        remaining="$(step_limit $(( deadline - SECONDS )))"
        if (( remaining <= 0 )); then
            echo "Scan: $label restore ran out of time (restore cap ${SCAN_RESTORE_TIMEOUT_SECONDS}s, scan deadline ${scan_deadline_seconds}s)" >&2
            report_status dotnet "$label" failed restore
            return 0
        fi
        echo "Scan: restoring $relative" >&2
        rc=0
        timeout --kill-after=10 "$remaining" dotnet restore "$target" "${restore_config[@]}" > "$log" 2>&1 || rc=$?
        cat "$log" >&2
        if (( rc != 0 )); then
            echo "Scan: dotnet restore failed for $relative with exit code $rc" >&2
            report_status dotnet "$label" failed restore
            return 0
        fi
    done

    for target in "${targets[@]}"; do
        relative="${target#"$repo_root"/}"
        limit="$(step_limit "$SCAN_LIST_TIMEOUT_SECONDS")"
        if (( limit <= 0 )); then
            echo "Scan: no time left to list vulnerable packages of $relative" >&2
            report_status dotnet "$label" failed tool_error
            return 0
        fi
        echo "Scan: listing vulnerable packages of $relative" >&2
        rc=0
        timeout --kill-after=10 "$limit" \
            dotnet list "$target" package --vulnerable --include-transitive --format json "${list_config[@]}" > "$listing" 2> "$log" || rc=$?
        cat "$log" >&2
        if (( rc != 0 )); then
            if (( rc == 1 )) \
                && json_matches "$LIST_SHAPE_FILTER" "$listing" \
                && json_matches "$LIST_SKIPPABLE_FILTER" "$listing"; then
                local skipped
                while IFS= read -r skipped; do
                    echo "Scan: $label skipped $skipped because dotnet cannot list its packages" >&2
                done < <(jq -r --arg physical_root "$repo_root" --arg given_root "$SCAN_DIR" "$LIST_SKIPPED_FILTER" "$listing")
            else
                cat "$listing" >&2
                echo "Scan: dotnet list package failed for $relative with exit code $rc" >&2
                report_status dotnet "$label" failed tool_error
                return 0
            fi
        fi
        if ! json_matches "$LIST_SHAPE_FILTER" "$listing" \
            || ! jq -r --arg physical_root "$repo_root" --arg given_root "$SCAN_DIR" "$LIST_FINDINGS_FILTER" "$listing" >> "$findings" 2> "$log"; then
            cat "$log" "$listing" >&2
            echo "Scan: dotnet list package printed unexpected output for $relative" >&2
            report_status dotnet "$label" failed malformed_output
            return 0
        fi
    done

    # The same package shows up once per framework and per solution that includes the project.
    report_scanned dotnet "$label" "$findings"
}

# Audit report v2, the shape npm 7 and later print: every vulnerability names
# its package, the lockfile nodes it is installed at and its vulnerable range,
# and every advisory (a "via" object with a url) carries its severity.  A "via"
# string names another vulnerable package, which has its own entry.
readonly AUDIT_SHAPE_FILTER='
    type == "object"
    and .auditReportVersion == 2
    and (.vulnerabilities | type == "object")
    and all(.vulnerabilities[];
        type == "object"
        and (.name | type == "string")
        and (.range | type == "string")
        and ((.nodes // []) | type == "array")
        and all((.nodes // [])[]; type == "string")
        and (.via | type == "array")
        and all(.via[];
            type == "string"
            or (type == "object"
                and ((.url | type) != "string" or (.severity | type == "string")))))'

readonly AUDIT_ERROR_FILTER='type == "object" and (.error | type == "object")'

# One line per advisory and installed version, read from the audited lockfile;
# a node the lockfile does not list falls back to the vulnerable range.
readonly AUDIT_FINDINGS_FILTER='
    (($lock[0] | objects | .packages | objects) // {}) as $packages
    | .vulnerabilities[]
    | . as $vulnerability
    | ([($vulnerability.nodes // [])[] | ($packages[.] | objects | .version | strings) // $vulnerability.range]
        | if length == 0 then [$vulnerability.range] else unique end)[] as $version
    | $vulnerability.via[]
    | select(type == "object" and (.url | type == "string"))
    | [$vulnerability.name, $version, .severity, .url, $project]
    | @tsv'

# scan_npm <label> — audits the checked-out commit's tracked package-lock.json
# files and prints their findings, then npm's status line.  pnpm and yarn
# lockfiles are not audited.
scan_npm() {
    local label="$1"

    local -a lockfiles=()
    mapfile -d '' -t lockfiles < <(git -C "$repo_root" ls-files -z \
        | grep -z -E '(^|/)package-lock\.json$' \
        | grep -z -v -E '(^|/)node_modules/' \
        | LC_ALL=C sort -z)
    if (( ${#lockfiles[@]} == 0 )); then
        echo "Scan: $label has no package-lock.json" >&2
        report_status npm "$label" not_applicable
        return 0
    fi

    local log="$work_dir/npm-$label.log"
    local report="$work_dir/npm-$label.json"
    local findings="$work_dir/npm-$label.findings"
    : > "$findings"

    local lockfile dir limit rc
    for lockfile in "${lockfiles[@]}"; do
        dir="$(dirname "$lockfile")"
        limit="$(step_limit "$SCAN_AUDIT_TIMEOUT_SECONDS")"
        if (( limit <= 0 )); then
            echo "Scan: no time left to audit $lockfile" >&2
            report_status npm "$label" failed tool_error
            return 0
        fi
        echo "Scan: auditing $lockfile" >&2
        rc=0
        # Strict mode off: a packageManager pin naming pnpm or yarn would make
        # Corepack refuse to run npm; Corepack's default npm audits instead.
        (cd "$repo_root/$dir" \
            && COREPACK_ENABLE_STRICT=0 timeout --kill-after=10 "$limit" \
                npm audit --package-lock-only --json) > "$report" 2> "$log" || rc=$?
        cat "$log" >&2
        # npm exits non-zero whenever it finds a vulnerability, so the report's
        # shape, not the exit code, decides.
        if json_matches "$AUDIT_SHAPE_FILTER" "$report"; then
            if ! jq -r --slurpfile lock "$repo_root/$lockfile" --arg project "$lockfile" \
                "$AUDIT_FINDINGS_FILTER" "$report" >> "$findings" 2> "$log"; then
                cat "$log" >&2
                echo "Scan: could not read $lockfile" >&2
                report_status npm "$label" failed malformed_output
                return 0
            fi
            continue
        fi
        cat "$report" >&2
        if (( rc == 124 || rc == 137 )); then
            echo "Scan: npm audit exceeded ${limit}s for $lockfile" >&2
            report_status npm "$label" failed tool_error
            return 0
        fi
        if json_matches "$AUDIT_ERROR_FILTER" "$report"; then
            echo "Scan: npm audit failed for $lockfile with exit code $rc" >&2
            report_status npm "$label" failed tool_error
            return 0
        fi
        echo "Scan: npm audit printed unexpected output for $lockfile" >&2
        report_status npm "$label" failed malformed_output
        return 0
    done

    # An advisory npm reports through several paths prints once per installed version.
    report_scanned npm "$label" "$findings"
}

# scan_commit <label> <sha> <tool>... — checks out one commit and audits it with each named tool.
scan_commit() {
    local label="$1"
    local sha="$2"
    shift 2
    local tool

    echo "Scan: $label at $sha with $*" >&2
    if ! git -C "$repo_root" checkout --quiet --detach --force "$sha" || ! git -C "$repo_root" clean -fdxq; then
        for tool in "$@"; do
            report_status "$tool" "$label" failed tool_error
        done
        return 0
    fi

    for tool in "$@"; do
        "scan_$tool" "$label"
    done
}

scan_commit head "$REVIEW_COMMIT" "${SCAN_TOOLS[@]}"

base_tools=()
for tool in "${SCAN_TOOLS[@]}"; do
    if [[ "${clean_head[$tool]:-}" == true ]]; then
        echo "Scan: $tool scanned clean at head; skipping the base" >&2
    else
        base_tools+=("$tool")
    fi
done
if (( ${#base_tools[@]} > 0 )); then
    scan_commit base "$merge_base" "${base_tools[@]}"
fi
