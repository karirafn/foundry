#!/usr/bin/env bats
# Tests for the shared role plugin's Language Rule loader (workers/roles/shared/hooks/load-language-rules.sh).
# Each test feeds the hook the PostToolUse (Read, Edit) or PreToolUse (Write) JSON Claude Code sends on stdin, against
# the repository's own workers/languages tree and a per-test workspace of fixture projects.

bats_require_minimum_version 1.5.0

WORKERS_DIR="$(cd "$(dirname "$BATS_TEST_FILENAME")/.." && pwd)"
SHARED_PLUGIN="$WORKERS_DIR/roles/shared"
HOOK="$SHARED_PLUGIN/hooks/load-language-rules.sh"
RULE="$WORKERS_DIR/languages/csharp/rules/csharp-unions.md"

setup() {
    export FOUNDRY_LANGUAGES_DIR="$WORKERS_DIR/languages"
    export FOUNDRY_LANGUAGE_RULES_DIR="$BATS_TEST_TMPDIR/state"
    export WORKER_LANGUAGE_RULES=on
    unset CLAUDE_PROJECT_DIR FOUNDRY_LANGUAGE_RULES_MSBUILD_TIMEOUT
    WORKSPACE="$BATS_TEST_TMPDIR/workspace"
    mkdir -p "$WORKSPACE"
    export FAKE_BIN_DIR="$BATS_TEST_TMPDIR/bin"
    mkdir -p "$FAKE_BIN_DIR"
    export PATH="$FAKE_BIN_DIR:$PATH"
    make_fake_dotnet
}

# Fake dotnet: answers `dotnet msbuild <csproj> -getProperty:TargetFramework -getProperty:TargetFrameworks` with the
# two properties read from the csproj, in the JSON shape SDK 11.0.100 printed for that command (captured on a
# multi-targeting project: {"Properties": {"TargetFramework": "", "TargetFrameworks": "net10.0;net11.0"}}).
# Appends each call to $BATS_TEST_TMPDIR/dotnet_calls. FAKE_DOTNET_EXIT makes it fail; FAKE_DOTNET_SLEEP delays it.
make_fake_dotnet() {
    cat > "$FAKE_BIN_DIR/dotnet" <<EOF
#!/bin/bash
printf '%s\n' "\$*" >> "$BATS_TEST_TMPDIR/dotnet_calls"
[[ -n "\${FAKE_DOTNET_SLEEP:-}" ]] && sleep "\$FAKE_DOTNET_SLEEP"
if [[ -n "\${FAKE_DOTNET_EXIT:-}" ]]; then
    echo "error MSB1009: Project file does not exist." >&2
    exit "\$FAKE_DOTNET_EXIT"
fi
single=\$(sed -n 's:.*<TargetFramework>\(.*\)</TargetFramework>.*:\1:p' "\$2")
multi=\$(sed -n 's:.*<TargetFrameworks>\(.*\)</TargetFrameworks>.*:\1:p' "\$2")
[[ -n "\${FAKE_DOTNET_TFM+set}" ]] && single="\$FAKE_DOTNET_TFM"
jq -n --arg single "\$single" --arg multi "\$multi" '{Properties: {TargetFramework: \$single, TargetFrameworks: \$multi}}'
EOF
    chmod +x "$FAKE_BIN_DIR/dotnet"
}

# make_project <relative csproj path> <property> <value>: writes an SDK project setting one target framework property.
make_project() {
    mkdir -p "$WORKSPACE/$(dirname "$1")"
    printf '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><%s>%s</%s></PropertyGroup></Project>\n' "$2" "$3" "$2" \
        > "$WORKSPACE/$1"
}

# run_hook <event> <tool> <relative file path>: runs the hook on that event for a file in the workspace.
run_hook() {
    local payload
    payload=$(jq -cn --arg event "$1" --arg tool "$2" --arg path "$WORKSPACE/$3" --arg cwd "$WORKSPACE" \
        '{hook_event_name: $event, tool_name: $tool, tool_input: {file_path: $path}, cwd: $cwd}')
    run --separate-stderr bash "$HOOK" <<< "$payload"
}

read_file() { run_hook PostToolUse Read "$1"; }
edit_file() { run_hook PostToolUse Edit "$1"; }
write_file() { run_hook PreToolUse Write "$1"; }

