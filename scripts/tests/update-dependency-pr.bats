#!/usr/bin/env bats
# Tests for scripts/update-dependency-pr.sh.
#
# A fake `gh` placed first on PATH answers `gh pr list` from list.json and
# `gh pr view <n>` from view-<n>.txt (one JSON line per call, the last line
# repeating), and records every call in calls.log. No real GitHub call is made.

SCRIPT="$(cd "$(dirname "$BATS_TEST_FILENAME")/.." && pwd)/update-dependency-pr.sh"

setup() {
  STUB_DIR="$(mktemp -d)"
  mkdir -p "${STUB_DIR}/bin"
  cat > "${STUB_DIR}/bin/gh" <<'STUB'
#!/usr/bin/env bash
set -euo pipefail
echo "$*" >> "${STUB_DIR}/calls.log"
case "$1 $2" in
  "pr list") cat "${STUB_DIR}/list.json" ;;
  "pr view")
    count_file="${STUB_DIR}/view-$3.count"
    count=$(( $(cat "${count_file}" 2>/dev/null || echo 0) + 1 ))
    echo "${count}" > "${count_file}"
    lines=$(wc -l < "${STUB_DIR}/view-$3.txt")
    sed -n "$(( count < lines ? count : lines ))p" "${STUB_DIR}/view-$3.txt"
    ;;
  "pr update-branch") echo "Updated branch for #$3" ;;
  *) echo "unexpected gh call: $*" >&2; exit 1 ;;
esac
STUB
  chmod +x "${STUB_DIR}/bin/gh"
  touch "${STUB_DIR}/calls.log"
  export STUB_DIR
  export PATH="${STUB_DIR}/bin:${PATH}"
  export GH_TOKEN="test-token"
  export UPDATE_DEPENDENCY_PR_POLL_INTERVAL=0
  export UPDATE_DEPENDENCY_PR_POLL_TIMEOUT=0
}

teardown() {
  rm -rf "${STUB_DIR}"
}

# Prints one `gh pr list` entry. Arguments: number, createdAt, mergeStateStatus,
# mergeable, check rollup (JSON array), and optionally author login, isDraft
# and autoMergeRequest (JSON).
pr() {
  local number="$1" created="$2" state="$3" mergeable="$4" checks="$5"
  local author="${6:-app/dependabot}" draft="${7:-false}"
  local auto_merge="${8:-}"
  [ -n "${auto_merge}" ] || auto_merge='{"mergeMethod":"SQUASH"}'
  jq -n \
    --argjson number "${number}" --arg created "${created}" \
    --arg state "${state}" --arg mergeable "${mergeable}" \
    --argjson checks "${checks}" --arg author "${author}" \
    --argjson draft "${draft}" --argjson autoMerge "${auto_merge}" \
    '{number: $number, createdAt: $created, isDraft: $draft,
      author: {login: $author, is_bot: true},
      autoMergeRequest: $autoMerge, mergeStateStatus: $state,
      mergeable: $mergeable, statusCheckRollup: $checks}'
}

# Writes list.json from the given pr() entries.
list() {
  printf '%s\n' "$@" | jq -s '.' > "${STUB_DIR}/list.json"
}

PASSED='[{"__typename":"CheckRun","name":"build","status":"COMPLETED","conclusion":"SUCCESS"}]'
RUNNING='[{"__typename":"CheckRun","name":"build","status":"IN_PROGRESS","conclusion":""}]'
FAILED='[{"__typename":"CheckRun","name":"build","status":"COMPLETED","conclusion":"FAILURE"}]'
STATUS_ERROR='[{"__typename":"StatusContext","context":"ci/legacy","state":"ERROR"}]'
STATUS_PENDING='[{"__typename":"StatusContext","context":"ci/legacy","state":"PENDING"}]'

updated() {
  grep '^pr update-branch' "${STUB_DIR}/calls.log" || true
}

@test "warns naming the environment and secret and makes no gh call when the token is empty" {
  GH_TOKEN="" run bash "${SCRIPT}"

  [ "$status" -eq 0 ]
  [ "$output" = "::warning::DEPENDENCY_UPDATE_TOKEN is not set in the dependency-updates environment; no pull request was updated." ]
  [ ! -s "${STUB_DIR}/calls.log" ]
}

@test "says so and succeeds when no pull request qualifies" {
  list

  run bash "${SCRIPT}"

  [ "$status" -eq 0 ]
  [[ "$output" == *"No Dependabot pull request needs an update"* ]]
  [ -z "$(updated)" ]
}

@test "updates nothing while an up-to-date pull request's checks are still running" {
  list \
    "$(pr 10 2026-12-15T00:00:00Z BEHIND MERGEABLE "${PASSED}")" \
    "$(pr 11 2026-12-20T00:00:00Z BLOCKED MERGEABLE "${RUNNING}")"

  run bash "${SCRIPT}"

  [ "$status" -eq 0 ]
  [[ "$output" == *"#11"*"in flight"* ]]
  [ -z "$(updated)" ]
}

@test "treats a pending status context as a running check" {
  list \
    "$(pr 10 2026-12-15T00:00:00Z BEHIND MERGEABLE "${PASSED}")" \
    "$(pr 11 2026-12-20T00:00:00Z BLOCKED MERGEABLE "${STATUS_PENDING}")"

  run bash "${SCRIPT}"

  [ "$status" -eq 0 ]
  [[ "$output" == *"#11"*"in flight"* ]]
  [ -z "$(updated)" ]
}

