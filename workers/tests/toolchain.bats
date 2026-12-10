#!/usr/bin/env bats
# Tests for toolchain.sh. Every tool is a stub in a per-test directory, and PATH holds only that
# directory, which holds the few utilities the script itself needs, so the host's real tools never leak in.

bats_require_minimum_version 1.5.0

SCRIPT="$(cd "$(dirname "$BATS_TEST_FILENAME")/.." && pwd)/toolchain.sh"

setup() {
    STUB_DIR="$BATS_TEST_TMPDIR/bin"
    mkdir -p "$STUB_DIR"
    local tool
    for tool in jq timeout; do
        ln -s "$(command -v "$tool")" "$STUB_DIR/$tool"
    done
    SLEEP_BIN="$(command -v sleep)"

    CLAUDE_CODE_DIR="$BATS_TEST_TMPDIR/claude-code"
    NPM_ROOT="$BATS_TEST_TMPDIR/npm-global"

    export FOUNDRY_TOOLCHAIN_CLAUDE_CODE_DIR="$CLAUDE_CODE_DIR"
    export FOUNDRY_TOOLCHAIN_TIMEOUT=1
    unset CHROME_BIN
}

# run_script [run flags]: runs the script with PATH limited to the stub directory.
run_script() {
    run "$@" env PATH="$STUB_DIR" "$SCRIPT"
}

# stub <name> <stdout>: an executable printing <stdout> and exiting 0.
stub() {
    printf '#!/bin/bash\nprintf "%%s\\n" %q\n' "$2" >"$STUB_DIR/$1"
    chmod +x "$STUB_DIR/$1"
}

# package <path> <version>: a package.json declaring <version>.
package() {
    mkdir -p "$1"
    printf '{"name":"pkg","version":"%s"}\n' "$2" >"$1/package.json"
}

stub_every_tool() {
    stub node "v22.22.3"
    package "$CLAUDE_CODE_DIR/node_modules/@anthropic-ai/claude-code" "2.1.319"
    stub dotnet "10.0.404 [/usr/share/dotnet/sdk]"
    stub csharp-ls "csharp-ls, 0.28.0 (Release)+0123abcd"
    stub aspire "17.0.1+abcdef0123"
    stub ruby "ruby 3.1.2p20 (2022-04-12 revision 4491bb740a) [x86_64-linux-gnu]"
    stub npm "$NPM_ROOT"
    package "$NPM_ROOT/@angular/cli" "21.2.30"
    stub chromium "Chromium 156.0.8078.79"
    export CHROME_BIN="$STUB_DIR/chromium"
    stub docker "Docker version 29.9.3, build 1a2b3c4"
    package "$CLAUDE_CODE_DIR/node_modules/playwright-core" "1.65.1"
    package "$CLAUDE_CODE_DIR/node_modules/corepack" "0.36.0"
    package "$CLAUDE_CODE_DIR/node_modules/bats" "1.13.0"
    package "$CLAUDE_CODE_DIR/node_modules/markdownlint-cli2" "0.24.2"
    package "$CLAUDE_CODE_DIR/node_modules/renovate" "42.99.0"
    printf '#!/bin/bash\nprintf "gh version 2.63.0 (2024-11-27)\\nhttps://github.com/cli/cli/releases/tag/v2.63.0\\n"\n' >"$STUB_DIR/gh"
    chmod +x "$STUB_DIR/gh"
    stub glab "glab 1.46.1 (abcdef0)"
    stub git "git version 2.39.5"
}

# json_of <output>: the JSON after the FOUNDRY_TOOLCHAIN marker.
json_of() {
    printf '%s' "${1#FOUNDRY_TOOLCHAIN }"
}

@test "every present tool is reported with its version, in order" {
    stub_every_tool

    run_script --separate-stderr

    [ "$status" -eq 0 ]
    expected='[{"name":"node","version":"22.22.3"},{"name":"claude-code","version":"2.1.319"},{"name":"dotnet-sdk","version":"10.0.404"},{"name":"csharp-ls","version":"0.28.0"},{"name":"aspire-cli","version":"17.0.1+abcdef0123"},{"name":"ruby","version":"3.1.2"},{"name":"angular-cli","version":"21.2.30"},{"name":"chromium","version":"156.0.8078.79"},{"name":"docker","version":"29.9.3"},{"name":"playwright-core","version":"1.65.1"},{"name":"corepack","version":"0.36.0"},{"name":"bats","version":"1.13.0"},{"name":"markdownlint-cli2","version":"0.24.2"},{"name":"renovate","version":"42.99.0"},{"name":"gh","version":"2.63.0"},{"name":"glab","version":"1.46.1"},{"name":"git","version":"2.39.5"}]'
    [ "$output" = "FOUNDRY_TOOLCHAIN $expected" ]
}

@test "an absent tool is omitted, not an error" {
    stub_every_tool
    rm "$STUB_DIR/docker"
    rm -r "$CLAUDE_CODE_DIR/node_modules/playwright-core"

    run_script --separate-stderr

    [ "$status" -eq 0 ]
    names="$(json_of "$output" | jq -r '[.[].name] | join(",")')"
    [ "$names" = "node,claude-code,dotnet-sdk,csharp-ls,aspire-cli,ruby,angular-cli,chromium,corepack,bats,markdownlint-cli2,renovate,gh,glab,git" ]
}