# The context the last PostToolUse run injected, or nothing.
injected() {
    [ -n "$output" ] || return 0
    jq -er '.hookSpecificOutput | select(.hookEventName == "PostToolUse") | .additionalContext' <<< "$output"
}

rule_body() {
    awk 'fence < 2 { if ($0 == "---") fence++; next } !started && $0 == "" { next } { started = 1; print }' "$RULE"
}

assert_nothing_injected() {
    [ "$status" -eq 0 ]
    [ -z "$output" ]
    [ -z "$stderr" ]
}

# --- wiring -----------------------------------------------------------------------

@test "hooks.json runs the loader after Read and Edit and before Write, each with a 60-second timeout" {
    local hooks_json="$SHARED_PLUGIN/hooks/hooks.json"
    local command='bash "${CLAUDE_PLUGIN_ROOT}/hooks/load-language-rules.sh"'
    run jq -e --arg command "$command" '
        ([.hooks.PostToolUse[] | select(.matcher == "Read|Edit") | .hooks[] | select(.command == $command and .timeout == 60)] | length == 1)
        and ([.hooks.PreToolUse[] | select(.matcher == "Write") | .hooks[] | select(.command == $command and .timeout == 60)] | length == 1)' \
        "$hooks_json"
    [ "$status" -eq 0 ]
    bash -n "$HOOK"
}

@test "the worst case of lock wait, msbuild timeout and kill grace stays under the hooks.json timeout" {
    local lock_wait msbuild_timeout kill_grace hook_timeout
    lock_wait=$(sed -n 's/^flock -w \([0-9]*\) 9.*/\1/p' "$HOOK")
    msbuild_timeout=$(sed -n 's/^readonly MSBUILD_TIMEOUT_SECONDS="${FOUNDRY_LANGUAGE_RULES_MSBUILD_TIMEOUT:-\([0-9]*\)}"/\1/p' "$HOOK")
    kill_grace=$(sed -n 's/.*timeout --kill-after=\([0-9]*\).*/\1/p' "$HOOK")
    hook_timeout=$(jq -r '.hooks.PostToolUse[0].hooks[0].timeout' "$SHARED_PLUGIN/hooks/hooks.json")
    [[ "$lock_wait" =~ ^[0-9]+$ && "$msbuild_timeout" =~ ^[0-9]+$ && "$kill_grace" =~ ^[0-9]+$ && "$hook_timeout" =~ ^[0-9]+$ ]]

    (( lock_wait + msbuild_timeout + kill_grace < hook_timeout ))
}

# --- injection --------------------------------------------------------------------

@test "a Read of a .cs file in a net11.0 project injects the rule body opening with its scope" {
    make_project src/App/App.csproj TargetFramework net11.0

    read_file src/App/Program.cs

    [ "$status" -eq 0 ]
    [ "$(injected)" = "$(printf 'Applies to: src/App/App.csproj (net11.0)\n\n%s' "$(rule_body)")" ]
}

@test "the injected rule carries no frontmatter" {
    make_project App.csproj TargetFramework net11.0

    read_file Program.cs

    [[ "$(injected)" != *"min-tfm"* ]]
    [[ "$(injected)" != *"knowledge-gap"* ]]
    [[ "$(injected)" == *"Load the \`csharp-unions\` skill"* ]]
}

@test "an Edit of a .cs file in a net11.0 project injects the rule" {
    make_project App.csproj TargetFramework net11.0

    edit_file Program.cs

    [[ "$(injected)" == "Applies to: App.csproj (net11.0)"* ]]
}

@test "a net11.0-windows project is covered" {
    make_project App.csproj TargetFramework net11.0-windows

    read_file Program.cs

    [[ "$(injected)" == "Applies to: App.csproj (net11.0-windows)"$'\n'* ]]
}

@test "a project targeting net11.0 and net12.0 is covered and named with both" {
    make_project App.csproj TargetFrameworks 'net11.0;net12.0'

    read_file Program.cs

    [[ "$(injected)" == "Applies to: App.csproj (net11.0;net12.0)"$'\n'* ]]
}