@test "updates only the oldest behind, mergeable pull request" {
  list \
    "$(pr 12 2026-12-22T00:00:00Z BEHIND MERGEABLE "${PASSED}")" \
    "$(pr 10 2026-12-15T00:00:00Z BEHIND MERGEABLE "${PASSED}")" \
    "$(pr 11 2026-12-18T00:00:00Z BEHIND MERGEABLE "${PASSED}")"

  run bash "${SCRIPT}"

  [ "$status" -eq 0 ]
  [ "$(updated)" = "pr update-branch 10" ]
  [[ "$output" == *"Updating #10"* ]]
}

@test "leaves out a pull request with a failed check run" {
  list \
    "$(pr 10 2026-12-15T00:00:00Z BEHIND MERGEABLE "${FAILED}")" \
    "$(pr 11 2026-12-18T00:00:00Z BEHIND MERGEABLE "${PASSED}")"

  run bash "${SCRIPT}"

  [ "$status" -eq 0 ]
  [ "$(updated)" = "pr update-branch 11" ]
}

@test "leaves out a pull request with an errored status context" {
  list \
    "$(pr 10 2026-12-15T00:00:00Z BEHIND MERGEABLE "${STATUS_ERROR}")" \
    "$(pr 11 2026-12-18T00:00:00Z BEHIND MERGEABLE "${PASSED}")"

  run bash "${SCRIPT}"

  [ "$status" -eq 0 ]
  [ "$(updated)" = "pr update-branch 11" ]
}

@test "leaves out a conflicting pull request" {
  list \
    "$(pr 10 2026-12-15T00:00:00Z DIRTY CONFLICTING "${PASSED}")" \
    "$(pr 11 2026-12-18T00:00:00Z BEHIND MERGEABLE "${PASSED}")"

  run bash "${SCRIPT}"

  [ "$status" -eq 0 ]
  [ "$(updated)" = "pr update-branch 11" ]
}

@test "re-reads an UNKNOWN merge state and updates the pull request once it resolves" {
  list "$(pr 10 2026-12-15T00:00:00Z UNKNOWN UNKNOWN "${PASSED}")"
  printf '%s\n' \
    '{"mergeStateStatus":"UNKNOWN","mergeable":"UNKNOWN"}' \
    '{"mergeStateStatus":"BEHIND","mergeable":"MERGEABLE"}' > "${STUB_DIR}/view-10.txt"

  UPDATE_DEPENDENCY_PR_POLL_TIMEOUT=5 run bash "${SCRIPT}"

  [ "$status" -eq 0 ]
  [ "$(grep -c '^pr view 10' "${STUB_DIR}/calls.log")" -eq 2 ]
  [ "$(updated)" = "pr update-branch 10" ]
}

@test "leaves out a pull request whose merge state stays UNKNOWN past the deadline" {
  list \
    "$(pr 10 2026-12-15T00:00:00Z UNKNOWN UNKNOWN "${PASSED}")" \
    "$(pr 11 2026-12-18T00:00:00Z BEHIND MERGEABLE "${PASSED}")"
  echo '{"mergeStateStatus":"UNKNOWN","mergeable":"UNKNOWN"}' > "${STUB_DIR}/view-10.txt"

  UPDATE_DEPENDENCY_PR_POLL_INTERVAL=0.2 UPDATE_DEPENDENCY_PR_POLL_TIMEOUT=1 run bash "${SCRIPT}"

  [ "$status" -eq 0 ]
  [[ "$output" == *"#10"*"still UNKNOWN"* ]]
  grep -q '^pr view 10' "${STUB_DIR}/calls.log"
  [ "$(updated)" = "pr update-branch 11" ]
}

@test "leaves out a pull request without auto-merge" {
  list \
    "$(pr 10 2026-12-15T00:00:00Z BEHIND MERGEABLE "${PASSED}" app/dependabot false null)" \
    "$(pr 11 2026-12-18T00:00:00Z BEHIND MERGEABLE "${PASSED}")"

  run bash "${SCRIPT}"

  [ "$status" -eq 0 ]
  [ "$(updated)" = "pr update-branch 11" ]
}

@test "leaves out a pull request by another author" {
  list \
    "$(pr 10 2026-12-15T00:00:00Z BEHIND MERGEABLE "${PASSED}" someone)" \
    "$(pr 11 2026-12-18T00:00:00Z BEHIND MERGEABLE "${PASSED}" "dependabot[bot]")"

  run bash "${SCRIPT}"

  [ "$status" -eq 0 ]
  [ "$(updated)" = "pr update-branch 11" ]
}

@test "leaves out a draft pull request" {
  list \
    "$(pr 10 2026-12-15T00:00:00Z BEHIND MERGEABLE "${PASSED}" app/dependabot true)" \
    "$(pr 11 2026-12-18T00:00:00Z BEHIND MERGEABLE "${PASSED}")"

  run bash "${SCRIPT}"

  [ "$status" -eq 0 ]
  [ "$(updated)" = "pr update-branch 11" ]
}

@test "lists only open pull requests against main" {
  list

  run bash "${SCRIPT}"

  [ "$status" -eq 0 ]
  grep -q -- '^pr list --base main --state open ' "${STUB_DIR}/calls.log"
}
