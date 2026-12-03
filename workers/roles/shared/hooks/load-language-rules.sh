#!/usr/bin/env bash
# Language Rule loader (ADR 0135): PostToolUse on Read|Edit, PreToolUse on Write.
#
# Armed only when WORKER_LANGUAGE_RULES=on, which Foundry sets for roles whose
# WorkerRole.CarriesLanguageRules is true. Each rule under
# <languages>/<language>/rules/<name>.md declares predicates in frontmatter
# from a fixed allowlist: `extension` and `min-tfm` are evaluated here,
# `knowledge-gap` is a marker only. A rule matches a file with its extension
# whose nearest project (the first directory walking up to the workspace root
# that holds exactly one *.csproj) targets only frameworks netN.x with N >=
# min-tfm, resolved once per project with `dotnet msbuild -getProperty`.
#
# Each rule reaches the model once per run, opening with "Applies to: <csproj>
# (<tfm>)"; every later project the run touches adds one scope line. Read and
# Edit deliver through additionalContext, which arrives with the tool result.
# A Write cannot be preceded by context, so the first Write into a covered
# project not yet announced is blocked once (exit 2) with the text as its
# message; the delivery is recorded first, so the retried Write passes.
#
# State outlives a `claude -c` resume because it lives in files, not in the
# session. The hook fails open: any error injects nothing and exits 0.

set -uo pipefail

[[ "${WORKER_LANGUAGE_RULES:-}" == "on" ]] || exit 0

readonly LANGUAGES_DIR="${FOUNDRY_LANGUAGES_DIR:-/opt/foundry/languages}"
readonly STATE_DIR="${FOUNDRY_LANGUAGE_RULES_DIR:-/tmp/foundry-language-rules}"
readonly STATE_FILE="$STATE_DIR/state"
readonly TFM_CACHE="$STATE_DIR/tfm-cache"
readonly DELIVERY_LOG="$STATE_DIR/delivery.log"
readonly MSBUILD_TIMEOUT_SECONDS="${FOUNDRY_LANGUAGE_RULES_MSBUILD_TIMEOUT:-20}"
readonly ALLOWED_KEYS=" extension min-tfm knowledge-gap "

payload=$(cat) || exit 0
IFS=$'\x1f' read -r event tool file_path cwd < <(
    jq -r '[.hook_event_name // "", .tool_name // "", .tool_input.file_path // "", .cwd // ""] | join("\u001f")' <<< "$payload" 2> /dev/null
) || exit 0

case "$event:$tool" in
    PostToolUse:Read | PostToolUse:Edit | PreToolUse:Write) ;;
    *) exit 0 ;;
esac