@test "the nearest project is the closest directory above the file holding a csproj" {
    make_project Outer.csproj TargetFramework net10.0
    make_project src/Inner/Inner.csproj TargetFramework net11.0

    read_file src/Inner/Deep/Folder/Thing.cs

    [[ "$(injected)" == "Applies to: src/Inner/Inner.csproj (net11.0)"$'\n'* ]]
}

@test "the rule is injected once: a later Read in the same project injects nothing" {
    make_project App.csproj TargetFramework net11.0
    read_file Program.cs

    read_file Other.cs

    assert_nothing_injected
}

@test "a resumed session's first Read injects nothing again, because delivery state lives on disk" {
    make_project App.csproj TargetFramework net11.0
    read_file Program.cs

    # A claude -c resume starts a new hook process against the same state directory.
    read_file Program.cs

    assert_nothing_injected
}

@test "a first touch of another covered project injects exactly one also-applies line" {
    make_project A/A.csproj TargetFramework net11.0
    make_project B/B.csproj TargetFramework net12.0
    read_file A/One.cs

    read_file B/Two.cs

    [ "$(injected)" = "csharp-unions also applies to B/B.csproj (net12.0)" ]
}

@test "a first touch of an uncovered project after delivery injects exactly one does-not-apply line" {
    make_project A/A.csproj TargetFramework net11.0
    make_project B/B.csproj TargetFrameworks 'net10.0;net11.0'
    read_file A/One.cs

    read_file B/Two.cs

    [ "$(injected)" = "csharp-unions does not apply to B/B.csproj (net10.0;net11.0)" ]
}

@test "a scope line is injected once per project" {
    make_project A/A.csproj TargetFramework net11.0
    make_project B/B.csproj TargetFramework net10.0
    read_file A/One.cs
    read_file B/Two.cs

    read_file B/Three.cs

    assert_nothing_injected
}

@test "each delivery appends a loaded line naming the rule, project and frameworks to the delivery log" {
    make_project A/A.csproj TargetFramework net11.0
    make_project B/B.csproj TargetFramework net11.0-windows
    read_file A/One.cs
    read_file B/Two.cs

    [ "$(cat "$FOUNDRY_LANGUAGE_RULES_DIR/delivery.log")" = "$(printf 'loaded\tcsharp-unions\tA/A.csproj\tnet11.0\nloaded\tcsharp-unions\tB/B.csproj\tnet11.0-windows')" ]
}

@test "msbuild is evaluated once per project for the run" {
    make_project App.csproj TargetFramework net10.0
    read_file One.cs

    read_file Two.cs

    [ "$(wc -l < "$BATS_TEST_TMPDIR/dotnet_calls")" -eq 1 ]
    [ "$(cat "$BATS_TEST_TMPDIR/dotnet_calls")" = "msbuild $WORKSPACE/App.csproj -getProperty:TargetFramework -getProperty:TargetFrameworks" ]
}

@test "msbuild resolves a target framework set only in Directory.Build.props" {
    rm "$FAKE_BIN_DIR/dotnet"
    command -v dotnet > /dev/null 2>&1 || skip "dotnet is not installed"
    printf '<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>\n' \
        > "$WORKSPACE/Directory.Build.props"
    mkdir -p "$WORKSPACE/src/App"
    printf '<Project Sdk="Microsoft.NET.Sdk"></Project>\n' > "$WORKSPACE/src/App/App.csproj"

    read_file src/App/Program.cs

    [[ "$(injected)" == "Applies to: src/App/App.csproj (net11.0)"$'\n'* ]]
}

# --- skips ------------------------------------------------------------------------

@test "a .cs file in a net10.0 project injects nothing" {
    make_project App.csproj TargetFramework net10.0

    read_file Program.cs

    assert_nothing_injected
}

@test "a .cs file in a net10.0;net11.0 project injects nothing" {
    make_project App.csproj TargetFrameworks 'net10.0;net11.0'

    read_file Program.cs

    assert_nothing_injected
}

@test "a .cs file in a netstandard2.0 project injects nothing" {
    make_project App.csproj TargetFramework netstandard2.0

    read_file Program.cs

    assert_nothing_injected
}

@test "a .cs file with no csproj above it injects nothing and never runs msbuild" {
    mkdir -p "$WORKSPACE/scripts"

    read_file scripts/app.cs

    assert_nothing_injected
    [ ! -f "$BATS_TEST_TMPDIR/dotnet_calls" ]
}

