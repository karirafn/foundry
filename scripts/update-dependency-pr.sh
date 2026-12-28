#!/usr/bin/env bash
# update-dependency-pr.sh — Bring at most one auto-merging Dependabot pull request
# up to date with main.
#
# Run from the update-dependency-prs workflow with GH_TOKEN and GH_REPO set:
#   bash scripts/update-dependency-pr.sh
#
# main requires branches to be up to date, so each merge puts the other
# Dependabot pull requests behind. Updating one per run, and none while an
# up-to-date one is still running its checks, lets them merge one after another
# without each update cancelling the last. The script never merges a pull
# request and never changes auto-merge.
#
# UPDATE_DEPENDENCY_PR_POLL_INTERVAL and UPDATE_DEPENDENCY_PR_POLL_TIMEOUT
# (seconds) control how an UNKNOWN merge state is re-read.

set -euo pipefail

if [ -z "${GH_TOKEN:-}" ]; then
  echo "::warning::DEPENDENCY_UPDATE_TOKEN is not set in the dependency-updates environment; no pull request was updated."
  exit 0
fi

poll_interval="${UPDATE_DEPENDENCY_PR_POLL_INTERVAL:-5}"
poll_timeout="${UPDATE_DEPENDENCY_PR_POLL_TIMEOUT:-30}"

prs=$(gh pr list --base main --state open \
  --json number,createdAt,isDraft,author,autoMergeRequest,mergeStateStatus,mergeable,statusCheckRollup \
  --limit 100)

# One tab-separated line per candidate, oldest first:
# number, mergeStateStatus, mergeable, has a failed check, has a running check.
# gh reports the Dependabot app as `app/dependabot`; the REST form is
# `dependabot[bot]`.
candidates=$(jq -r '
  def failed:
    (.__typename == "CheckRun" and (.conclusion | IN("FAILURE", "CANCELLED", "TIMED_OUT", "ACTION_REQUIRED", "STARTUP_FAILURE")))
    or (.__typename == "StatusContext" and (.state | IN("FAILURE", "ERROR")));
  def running:
    (.__typename == "CheckRun" and .status != "COMPLETED")
    or (.__typename == "StatusContext" and (.state | IN("PENDING", "EXPECTED")));
  map(select(.isDraft == false
             and (.author.login | IN("app/dependabot", "dependabot[bot]"))
             and .autoMergeRequest != null))
  | sort_by(.createdAt)
  | .[]
  | [.number, .mergeStateStatus, .mergeable,
     (any(.statusCheckRollup[]?; failed)),
     (any(.statusCheckRollup[]?; running))]
  | @tsv
' <<< "${prs}")

# Re-reads a pull request's merge state while GitHub still computes it.
# Prints "<mergeStateStatus>\t<mergeable>".
resolve_merge_state() {
  local number="$1" state="$2" mergeable="$3"
  local deadline=$(( SECONDS + poll_timeout ))
  while { [ "${state}" = "UNKNOWN" ] || [ "${mergeable}" = "UNKNOWN" ]; } && [ "${SECONDS}" -lt "${deadline}" ]; do
    sleep "${poll_interval}"
    IFS=$'\t' read -r state mergeable < <(
      gh pr view "${number}" --json mergeStateStatus,mergeable \
        | jq -r '[.mergeStateStatus, .mergeable] | @tsv')
  done
  printf '%s\t%s\n' "${state}" "${mergeable}"
}

behind=()
while IFS=$'\t' read -r number state mergeable failed running; do
  [ -n "${number}" ] || continue
  IFS=$'\t' read -r state mergeable < <(resolve_merge_state "${number}" "${state}" "${mergeable}")

  if [ "${state}" = "UNKNOWN" ] || [ "${mergeable}" = "UNKNOWN" ]; then
    echo "#${number}: merge state still UNKNOWN after ${poll_timeout}s; leaving it out of this run."
    continue
  fi

  if [ "${state}" != "BEHIND" ] && [ "${state}" != "DIRTY" ] && [ "${running}" = "true" ]; then
    echo "#${number} is up to date and its checks are in flight; it is about to merge, so nothing is updated."
    exit 0
  fi

  if [ "${state}" = "BEHIND" ] && [ "${mergeable}" = "MERGEABLE" ] && [ "${failed}" = "false" ]; then
    behind+=("${number}")
  fi
done <<< "${candidates}"

if [ "${#behind[@]}" -eq 0 ]; then
  echo "No Dependabot pull request needs an update."
  exit 0
fi

echo "Updating #${behind[0]} with main."
gh pr update-branch "${behind[0]}"