root="${CLAUDE_PROJECT_DIR:-$cwd}"
[[ -n "$root" && -n "$file_path" ]] || exit 0
[[ "$file_path" == /* ]] || file_path="$root/$file_path"
# Lexical normalisation, so a `..` segment cannot pass the prefix test below and reach a project outside the workspace.
root=$(realpath -m -- "$root") || exit 0
file_path=$(realpath -m -- "$file_path") || exit 0
[[ "$root" == "/" ]] && root=""
[[ "$file_path" == "$root"/* ]] || exit 0

file_name="${file_path##*/}"
[[ "$file_name" == *.* ]] || exit 0
file_extension="${file_name##*.}"

shopt -s nullglob
rule_files=("$LANGUAGES_DIR"/*/rules/*.md)
(( ${#rule_files[@]} > 0 )) || exit 0

mkdir -p "$STATE_DIR" 2> /dev/null || exit 0
touch "$STATE_FILE" "$TFM_CACHE" "$DELIVERY_LOG" 2> /dev/null || exit 0
# Parallel tool calls run their hooks concurrently; one hook at a time reads and writes the state.
exec 9> "$STATE_DIR/lock" || exit 0
# Worst case is this wait + the msbuild timeout (20s) + its kill grace (5s) = 55s, inside the 60s hook timeout in
# hooks.json; a longer wait lets the CLI kill the hook mid-state-update.
flock -w 30 9 || exit 0

log_delivery() {
    local IFS=$'\t'
    printf '%s\n' "$*" >> "$DELIVERY_LOG"
}

# nearest_project <file>: prints the absolute path of the file's nearest *.csproj; fails when there is none, or when
# the first directory holding any holds several, because then which project owns the file is ambiguous.
nearest_project() {
    local dir="${1%/*}"
    local -a projects
    while :; do
        projects=("$dir"/*.csproj)
        if (( ${#projects[@]} == 1 )); then
            printf '%s\n' "${projects[0]}"
            return 0
        fi
        (( ${#projects[@]} > 1 )) && return 1
        [[ "$dir" == "$root" ]] && return 1
        dir="${dir%/*}"
        [[ "$dir" == "$root" || "$dir" == "$root"/* ]] || return 1
    done
}

# target_frameworks <csproj>: prints the project's TargetFrameworks, else its TargetFramework, from the run's cache or
# from msbuild. Prints !error when msbuild fails, times out or resolves neither.
target_frameworks() {
    local csproj="$1" cached output frameworks
    cached=$(awk -F '\t' -v key="$csproj" '$1 == key { print $2; exit }' "$TFM_CACHE")
    if [[ -n "$cached" ]]; then
        printf '%s\n' "$cached"
        return 0
    fi
    if output=$(cd "${csproj%/*}" && DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 \
        timeout --kill-after=5 "$MSBUILD_TIMEOUT_SECONDS" \
        dotnet msbuild "$csproj" -getProperty:TargetFramework -getProperty:TargetFrameworks < /dev/null 2> /dev/null); then
        frameworks=$(jq -r '.Properties | if (.TargetFrameworks // "") != "" then .TargetFrameworks else .TargetFramework // "" end' \
            <<< "$output" 2> /dev/null) || frameworks=""
    else
        frameworks=""
    fi
    # A value with a newline or other control character would pass covers() on its first line and corrupt the
    # line-based cache and delivery log.
    [[ -n "$frameworks" && "$frameworks" != *[[:cntrl:]]* ]] || frameworks="!error"
    printf '%s\t%s\n' "$csproj" "$frameworks" >> "$TFM_CACHE"
    printf '%s\n' "$frameworks"
}

# covers <frameworks> <min-major>: succeeds when every ;-separated framework is netN.x[-platform] with N >= min-major.
covers() {
    local framework
    local -a frameworks
    IFS=';' read -ra frameworks <<< "$1"
    (( ${#frameworks[@]} > 0 )) || return 1
    for framework in "${frameworks[@]}"; do
        [[ "$framework" =~ ^net([0-9]+)\.[0-9]+(-.+)?$ ]] || return 1
        (( 10#${BASH_REMATCH[1]} >= $2 )) || return 1
    done
}

# frontmatter <rule-file>: prints the rule's frontmatter lines; fails when it has none.
frontmatter() {
    awk 'NR == 1 { if ($0 != "---") exit 1; next } $0 == "---" { closed = 1; exit } { print } END { exit !closed }' "$1"
}

# body <rule-file>: prints the rule without its frontmatter and the blank lines that follow it.
body() {
    awk 'fence < 2 { if ($0 == "---") fence++; next } !started && $0 == "" { next } { started = 1; print }' "$1"
}

delivered() {
    grep -qxF -- "$1" "$STATE_FILE"
}

messages=()
for rule_file in "${rule_files[@]}"; do
    rule_name="${rule_file##*/}"
    rule_name="${rule_name%.md}"

    extension="" min_tfm="" invalid=""
    if ! header=$(frontmatter "$rule_file"); then
        invalid="no frontmatter"
    else
        while IFS= read -r line; do
            [[ -n "$line" ]] || continue
            key="${line%%:*}"
            value="${line#*:}"
            value="${value#"${value%%[![:space:]]*}"}"
            value="${value%"${value##*[![:space:]]}"}"
            [[ "$ALLOWED_KEYS" == *" $key "* ]] || { invalid="unknown predicate $key"; break; }
            case "$key" in
                extension) extension="$value" ;;
                min-tfm) min_tfm="$value" ;;
            esac
        done <<< "$header"
        [[ -n "$invalid" || "$extension" =~ ^[A-Za-z0-9]+$ ]] || invalid="extension is not a bare extension"
        [[ -n "$invalid" || "$min_tfm" =~ ^[1-9][0-9]*$ ]] || invalid="min-tfm is not a positive integer"
    fi
    if [[ -n "$invalid" ]]; then
        delivered "invalid $rule_name" || {
            printf 'invalid %s\n' "$rule_name" >> "$STATE_FILE"
            log_delivery failed "$rule_name" "$invalid"
        }
        continue
    fi

    [[ "$file_extension" == "$extension" ]] || continue
    csproj=$(nearest_project "$file_path") || continue
    relative="${csproj#"$root"/}"
    delivered "scope $rule_name $relative" && continue

    frameworks=$(target_frameworks "$csproj")
    if [[ "$frameworks" == "!error" ]]; then
        delivered "unresolved $rule_name $relative" || {
            printf 'unresolved %s %s\n' "$rule_name" "$relative" >> "$STATE_FILE"
            log_delivery failed "$rule_name" "target framework of $relative did not resolve"
        }
        continue
    fi

    if covers "$frameworks" "$min_tfm"; then
        if delivered "rule $rule_name"; then
            message="$rule_name also applies to $relative ($frameworks)"
        else
            message="Applies to: $relative ($frameworks)"$'\n\n'"$(body "$rule_file")"
            printf 'rule %s\n' "$rule_name" >> "$STATE_FILE"
        fi
        log_delivery loaded "$rule_name" "$relative" "$frameworks"
    elif [[ "$event" == PostToolUse ]] && delivered "rule $rule_name"; then
        message="$rule_name does not apply to $relative ($frameworks)"
    else
        continue
    fi
    printf 'scope %s %s\n' "$rule_name" "$relative" >> "$STATE_FILE"
    messages+=("$message")
done

(( ${#messages[@]} > 0 )) || exit 0

text=$(printf '%s\n\n' "${messages[@]}")
if [[ "$event" == PreToolUse ]]; then
    printf '%s\n\nRetry the Write.\n' "$text" >&2
    exit 2
fi
jq -n --arg text "$text" '{hookSpecificOutput: {hookEventName: "PostToolUse", additionalContext: $text}}' || exit 0