@test "a .cs file whose nearest folder holds two csproj files injects nothing" {
    make_project Root.csproj TargetFramework net11.0
    make_project src/App.csproj TargetFramework net11.0
    make_project src/App.Tests.csproj TargetFramework net11.0

    read_file src/Program.cs

    assert_nothing_injected
}

@test "a file with another extension injects nothing" {
    make_project App.csproj TargetFramework net11.0

    read_file README.md

    assert_nothing_injected
}

@test "a file outside the workspace injects nothing" {
    make_project App.csproj TargetFramework net11.0
    local payload
    payload=$(jq -cn --arg cwd "$WORKSPACE/sub" --arg path "$WORKSPACE/Program.cs" \
        '{hook_event_name: "PostToolUse", tool_name: "Read", tool_input: {file_path: $path}, cwd: $cwd}')
    mkdir -p "$WORKSPACE/sub"

    run --separate-stderr bash "$HOOK" <<< "$payload"

    assert_nothing_injected
}

@test "a dot-dot path escaping the workspace to a covered project injects nothing and never runs msbuild" {
    mkdir -p "$BATS_TEST_TMPDIR/outside"
    printf '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>\n' \
        > "$BATS_TEST_TMPDIR/outside/Outside.csproj"
    local payload
    payload=$(jq -cn --arg cwd "$WORKSPACE" --arg path "$WORKSPACE/../outside/a.cs" \
        '{hook_event_name: "PostToolUse", tool_name: "Read", tool_input: {file_path: $path}, cwd: $cwd}')

    run --separate-stderr bash "$HOOK" <<< "$payload"

    assert_nothing_injected
    [ ! -f "$BATS_TEST_TMPDIR/dotnet_calls" ]
}

@test "a dot-dot path that stays inside the workspace is normalised and still injects" {
    make_project src/App/App.csproj TargetFramework net11.0

    read_file src/Other/../App/Program.cs

    [ "$status" -eq 0 ]
    [[ "$(injected)" == "Applies to: src/App/App.csproj (net11.0)"$'\n'* ]]
}

@test "a relative file path resolves against the workspace" {
    make_project src/App/App.csproj TargetFramework net11.0
    local payload
    payload=$(jq -cn --arg cwd "$WORKSPACE" \
        '{hook_event_name: "PostToolUse", tool_name: "Read", tool_input: {file_path: "src/App/Program.cs"}, cwd: $cwd}')

    run --separate-stderr bash "$HOOK" <<< "$payload"

    [[ "$(injected)" == "Applies to: src/App/App.csproj (net11.0)"$'\n'* ]]
}

@test "without WORKER_LANGUAGE_RULES=on nothing is injected, as for triage, postmortem and retrospective runs" {
    unset WORKER_LANGUAGE_RULES
    make_project App.csproj TargetFramework net11.0

    read_file Program.cs

    assert_nothing_injected
    [ ! -f "$BATS_TEST_TMPDIR/dotnet_calls" ]
}

@test "without WORKER_LANGUAGE_RULES=on a first Write is not blocked" {
    unset WORKER_LANGUAGE_RULES
    make_project App.csproj TargetFramework net11.0

    write_file New.cs

    assert_nothing_injected
}

# --- failing open -----------------------------------------------------------------

@test "a failing msbuild injects nothing, exits 0 and logs the failure" {
    make_project App.csproj TargetFramework net11.0
    export FAKE_DOTNET_EXIT=1

    read_file Program.cs

    assert_nothing_injected
    [ "$(cat "$FOUNDRY_LANGUAGE_RULES_DIR/delivery.log")" = "$(printf 'failed\tcsharp-unions\ttarget framework of App.csproj did not resolve')" ]
}

@test "an msbuild that exceeds its timeout injects nothing and exits 0" {
    make_project App.csproj TargetFramework net11.0
    export FAKE_DOTNET_SLEEP=10 FOUNDRY_LANGUAGE_RULES_MSBUILD_TIMEOUT=1

    read_file Program.cs

    assert_nothing_injected
    grep -q "^failed	csharp-unions	" "$FOUNDRY_LANGUAGE_RULES_DIR/delivery.log"
}

