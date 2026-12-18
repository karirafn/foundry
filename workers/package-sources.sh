#!/bin/bash
# Package-source helpers shared by the worker entrypoint and the dependency scan
# (scan/scan.sh).  Sourced, never executed: it only defines functions and one
# constant.  The image installs it at /opt/foundry/package-sources.sh;
# FOUNDRY_PACKAGE_SOURCES_SCRIPT redirects it for the bats suites.

# ---------------------------------------------------------------------------
# fail_bootstrap <stage> <detail>
#
# Prints the bootstrap-failure sentinel line to stderr so Foundry's log parser
# can classify the failure.  The sentinel format is the single source of truth:
#   FOUNDRY_BOOTSTRAP_FAILED stage=<stage> detail=<detail>
#
# <detail> is collapsed to a single line (newlines replaced with spaces) so the
# parser's line-oriented scan always finds the complete sentinel on one line.
# ---------------------------------------------------------------------------
fail_bootstrap() {
    local stage="$1"
    local detail
    detail="$(printf '%s' "${2:-}" | tr '\n' ' ')"
    printf 'FOUNDRY_BOOTSTRAP_FAILED stage=%s detail=%s\n' "$stage" "$detail" >&2
}

# ---------------------------------------------------------------------------
# check_package_proxy <url>
#
# Requests <url> once, unauthenticated, within PACKAGE_PROXY_TIMEOUT_SECONDS.
# Any HTTP response, whatever its status (the proxy answers 404 at its base
# path), means the proxy is reachable; only no response at all (DNS failure,
# refused or unreachable connection, timeout) fails.  -q skips any curlrc and
# nothing passes a credential, so the Run Source Token is never sent.
# ---------------------------------------------------------------------------
# Guarded so sourcing this file a second time does not fail on the readonly.
if [[ "$(declare -p PACKAGE_PROXY_TIMEOUT_SECONDS 2> /dev/null)" != "declare -r"* ]]; then
    readonly PACKAGE_PROXY_TIMEOUT_SECONDS=10
fi

check_package_proxy() {
    local url="$1"
    local status
    status="$(curl -q --silent --output /dev/null --write-out '%{http_code}' \
        --max-time "$PACKAGE_PROXY_TIMEOUT_SECONDS" "$url" 2> /dev/null)" || true

    if [[ -n "$status" && "$status" != "000" ]]; then
        echo "Package sources: the package proxy answered (HTTP $status)" >&2
        return 0
    fi

    local authority="${url#*://}"
    authority="${authority%%/*}"
    local host="${authority%:*}"
    local port="${authority##*:}"
    if [[ "$authority" != *:* ]]; then
        host="$authority"
        port="80"
    fi
    fail_bootstrap "package-sources" "no HTTP response from the package proxy at $host:$port within ${PACKAGE_PROXY_TIMEOUT_SECONDS}s; this run could not restore its packages"
    return 1
}

write_package_source_config() {
    PACKAGE_SOURCES_DECLARED=""
    if [[ -z "${FOUNDRY_NUGET_CONFIG+set}" ]]; then
        return 0
    fi
    # Foundry owns this run's restore path even when the config does not decode,
    # so prepare_csharp_lsp fails a full run whose restore then fails.
    if [[ -n "$FOUNDRY_NUGET_CONFIG" ]]; then
        PACKAGE_SOURCES_DECLARED=1
    fi

    # The config carries the run's Run Source Token, so the variable never
    # outlives this step, whatever becomes of it.
    local encoded="$FOUNDRY_NUGET_CONFIG"
    unset FOUNDRY_NUGET_CONFIG

    local dir="$HOME/.foundry"
    local file="$dir/nuget.config"
    if [[ -z "$encoded" ]] \
        || ! (umask 077 && mkdir -p "$dir" && printf '%s' "$encoded" | base64 -d > "$file.partial" 2> /dev/null) \
        || [[ ! -s "$file.partial" ]] \
        || ! chmod 0600 "$file.partial" \
        || ! mv -f "$file.partial" "$file"; then
        rm -f "$file.partial"
        echo "Package sources: FOUNDRY_NUGET_CONFIG unreadable" >&2
        return 0
    fi

    # MSBuild reads environment variables as properties, so every restore, build,
    # test and add package in this run reads this config instead of the
    # repository's own.
    export RestoreConfigFile="$file"
    echo "Package sources: restoring through Foundry" >&2
}

readonly DOTNET_TOOL_RESTORE_TIMEOUT_SECONDS=300

# ---------------------------------------------------------------------------
# restore_dotnet_tools <workspace-root>
#
# Restores the repository's root tool manifest once.  `dotnet tool restore`
# ignores RestoreConfigFile, so the generated config is passed with
# --configfile.  Never fails the run: a failure is logged and the run goes on.
# ---------------------------------------------------------------------------
restore_dotnet_tools() {
    local root="$1"
    [[ -f "$root/.config/dotnet-tools.json" ]] || return 0

    local config_args=()
    if [[ -n "${RestoreConfigFile:-}" ]]; then
        config_args=(--configfile "$RestoreConfigFile")
    fi

    # Output goes to a file rather than a pipe: MSBuild node processes can
    # outlive dotnet and would hold a pipe open past the timeout.
    local restore_log rc=0
    restore_log="$(mktemp 2> /dev/null)" || restore_log=/dev/null
    (cd "$root" && timeout --kill-after=10 "$DOTNET_TOOL_RESTORE_TIMEOUT_SECONDS" \
        dotnet tool restore "${config_args[@]}" > "$restore_log" 2>&1) || rc=$?
    cat "$restore_log" >&2
    [[ "$restore_log" == /dev/null ]] || rm -f "$restore_log"

    if (( rc == 124 || rc == 137 )); then
        echo "Dotnet tools: restore exceeded ${DOTNET_TOOL_RESTORE_TIMEOUT_SECONDS}s" >&2
    elif (( rc != 0 )); then
        echo "Dotnet tools: restore failed with exit code ${rc}" >&2
    else
        echo "Dotnet tools: restored" >&2
    fi
    return 0
}
