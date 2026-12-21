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

readonly PLAYWRIGHT_DOTNET_INSTALL_TIMEOUT_SECONDS="${PLAYWRIGHT_DOTNET_INSTALL_TIMEOUT_SECONDS:-300}"

# NuGet stores a package under its normalised version (1.49 -> 1.49.0, no
# build metadata, lowercase), so the driver path is built from that form.
normalise_nuget_version() {
    local version="${1%%+*}"
    local release="${version%%-*}" prerelease=""
    [[ "$version" == *-* ]] && prerelease="-${version#*-}"
    [[ "$release" =~ ^[0-9]+(\.[0-9]+){0,3}$ ]] || return 1
    local major minor patch revision
    IFS=. read -r major minor patch revision <<< "$release"
    local normalised="$((10#$major)).$((10#${minor:-0})).$((10#${patch:-0}))"
    if [[ -n "$revision" ]] && (( 10#$revision != 0 )); then
        normalised+=".$((10#$revision))"
    fi
    printf '%s' "${normalised}${prerelease,,}"
}

# ---------------------------------------------------------------------------
# install_playwright_dotnet_browser <workspace-root>
#
# Playwright .NET launches the chromium build pinned to its package version,
# which the image's playwright-core build is not.  A repository that references
# Microsoft.Playwright gets that version's chromium and headless shell in a
# per-run directory under $HOME (the image's directory is read-only), seeded
# with symlinks to the image's builds so Node playwright-core keeps finding its
# own, and points the driver at the image's node.  The package is restored
# through RestoreConfigFile when set, because its .playwright driver runs the
# install.  Never fails the run.
# ---------------------------------------------------------------------------
install_playwright_dotnet_browser() {
    local root="$1"
    local reference='Include="Microsoft\.Playwright(\.NUnit|\.MSTest|\.Xunit)?"'

    local files
    files="$(find "$root" -type d -name node_modules -prune -o -type f \
        \( -name '*.csproj' -o -name Directory.Packages.props \) -print 2> /dev/null)"
    [[ -n "$files" ]] || return 0

    local lines
    lines="$(printf '%s\n' "$files" | xargs -d '\n' grep -hE "$reference" 2> /dev/null)" || true
    [[ -n "$lines" ]] || return 0

    local version
    version="$(printf '%s\n' "$lines" \
        | sed -nE 's/.*[[:space:]]Version="([0-9][0-9A-Za-z.+-]*)".*/\1/p' | sort -V | tail -n 1)"
    if [[ -z "$version" ]] || ! version="$(normalise_nuget_version "$version")"; then
        echo "Playwright .NET: version not resolved" >&2
        return 0
    fi

    local browsers_dir="$HOME/.foundry/playwright-browsers"
    local work_dir
    work_dir="$(mktemp -d 2> /dev/null)" || { echo "Playwright .NET: install for ${version} failed with exit code 1" >&2; return 0; }

    mkdir -p "$browsers_dir"
    local build
    if [[ -n "${PLAYWRIGHT_BROWSERS_PATH:-}" && -d "$PLAYWRIGHT_BROWSERS_PATH" ]]; then
        for build in "$PLAYWRIGHT_BROWSERS_PATH"/*; do
            [[ -e "$build" ]] && ln -sfn "$build" "$browsers_dir/$(basename "$build")"
        done
    fi

    local config_args=()
    if [[ -n "${RestoreConfigFile:-}" ]]; then
        config_args=(--configfile "$RestoreConfigFile")
    fi
    local packages="${NUGET_PACKAGES:-$HOME/.nuget/packages}"

    # Output goes to a file rather than a pipe: child processes can outlive the
    # timeout and would hold a pipe open.
    local log rc=0
    log="$work_dir/install.log"
    cat > "$work_dir/Driver.csproj" <<CSPROJ
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
  <ItemGroup><PackageReference Include="Microsoft.Playwright" Version="${version}" /></ItemGroup>
</Project>
CSPROJ
    # Garbage collection would delete the symlinked image builds, because the
    # per-run .links lists only this driver.
    (cd "$work_dir" && timeout --kill-after=10 "$PLAYWRIGHT_DOTNET_INSTALL_TIMEOUT_SECONDS" bash -c '
        dotnet restore Driver.csproj "${@:4}" && \
        PLAYWRIGHT_BROWSERS_PATH="$1" PLAYWRIGHT_SKIP_BROWSER_GC=1 \
            node "$2/microsoft.playwright/$3/.playwright/package/cli.js" install chromium
    ' _ "$browsers_dir" "$packages" "$version" "${config_args[@]}" > "$log" 2>&1) || rc=$?
    cat "$log" >&2
    rm -rf "$work_dir"

    if (( rc == 124 || rc == 137 )); then
        echo "Playwright .NET: install for ${version} exceeded ${PLAYWRIGHT_DOTNET_INSTALL_TIMEOUT_SECONDS}s" >&2
    elif (( rc != 0 )); then
        echo "Playwright .NET: install for ${version} failed with exit code ${rc}" >&2
    else
        export PLAYWRIGHT_BROWSERS_PATH="$browsers_dir"
        # The driver's bundled node needs libatomic.so.1, which the image lacks,
        # so Playwright .NET would exit before launching any browser.
        PLAYWRIGHT_NODEJS_PATH="$(command -v node)"
        export PLAYWRIGHT_NODEJS_PATH
        echo "Playwright .NET: chromium for ${version} installed" >&2
    fi
    return 0
}