@test "an absent corepack package omits only corepack" {
    stub_every_tool
    rm -r "$CLAUDE_CODE_DIR/node_modules/corepack"

    run_script --separate-stderr

    [ "$status" -eq 0 ]
    json_of "$output" | jq -e 'map(.name) | index("corepack") == null and index("playwright-core") != null and length == 16'
}

@test "an absent bats package omits only bats" {
    stub_every_tool
    rm -r "$CLAUDE_CODE_DIR/node_modules/bats"

    run_script --separate-stderr

    [ "$status" -eq 0 ]
    json_of "$output" | jq -e 'map(.name) | index("bats") == null and index("corepack") != null and index("playwright-core") != null and length == 16'
}

@test "an absent markdownlint-cli2 package omits only markdownlint-cli2" {
    stub_every_tool
    rm -r "$CLAUDE_CODE_DIR/node_modules/markdownlint-cli2"

    run_script --separate-stderr

    [ "$status" -eq 0 ]
    json_of "$output" | jq -e 'map(.name) | index("markdownlint-cli2") == null and index("bats") != null and index("playwright-core") != null and length == 16'
}

@test "an absent renovate package omits only renovate" {
    stub_every_tool
    rm -r "$CLAUDE_CODE_DIR/node_modules/renovate"

    run_script --separate-stderr

    [ "$status" -eq 0 ]
    json_of "$output" | jq -e 'map(.name) | index("renovate") == null and index("markdownlint-cli2") != null and index("playwright-core") != null and length == 16'
}

@test "no tools at all yields an empty list" {
    run_script --separate-stderr

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_TOOLCHAIN []" ]
}

@test "a tool whose version command fails is omitted" {
    stub_every_tool
    printf '#!/bin/bash\necho "dotnet: broken" >&2\nexit 3\n' >"$STUB_DIR/dotnet"

    run_script --separate-stderr

    [ "$status" -eq 0 ]
    json_of "$output" | jq -e 'map(.name) | index("dotnet-sdk") == null'
    json_of "$output" | jq -e 'map(.name) | index("csharp-ls") != null'
}

@test "a tool whose version command hangs is omitted after the timeout" {
    stub_every_tool
    printf '#!/bin/bash\nexec %q 30\n' "$SLEEP_BIN" >"$STUB_DIR/csharp-ls"

    SECONDS=0
    run_script --separate-stderr
    elapsed=$SECONDS

    [ "$status" -eq 0 ]
    [ "$elapsed" -lt 10 ]
    json_of "$output" | jq -e 'map(.name) | index("csharp-ls") == null'
    json_of "$output" | jq -e 'map(.name) | index("git") != null'
}

@test "the output is exactly one line of valid JSON, even when tools write to stderr" {
    stub_every_tool
    printf '#!/bin/bash\necho noise >&2\necho "git version 2.39.5"\n' >"$STUB_DIR/git"

    run_script

    [ "$status" -eq 0 ]
    [ "${#lines[@]}" -eq 1 ]
    [[ "${lines[0]}" == "FOUNDRY_TOOLCHAIN "* ]]
    json_of "${lines[0]}" | jq -e 'type == "array" and length == 17'
}

@test "an unset CHROME_BIN omits chromium" {
    stub_every_tool
    unset CHROME_BIN

    run_script --separate-stderr

    [ "$status" -eq 0 ]
    json_of "$output" | jq -e 'map(.name) | index("chromium") == null'
}

# The line format of `dotnet --list-sdks`, captured from the worker image (SDKs 10.0.404 and 11.0.100):
#   10.0.404 [/usr/share/dotnet/sdk]
@test "every SDK in dotnet --list-sdks is reported as its own dotnet-sdk entry" {
    stub_every_tool
    printf '#!/bin/bash\n[ "$1" = --list-sdks ] || exit 1\nprintf "10.0.404 [/usr/share/dotnet/sdk]\\n11.0.100 [/usr/share/dotnet/sdk]\\n"\n' >"$STUB_DIR/dotnet"
    chmod +x "$STUB_DIR/dotnet"

    run_script --separate-stderr

    [ "$status" -eq 0 ]
    sdks="$(json_of "$output" | jq -c '[.[] | select(.name == "dotnet-sdk") | .version]')"
    [ "$sdks" = '["10.0.404","11.0.100"]' ]
}

@test "a version-numbered SDK path does not leak into the reported version" {
    stub_every_tool
    stub dotnet "11.0.100-rc.2.26512.3 [/opt/dotnet-12.0.1/sdk]"

    run_script --separate-stderr

    [ "$status" -eq 0 ]
    sdks="$(json_of "$output" | jq -c '[.[] | select(.name == "dotnet-sdk") | .version]')"
    [ "$sdks" = '["11.0.100-rc.2.26512.3"]' ]
}