@test "a resolved target framework containing a control character is treated as unresolved" {
    make_project App.csproj TargetFramework net11.0
    local newline=$'net11.0\nnet9.0' tab=$'net11.0\tnet9.0'
    local value
    for value in "$newline" "$tab"; do
        export FOUNDRY_LANGUAGE_RULES_DIR="$BATS_TEST_TMPDIR/state-$RANDOM"
        export FAKE_DOTNET_TFM="$value"

        read_file Program.cs

        assert_nothing_injected
        [ "$(cat "$FOUNDRY_LANGUAGE_RULES_DIR/tfm-cache")" = "$(printf '%s\t!error' "$WORKSPACE/App.csproj")" ]
        [ "$(cat "$FOUNDRY_LANGUAGE_RULES_DIR/delivery.log")" = "$(printf 'failed\tcsharp-unions\ttarget framework of App.csproj did not resolve')" ]
    done
}

@test "a project whose msbuild failed is not evaluated again and does not block a Write" {
    make_project App.csproj TargetFramework net11.0
    export FAKE_DOTNET_EXIT=1
    read_file Program.cs

    write_file New.cs

    assert_nothing_injected
    [ "$(wc -l < "$BATS_TEST_TMPDIR/dotnet_calls")" -eq 1 ]
}

@test "a malformed payload injects nothing and exits 0" {
    run --separate-stderr bash "$HOOK" <<< "not json"

    assert_nothing_injected
}

@test "an unwritable state directory injects nothing and exits 0" {
    make_project App.csproj TargetFramework net11.0
    : > "$BATS_TEST_TMPDIR/not-a-dir"
    export FOUNDRY_LANGUAGE_RULES_DIR="$BATS_TEST_TMPDIR/not-a-dir/state"

    read_file Program.cs

    assert_nothing_injected
}

@test "a rule with a predicate outside the allowlist is never injected and its failure is logged" {
    local languages="$BATS_TEST_TMPDIR/languages"
    mkdir -p "$languages/csharp/rules"
    printf -- '---\nextension: cs\nmin-tfm: 11\npath: src/**\n---\n\nBody.\n' > "$languages/csharp/rules/odd.md"
    export FOUNDRY_LANGUAGES_DIR="$languages"
    make_project App.csproj TargetFramework net11.0

    read_file Program.cs

    assert_nothing_injected
    [ "$(cat "$FOUNDRY_LANGUAGE_RULES_DIR/delivery.log")" = "$(printf 'failed\todd\tunknown predicate path')" ]
}

# --- block once on Write ------------------------------------------------------------

@test "a first Write into a covered project before delivery is blocked with the rule and its scope" {
    make_project App.csproj TargetFramework net11.0

    write_file New.cs

    [ "$status" -eq 2 ]
    [ -z "$output" ]
    [[ "$stderr" == "Applies to: App.csproj (net11.0)"$'\n\n'"$(rule_body)"* ]]
}

@test "the retried Write after a block passes" {
    make_project App.csproj TargetFramework net11.0
    write_file New.cs

    write_file New.cs

    assert_nothing_injected
}

@test "a first Write into another covered project after delivery is blocked with only the also-applies line" {
    make_project A/A.csproj TargetFramework net11.0
    make_project B/B.csproj TargetFramework net11.0
    read_file A/One.cs

    write_file B/New.cs

    [ "$status" -eq 2 ]
    [[ "$stderr" == "csharp-unions also applies to B/B.csproj (net11.0)"$'\n\n'* ]]
    [[ "$stderr" != *"Applies to:"* ]]
}

@test "a Write into a project whose scope was delivered passes" {
    make_project App.csproj TargetFramework net11.0
    read_file Program.cs

    write_file New.cs

    assert_nothing_injected
}

@test "a Write into an uncovered project passes" {
    make_project App.csproj TargetFramework net10.0

    write_file New.cs

    assert_nothing_injected
}

@test "a Write into a new project whose csproj does not exist yet passes" {
    write_file src/NewProject/Program.cs

    assert_nothing_injected
}

@test "a Read after the block injects nothing again" {
    make_project App.csproj TargetFramework net11.0
    write_file New.cs

    read_file New.cs

    assert_nothing_injected
}
