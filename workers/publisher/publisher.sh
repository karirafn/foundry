#!/bin/sh
# The Publisher (ADR 0100): a short-lived, model-free container that holds the provider token for one
# worker run and performs every git transfer with the provider, so no worker container spec carries a
# provider credential.
#
# Modes:
#   prepare — fetch the default branch (and RUN_BRANCH, when set) into a fresh repository and write
#             them to <handoff>/in/base.bundle, create <handoff>/out writable for the worker, then
#             print the run's base on one stdout line:
#               FOUNDRY_BASE default_branch=<name> default_sha=<sha> [branch_sha=<sha>]
#             With REVIEW_BRANCH and REVIEW_COMMIT (a review run, ADR 0114) it also bundles the reviewed commit as
#             refs/foundry/review, writes the review packet <handoff>/in/review/diff.patch (the commit's diff against
#             its merge base with the default branch), and prints one line per changed path, one line per hunk with the
#             range of lines it adds (for inline review comments), and the diff's patch-id:
#               FOUNDRY_REVIEW_PATH <A|M|D><TAB><path as git prints it>
#               FOUNDRY_REVIEW_LINES <path as git prints it> <start>-<end>   (per hunk that adds lines)
#               FOUNDRY_REVIEW_PATCH_ID <id>      (absent when the diff is empty)
#             The provider phase (ls-remote, the ref checks and the fetch) is retried as one unit after each of
#             PROVIDER_RETRY_DELAYS when git fails unreachable or transient, with one stderr line per retry. Every
#             failure prints the bootstrap-failure sentinel on stderr:
#               FOUNDRY_BOOTSTRAP_FAILED stage=unreachable detail=could not reach the repository: <git's error>
#             when the last attempt found the provider unreachable,
#               FOUNDRY_BOOTSTRAP_FAILED stage=fetch detail=<step>: <git's error>
#             when the last attempt failed transient,
#               FOUNDRY_BOOTSTRAP_FAILED stage=refused detail=<step>: <git's error>
#             at once, with no retry, when the provider refused the token (HTTP 403, or a 404 hiding the
#             repository),
#               FOUNDRY_BOOTSTRAP_FAILED stage=rejected detail=<step>: <git's error>
#             at once, with no retry, when the provider rejected the token (HTTP 401, or git finding no
#             credentials), and otherwise (a permanent git failure, a missing branch, invalid input)
#               FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=<detail>
#   publish — push the worker's Run bundle (<handoff>/out/run.bundle) from a fresh repository; see
#             publish() below for the steps and the FOUNDRY_PUBLISH result line.
#   probe   — one ls-remote HEAD, to tell whether the provider can be reached (a host pause's probe); see
#             probe() below for its FOUNDRY_PROBE line.
#   proxy-probe — one unauthenticated request to PROXY_URL, to tell whether the Package Source Proxy can be
#             reached (the package-proxy pause's probe); see proxy_probe() below for its FOUNDRY_PROXY_PROBE line.
#   rebase  — rebase a pull request's branch onto the default-branch head and push it with a lease, with no
#             worker run and no Hand-off volume; see rebase() below for its FOUNDRY_REBASE line.
#   restore — restore files the diff gate reverted, from the branch's own history, in one commit pushed with a lease on
#             the head a person approved them against, with no worker run; its request lines are uploaded to
#             <handoff>/in/restore/files.tsv. See restore() below for its FOUNDRY_RESTORE lines.
#   audit   — for a run with no issue (the retrospective), whose input files Foundry uploads to <handoff>/in/audit/
#             before the container starts (ADR 0138): with SOURCE_COMMIT, bundle that commit to <handoff>/in/source.bundle as refs/foundry/source, with
#             Prepare's retries and FOUNDRY_BOOTSTRAP_FAILED sentinels. With TARGET_CLONE_URL, then bundle that
#             repository's default branch to <handoff>/in/target.bundle as refs/foundry/target, the same way. Prints:
#               FOUNDRY_SOURCE_PATH <path>   (per blob path at SOURCE_COMMIT)
#               FOUNDRY_SOURCE_READY         (or FOUNDRY_SOURCE_UNAVAILABLE commit_not_on_remote, still exit 0)
#               FOUNDRY_TARGET_PATH <path>   (per blob path at the target's default branch)
#               FOUNDRY_TARGET_READY         (or FOUNDRY_TARGET_UNAVAILABLE no_default_branch, still exit 0)
#               FOUNDRY_AUDIT_READY          (always last on success)
#             See audit() below.
#
# Environment (prepare, publish, probe, rebase and restore; audit only with SOURCE_COMMIT):
#   CLONE_URL   — the repository's https clone URL (required)
#   GIT_PAT     — the provider token, delivered to git only through GIT_ASKPASS (required)
#   RUN_BRANCH  — the run's branch (prepare: existing branches only; publish: required; probe: unused;
#                 rebase and restore: the pull request's branch, required)
# Proxy-probe mode only:
#   PROXY_URL   — the proxy's base URL as a worker sees it (required); no token is used
# Prepare mode only, both or neither:
#   REVIEW_BRANCH — the pull request's source branch, fetched so REVIEW_COMMIT is reachable
#   REVIEW_COMMIT — the reviewed commit, 40 lowercase hex digits
# Publish mode only:
#   RUN_ID           — the worker run's id, [a-zA-Z0-9-]+ (names the side branch <branch>-run-<id>)
#   BASE_DEFAULT_SHA — the default-branch head recorded at Prepare (D)
#   BASE_BRANCH_SHA  — the run-branch head recorded at Prepare; empty for a Fresh run
#   AUTHOR_NAME, AUTHOR_EMAIL — the account identity every Run commit is rewritten to (rebase mode too: the
#                    committer of every rebased commit, each of which keeps its author; restore mode too: the author
#                    and committer of the restore commit)
# Restore mode only:
#   EXPECTED_HEAD    — the branch head the person approved the files against, 40 or 64 lowercase hex digits (required)
#   CONFIRMED_FINDINGS — optional: the secret findings an operator confirmed as false positives (#899), one gitleaks
#                    fingerprint per line, <commit>:<path>:<ruleId>:<line>. The scan suppresses exactly these; any
#                    other finding still blocks the push. Unset or empty suppresses nothing.
#   SCREENSHOTS      — optional: the screenshot file names the run's verdict lists, one per line (ADR 0136)
#   PROVIDER         — github or gitlab; with SCREENSHOTS only
#   REPOSITORY_API_URL — the repository's REST URL (GitHub: <api>/repos/<owner>/<repo>; GitLab:
#                    <api>/projects/<url-encoded path>); with SCREENSHOTS only
# Audit mode only:
#   SOURCE_COMMIT    — optional: the source commit to bundle, 40 lowercase hex digits (needs CLONE_URL and GIT_PAT)
#   TARGET_CLONE_URL — optional: the https clone URL of a repository whose default branch is bundled as the target
#                    (needs TARGET_GIT_PAT; independent of SOURCE_COMMIT, CLONE_URL and GIT_PAT)
#   TARGET_GIT_PAT   — the target repository's token, delivered to git only through GIT_ASKPASS
# FOUNDRY_HANDOFF_DIR, FOUNDRY_WORK_DIR and FOUNDRY_SCREENSHOTS_DIR redirect /handoff, /work and /screenshots for the
# bats suite only.
set -eu

HANDOFF_DIR="${FOUNDRY_HANDOFF_DIR:-/handoff}"
# The issue's screenshot volume, mounted with SCREENSHOTS only: it keeps the latest attached set for the review run.
SCREENSHOTS_DIR="${FOUNDRY_SCREENSHOTS_DIR:-/screenshots}"
WORK_DIR="${FOUNDRY_WORK_DIR:-/work}"
# Foundry's own secret-scanner configuration (the image copies gitleaks.toml there); FOUNDRY_GITLEAKS_CONFIG
# redirects it for the bats suite only.
GITLEAKS_CONFIG_FILE="${FOUNDRY_GITLEAKS_CONFIG:-/etc/foundry/gitleaks.toml}"
ZERO_SHA=0000000000000000000000000000000000000000
# The tag of the result line publish_failed prints; rebase and restore modes set their own, so the shared failure helpers
# (fail_git and those built on publish_failed) report on its own line.
result_tag=FOUNDRY_PUBLISH

# Prepare retries its provider phase (ls-remote, the ref checks and the fetch) after an unreachable or transient
# failure (see classify_error), sleeping these seconds before each retry: 4 attempts in all, spanning about a minute
# so a short DNS or network outage, or a truncated transfer, passes.
PROVIDER_RETRY_DELAYS="5 15 40"

# Never inherit git configuration: a system or global file could add hooks, an fsmonitor, a credential
# helper or a url.*.insteadOf rewrite that runs or redirects with the token present.
GIT_CONFIG_NOSYSTEM=1
GIT_CONFIG_GLOBAL=/dev/null
GIT_TERMINAL_PROMPT=0
export GIT_CONFIG_NOSYSTEM GIT_CONFIG_GLOBAL GIT_TERMINAL_PROMPT
unset GIT_CONFIG GIT_CONFIG_PARAMETERS GIT_CONFIG_COUNT GIT_DIR GIT_WORK_TREE GIT_ASKPASS SSH_ASKPASS
# The scanner reads its configuration from these before any repository file; only --config may choose it.
unset GITLEAKS_CONFIG GITLEAKS_CONFIG_TOML

# ---------------------------------------------------------------------------
# fail_at <stage> <detail>
#
# Prints the bootstrap-failure sentinel (collapsed to one line, so Foundry's line-oriented scan finds it
# whole) and exits non-zero. Foundry reads stage=unreachable as the provider being unreachable, stage=fetch as a
# provider transfer that kept failing transiently, stage=refused as the provider refusing the token, stage=rejected
# as the provider rejecting the token, and every other stage as a bootstrap failure.
# ---------------------------------------------------------------------------
fail_at() {
    detail="$(printf '%s' "$2" | tr '\n' ' ')"
    printf 'FOUNDRY_BOOTSTRAP_FAILED stage=%s detail=%s\n' "$1" "$detail" >&2
    exit 1
}

# fail <detail> — fails Prepare at stage=clone.
fail() {
    fail_at clone "$1"
}

# ---------------------------------------------------------------------------
# make_clone_url <clone_url>
#
# Converts a plain HTTPS clone URL into one with the oauth2 username understood by both GitHub and
# GitLab: https://host/path[.git] → https://oauth2@host/path.git. The token is NOT embedded in the URL;
# GIT_ASKPASS delivers it.
# ---------------------------------------------------------------------------
make_clone_url() {
    case "$1" in
        https://*) ;;
        *)
            echo "ERROR: make_clone_url requires an https:// URL; got: $1" >&2
            return 1
            ;;
    esac
    with_user="https://oauth2@${1#https://}"
    case "$with_user" in
        *.git) ;;
        *) with_user="${with_user}.git" ;;
    esac
    printf '%s' "$with_user"
}

# ---------------------------------------------------------------------------
# make_askpass_script
#
# The body of the GIT_ASKPASS helper: it prints $GIT_PAT when git asks for the password. printf avoids
# a trailing newline that some git versions misread.
# ---------------------------------------------------------------------------
make_askpass_script() {
    printf '%s' 'printf "%s" "$GIT_PAT"'
}

# is_branch_name <name> — the branch-name characters the worker entrypoint also accepts; anything else
# could break the refspecs or the FOUNDRY_BASE line.
is_branch_name() {
    printf '%s' "$1" | grep -Eqx '[a-zA-Z0-9_/.-]+'
}

# remote_sha <ref> — the SHA ls-remote advertised for exactly <ref>, or nothing.
remote_sha() {
    printf '%s\n' "$refs" | awk -F '\t' -v ref="$1" '$2 == ref && $1 ~ /^[0-9a-f]+$/ { print $1; exit }'
}

# last_error — the last non-empty line git wrote, which names its failure (e.g. "fatal: Authentication
# failed").
last_error() {
    grep -v '^[[:space:]]*$' "$git_err" 2> /dev/null | tail -n 1 || true
}

# git in the scratch repository, with the token offered only through GIT_ASKPASS and hooks off whatever
# state the repository acquires.
provider_git() {
    GIT_ASKPASS="$ASKPASS_FILE" git -C "$REPO_DIR" -c core.hooksPath=/dev/null -c credential.helper= "$@"
}

# ls_remote_heads — the remote's HEAD (and the run's and review branches, when set). ls-remote prints
# "ref: refs/heads/<default><TAB>HEAD", then "<sha><TAB><ref>" lines.
ls_remote_heads() {
    set -- HEAD
    if [ -n "$run_branch" ]; then
        set -- "$@" "refs/heads/$run_branch"
    fi
    if [ -n "$review_branch" ]; then
        set -- "$@" "refs/heads/$review_branch"
    fi
    provider_git ls-remote --symref "$auth_url" "$@"
}

# provider_attempt — one attempt at Prepare's provider phase: ls-remote, the ref checks and the fetch. Sets $refs,
# $default_branch and $bundle_refs, and returns 0 once the fetch succeeds. A git failure leaves its stderr in
# $git_err, names the failing step in $failed_step and returns 1; a ref check that fails ends Prepare at stage=clone.
provider_attempt() {
    failed_step="could not reach the repository"
    refs="$(ls_remote_heads 2> "$git_err")" || return 1

    default_branch="$(printf '%s\n' "$refs" \
        | awk -F '\t' '$2 == "HEAD" && sub(/^ref: refs\/heads\//, "", $1) { print $1; exit }')"
    if [ -z "$default_branch" ] || [ -z "$(remote_sha HEAD)" ]; then
        fail "the repository has no default branch to clone (is it empty?)"
    fi
    if ! is_branch_name "$default_branch"; then
        fail "the repository's default branch name has unsupported characters"
    fi

    refspecs="+refs/heads/$default_branch:refs/heads/$default_branch"
    bundle_refs="HEAD refs/heads/$default_branch"
    if [ -n "$run_branch" ]; then
        if [ -z "$(remote_sha "refs/heads/$run_branch")" ]; then
            fail "the run's branch $run_branch does not exist on the remote"
        fi
        if [ "$run_branch" != "$default_branch" ]; then
            refspecs="$refspecs +refs/heads/$run_branch:refs/heads/$run_branch"
            bundle_refs="$bundle_refs refs/heads/$run_branch"
        fi
    fi

    # The review branch is fetched only to make the reviewed commit reachable; the bundle carries the commit
    # itself, as refs/foundry/review, never the branch.
    if [ -n "$review_branch" ]; then
        if [ -z "$(remote_sha "refs/heads/$review_branch")" ]; then
            fail "the review branch $review_branch (REVIEW_BRANCH) does not exist on the remote"
        fi
        refspecs="$refspecs +refs/heads/$review_branch:refs/foundry/review-branch"
    fi

    failed_step="fetching the repository failed"
    # shellcheck disable=SC2086 # refspecs holds whitespace-free refspecs.
    provider_git fetch --quiet --no-tags "$auth_url" $refspecs 2> "$git_err"
}

# fetch_from_provider [attempt] — runs <attempt> (default provider_attempt; audit passes source_attempt and
# target_attempt, which keep the same contract) until it succeeds, retrying an unreachable or transient failure (see
# classify_error) after each of PROVIDER_RETRY_DELAYS. A permanent failure ends Prepare at stage=clone at once, a
# rejected one at stage=rejected, and a refused one at stage=refused. When
# every attempt failed, the last attempt's classification chooses the stage: unreachable, or fetch for transient.
fetch_from_provider() {
    attempt_fn="${1:-provider_attempt}"
    # shellcheck disable=SC2086 # split the schedule into its delays, to count them.
    set -- $PROVIDER_RETRY_DELAYS
    attempts=$(($# + 1))

    attempt=1
    for delay in $PROVIDER_RETRY_DELAYS ""; do
        if "$attempt_fn"; then
            return 0
        fi
        kind="$(classify_error "$(cat "$git_err")")"
        if [ "$kind" = permanent ]; then
            fail "$failed_step: $(last_error)"
        fi
        if [ "$kind" = rejected ]; then
            fail_at rejected "$failed_step: $(last_error)"
        fi
        if [ "$kind" = refused ]; then
            fail_at refused "$failed_step: $(last_error)"
        fi
        if [ -z "$delay" ]; then
            if [ "$kind" = unreachable ]; then
                fail_at unreachable "could not reach the repository: $(last_error)"
            fi
            fail_at fetch "$failed_step: $(last_error)"
        fi
        echo "Prepare's provider step failed, $kind (attempt $attempt of $attempts); retrying in ${delay}s: $failed_step: $(last_error)" >&2
        sleep "$delay"
        attempt=$((attempt + 1))
    done
}

prepare() {
    : "${CLONE_URL:?CLONE_URL is required}"
    : "${GIT_PAT:?GIT_PAT is required}"
    run_branch="${RUN_BRANCH:-}"
    review_branch="${REVIEW_BRANCH:-}"
    review_commit="${REVIEW_COMMIT:-}"

    if [ -n "$run_branch" ] && ! is_branch_name "$run_branch"; then
        fail "invalid RUN_BRANCH characters"
    fi
    if [ -n "$review_commit" ] && ! printf '%s' "$review_commit" | grep -Eqx '[0-9a-f]{40}'; then
        fail "REVIEW_COMMIT must be a 40-hex commit SHA"
    fi
    if [ -n "$review_branch" ] && ! is_branch_name "$review_branch"; then
        fail "invalid REVIEW_BRANCH characters"
    fi
    if [ -n "$review_commit" ] && [ -z "$review_branch" ]; then
        fail "REVIEW_COMMIT needs REVIEW_BRANCH, the branch it is fetched from"
    fi
    if [ -n "$review_branch" ] && [ -z "$review_commit" ]; then
        fail "REVIEW_BRANCH needs REVIEW_COMMIT, the commit to review"
    fi

    auth_url="$(make_clone_url "$CLONE_URL")" || fail "CLONE_URL must be an https:// URL"

    ASKPASS_FILE="$(mktemp)"
    git_err="$(mktemp)"
    trap 'rm -f "$ASKPASS_FILE" "$git_err"' EXIT
    printf '%s\n' "#!/bin/sh" "$(make_askpass_script)" > "$ASKPASS_FILE"
    chmod 700 "$ASKPASS_FILE"

    REPO_DIR="$WORK_DIR/repo"
    rm -rf "$REPO_DIR"
    # An empty template: the repository starts with no sample hooks or other template content.
    git init --quiet --bare --template= "$REPO_DIR" 2> "$git_err" \
        || fail "could not create the scratch repository: $(last_error)"
    git -C "$REPO_DIR" config core.hooksPath /dev/null

    fetch_from_provider
    git -C "$REPO_DIR" symbolic-ref HEAD "refs/heads/$default_branch"

    default_sha="$(git -C "$REPO_DIR" rev-parse --verify "refs/heads/$default_branch^{commit}")"
    branch_sha=""
    if [ -n "$run_branch" ]; then
        branch_sha="$(git -C "$REPO_DIR" rev-parse --verify "refs/heads/$run_branch^{commit}")"
    fi

    if [ -n "$review_commit" ]; then
        prepare_review_commit
        bundle_refs="$bundle_refs refs/foundry/review"
    fi

    # Written beside its final name and renamed, so a reader never sees a partial bundle. World-readable:
    # the worker reads it as a different user.
    mkdir -p "$HANDOFF_DIR/in"
    bundle_tmp="$HANDOFF_DIR/in/.base.bundle.tmp"
    # shellcheck disable=SC2086 # bundle_refs holds whitespace-free ref names.
    git -C "$REPO_DIR" bundle create "$bundle_tmp" $bundle_refs > /dev/null 2> "$git_err" \
        || fail "writing the base bundle failed: $(last_error)"
    chmod 0644 "$bundle_tmp"
    mv -f "$bundle_tmp" "$HANDOFF_DIR/in/base.bundle"

    # The worker writes its Run bundle to out/ as another user with no capability to chown or bypass
    # permissions, so the directory is made world-writable here, by its owner.
    { mkdir -p "$HANDOFF_DIR/out" && chmod 0777 "$HANDOFF_DIR/out"; } 2> "$git_err" \
        || fail "could not create the run bundle directory: $(last_error)"

    if [ -n "$branch_sha" ]; then
        printf 'FOUNDRY_BASE default_branch=%s default_sha=%s branch_sha=%s\n' "$default_branch" "$default_sha" "$branch_sha"
    else
        printf 'FOUNDRY_BASE default_branch=%s default_sha=%s\n' "$default_branch" "$default_sha"
    fi

    if [ -n "$review_commit" ]; then
        write_review_packet
    fi
}

# review_diff [option...] — the reviewed commit's diff against its merge base, as plain git output: no external
# diff driver, no textconv, no colour, and no rename detection, so a rename is a deletion plus an addition and every
# path has one status.
review_diff() {
    git -C "$REPO_DIR" diff --no-ext-diff --no-textconv --no-color --no-renames "$@" "$review_base" "$review_commit"
}

# prepare_review_commit — confirms the fetched history holds REVIEW_COMMIT, points refs/foundry/review at it, and
# sets $review_base to its merge base with the default branch.
prepare_review_commit() {
    if ! git -C "$REPO_DIR" cat-file -e "$review_commit^{commit}" 2> /dev/null; then
        fail "the review commit $review_commit (REVIEW_COMMIT) is not on the fetched branch $review_branch"
    fi
    git -C "$REPO_DIR" update-ref refs/foundry/review "$review_commit" 2> "$git_err" \
        || fail "could not record the review commit: $(last_error)"
    review_base="$(git -C "$REPO_DIR" merge-base "refs/heads/$default_branch" "$review_commit" 2> "$git_err")" \
        || fail "the review commit $review_commit (REVIEW_COMMIT) shares no history with $default_branch"
}

# write_review_packet — writes in/review/diff.patch (world-readable, beside its final name and renamed, like the
# base bundle), then prints the changed paths, each hunk's added-line range and the diff's patch-id.
write_review_packet() {
    { mkdir -p "$HANDOFF_DIR/in/review" && chmod 0755 "$HANDOFF_DIR/in/review"; } 2> "$git_err" \
        || fail "could not create the review packet directory: $(last_error)"
    patch_tmp="$HANDOFF_DIR/in/review/.diff.patch.tmp"
    review_diff > "$patch_tmp" 2> "$git_err" \
        || fail "writing the review diff failed: $(last_error)"
    chmod 0644 "$patch_tmp"
    mv -f "$patch_tmp" "$HANDOFF_DIR/in/review/diff.patch"

    name_status="$(review_diff --name-status 2> "$git_err")" \
        || fail "listing the review's changed paths failed: $(last_error)"
    # A type change (file to symlink) changes the path's content, so it reports as M; with --no-renames and no copy
    # detection git prints no status other than A, M, D and T.
    if [ -n "$name_status" ]; then
        printf '%s\n' "$name_status" | awk '{
            tab = index($0, "\t")
            status = substr($0, 1, tab - 1)
            if (status == "T") { status = "M" }
            printf "FOUNDRY_REVIEW_PATH %s\t%s\n", status, substr($0, tab + 1)
        }'
    fi

    # -U0: the id must stay equal across a clean rebase that changes the context lines around a hunk.
    review_diff -U0 --src-prefix=a/ --dst-prefix=b/ > "$WORK_DIR/review.U0.patch" 2> "$git_err" \
        || fail "computing the review patch-id failed: $(last_error)"
    # A hunk header "@@ -a[,b] +c[,d] @@" adds lines c..c+d-1 (d defaults to 1); d=0 adds none. The "+++" line names
    # the new path as git prints it: "b/<path>", or "\"b/<path>\"" when quoted, with a tab after a path holding a space.
    awk '
        /^\+\+\+ / {
            path = substr($0, 5)
            sub(/\t$/, "", path)
            if (path == "/dev/null") { path = "" }
            else if (substr(path, 1, 3) == "\"b/") { path = "\"" substr(path, 4) }
            else if (substr(path, 1, 2) == "b/") { path = substr(path, 3) }
            next
        }
        /^@@ / && path != "" {
            added = $3
            sub(/^\+/, "", added)
            count = 1
            comma = index(added, ",")
            if (comma > 0) { count = substr(added, comma + 1) + 0; added = substr(added, 1, comma - 1) }
            if (count > 0) { printf "FOUNDRY_REVIEW_LINES %s %d-%d\n", path, added, added + count - 1 }
        }
    ' "$WORK_DIR/review.U0.patch"
    patch_id="$(git patch-id --stable < "$WORK_DIR/review.U0.patch" | awk '{ print $1; exit }')"
    if [ -n "$patch_id" ]; then
        printf 'FOUNDRY_REVIEW_PATCH_ID %s\n' "$patch_id"
    fi
}

# ===========================================================================
# Audit mode (a run with no issue, e.g. the retrospective)
#
# Foundry uploads the run's input files before the container starts (ADR 0138); this writes, when SOURCE_COMMIT is
# set, a read-only source bundle beside them; see audit() below.
# ===========================================================================

# source_attempt — one attempt at fetching SOURCE_COMMIT as refs/foundry/source, with provider_attempt's contract.
# A server without the commit ("not our ref", "couldn't find remote ref") is not a failure here: it sets
# $source_missing and returns 0, so the run goes on without the source.
source_attempt() {
    failed_step="fetching the source commit failed"
    if provider_git fetch --quiet --no-tags "$auth_url" "+$source_commit:refs/foundry/source" 2> "$git_err"; then
        return 0
    fi
    case "$(tr '[:upper:]' '[:lower:]' < "$git_err")" in
        *"not our ref"*|*"couldn't find remote ref"*|*"no such remote ref"*)
            source_missing=1
            return 0
            ;;
    esac
    return 1
}

# target_attempt — one attempt at fetching the target repository's default branch as refs/foundry/target, with
# provider_attempt's contract. A repository with no default branch (an empty one, or a branch deleted between the
# ls-remote and the fetch) is not a failure here: it sets $target_missing and returns 0, so the run goes on without
# the target.
target_attempt() {
    failed_step="could not reach the target repository"
    target_refs="$(provider_git ls-remote --symref "$target_auth_url" HEAD 2> "$git_err")" || return 1

    target_branch="$(printf '%s\n' "$target_refs" \
        | awk -F '\t' '$2 == "HEAD" && sub(/^ref: refs\/heads\//, "", $1) { print $1; exit }')"
    target_head="$(printf '%s\n' "$target_refs" | awk -F '\t' '$2 == "HEAD" && $1 ~ /^[0-9a-f]+$/ { print $1; exit }')"
    if [ -z "$target_branch" ] || [ -z "$target_head" ]; then
        target_missing=1
        return 0
    fi
    if ! is_branch_name "$target_branch"; then
        fail "the target repository's default branch name has unsupported characters"
    fi

    failed_step="fetching the target's default branch failed"
    if provider_git fetch --quiet --no-tags "$target_auth_url" "+refs/heads/$target_branch:refs/foundry/target" 2> "$git_err"; then
        return 0
    fi
    case "$(tr '[:upper:]' '[:lower:]' < "$git_err")" in
        *"couldn't find remote ref"*)
            target_missing=1
            return 0
            ;;
    esac
    return 1
}

# audit — the input files of a run with no issue are already in <handoff>/in/audit/ (packet.json, suggestions.json,
# repositories.json and, optionally, track-record.json and friction.json): Foundry uploads them, owned by this uid, before the container
# starts (ADR 0138), so this mode reads no input from the environment. With SOURCE_COMMIT (40 lowercase hex; needs
# CLONE_URL and GIT_PAT) it fetches that commit into a fresh repository, with Prepare's token handling, retries and
# failure sentinels, writes <handoff>/in/source.bundle holding it as refs/foundry/source, and prints one stdout line
# per blob path at the commit (as git prints it with core.quotePath=false), then the ready line:
#   FOUNDRY_SOURCE_PATH <path>
#   FOUNDRY_SOURCE_READY
# When the provider does not have the commit it writes no bundle and prints, still exiting 0:
#   FOUNDRY_SOURCE_UNAVAILABLE commit_not_on_remote
# With TARGET_CLONE_URL (https; needs TARGET_GIT_PAT, which reaches git only through GIT_ASKPASS) it then fetches
# that repository's default branch the same way, into its own fresh repository, writes <handoff>/in/target.bundle
# holding it as refs/foundry/target, and prints one stdout line per blob path, then the ready line:
#   FOUNDRY_TARGET_PATH <path>
#   FOUNDRY_TARGET_READY
# When the repository has no default branch it writes no bundle and prints, still exiting 0:
#   FOUNDRY_TARGET_UNAVAILABLE no_default_branch
# Each fetch gets the whole PROVIDER_RETRY_DELAYS schedule, so a target retry never repeats the finished source fetch.
# Without SOURCE_COMMIT or TARGET_CLONE_URL it prints the ready line only. On success the last stdout line is:
#   FOUNDRY_AUDIT_READY
audit() {
    source_commit="${SOURCE_COMMIT:-}"
    if [ -n "$source_commit" ]; then
        printf '%s' "$source_commit" | grep -Eqx '[0-9a-f]{40}' || fail "SOURCE_COMMIT must be a 40-hex commit SHA"
        : "${CLONE_URL:?CLONE_URL is required with SOURCE_COMMIT}"
        : "${GIT_PAT:?GIT_PAT is required with SOURCE_COMMIT}"
        auth_url="$(make_clone_url "$CLONE_URL")" || fail "CLONE_URL must be an https:// URL"
    fi
    target_clone_url="${TARGET_CLONE_URL:-}"
    if [ -n "$target_clone_url" ]; then
        [ -n "${TARGET_GIT_PAT:-}" ] || fail "TARGET_GIT_PAT is required with TARGET_CLONE_URL"
        target_auth_url="$(make_clone_url "$target_clone_url")" || fail "TARGET_CLONE_URL must be an https:// URL"
    fi

    if [ -n "$source_commit" ] || [ -n "$target_clone_url" ]; then
        ASKPASS_FILE="$(mktemp)"
        git_err="$(mktemp)"
        trap 'rm -f "$ASKPASS_FILE" "$git_err"' EXIT
    fi
    if [ -n "$source_commit" ]; then
        audit_source
    fi
    if [ -n "$target_clone_url" ]; then
        audit_target
    fi
    printf 'FOUNDRY_AUDIT_READY\n'
}

# audit_source — fetches SOURCE_COMMIT, writes in/source.bundle and prints the source lines (see audit).
audit_source() {
    printf '%s\n' "#!/bin/sh" "$(make_askpass_script)" > "$ASKPASS_FILE"
    chmod 700 "$ASKPASS_FILE"

    REPO_DIR="$WORK_DIR/repo"
    rm -rf "$REPO_DIR"
    git init --quiet --bare --template= "$REPO_DIR" 2> "$git_err" \
        || fail "could not create the scratch repository: $(last_error)"
    git -C "$REPO_DIR" config core.hooksPath /dev/null

    source_missing=""
    fetch_from_provider source_attempt
    if [ -n "$source_missing" ]; then
        echo "The source commit $source_commit is not on the remote: $(last_error)" >&2
        printf 'FOUNDRY_SOURCE_UNAVAILABLE commit_not_on_remote\n'
        return 0
    fi
    git -C "$REPO_DIR" cat-file -e "$source_commit^{commit}" 2> /dev/null \
        || fail "the fetched source $source_commit (SOURCE_COMMIT) is not a commit"

    bundle_tmp="$HANDOFF_DIR/in/.source.bundle.tmp"
    git -C "$REPO_DIR" bundle create "$bundle_tmp" refs/foundry/source > /dev/null 2> "$git_err" \
        || fail "writing the source bundle failed: $(last_error)"
    chmod 0644 "$bundle_tmp"
    mv -f "$bundle_tmp" "$HANDOFF_DIR/in/source.bundle"

    git -C "$REPO_DIR" -c core.quotePath=false ls-tree -r "$source_commit" > "$WORK_DIR/source.tree" 2> "$git_err" \
        || fail "listing the source paths failed: $(last_error)"
    # "<mode> <type> <object><TAB><path>": only blobs, so a submodule's commit entry is left out.
    awk '{ tab = index($0, "\t"); split(substr($0, 1, tab - 1), meta, " ") }
        meta[2] == "blob" { printf "FOUNDRY_SOURCE_PATH %s\n", substr($0, tab + 1) }' "$WORK_DIR/source.tree"
    printf 'FOUNDRY_SOURCE_READY\n'
}

# audit_target — fetches the target's default branch, writes in/target.bundle and prints the target lines (see audit).
audit_target() {
    # The target has its own token: the helper prints $TARGET_GIT_PAT, never the source's $GIT_PAT.
    printf '%s\n' "#!/bin/sh" 'printf "%s" "$TARGET_GIT_PAT"' > "$ASKPASS_FILE"
    chmod 700 "$ASKPASS_FILE"

    REPO_DIR="$WORK_DIR/target-repo"
    rm -rf "$REPO_DIR"
    git init --quiet --bare --template= "$REPO_DIR" 2> "$git_err" \
        || fail "could not create the target's scratch repository: $(last_error)"
    git -C "$REPO_DIR" config core.hooksPath /dev/null

    target_missing=""
    fetch_from_provider target_attempt
    if [ -n "$target_missing" ]; then
        echo "The target repository has no default branch to bundle (is it empty?)" >&2
        printf 'FOUNDRY_TARGET_UNAVAILABLE no_default_branch\n'
        return 0
    fi

    bundle_tmp="$HANDOFF_DIR/in/.target.bundle.tmp"
    git -C "$REPO_DIR" bundle create "$bundle_tmp" refs/foundry/target > /dev/null 2> "$git_err" \
        || fail "writing the target bundle failed: $(last_error)"
    chmod 0644 "$bundle_tmp"
    mv -f "$bundle_tmp" "$HANDOFF_DIR/in/target.bundle"

    git -C "$REPO_DIR" -c core.quotePath=false ls-tree -r refs/foundry/target > "$WORK_DIR/target.tree" 2> "$git_err" \
        || fail "listing the target paths failed: $(last_error)"
    awk '{ tab = index($0, "\t"); split(substr($0, 1, tab - 1), meta, " ") }
        meta[2] == "blob" { printf "FOUNDRY_TARGET_PATH %s\n", substr($0, tab + 1) }' "$WORK_DIR/target.tree"
    printf 'FOUNDRY_TARGET_READY\n'
}

# ===========================================================================
# Publish mode (ADR 0100, ADR 0101)
#
# Pushes the worker's Run bundle from a fresh repository. The Hand-off volume is read, as data, for out/run.bundle
# and, after a published result, the screenshot files SCREENSHOTS names (ADR 0136): git never runs in agent-written
# state while the token is present.
#
# Stdout carries, last, exactly one result line Foundry parses:
#   FOUNDRY_PUBLISH result=published head=<sha> commits=<n>
#   FOUNDRY_PUBLISH result=nothing_to_publish
#   FOUNDRY_PUBLISH result=secret_detected findings=<n>
#   FOUNDRY_PUBLISH result=diverged branch=<branch> side_branch=<side> head=<sha>[ reason=force-push-protected]
#   FOUNDRY_PUBLISH result=failed kind=permanent|transient|unreachable|rejected|refused reason=<one line; the last field, may hold spaces>
# preceded, for published and diverged, by one line per pushed Run commit, oldest first (Foundry's own
# merge and revert commits excluded), then one line per file the Diff gate reverted, then one line per generic
# finding (a match of a rule tagged foundry-generic, which is pushed for review; #956), sorted:
#   FOUNDRY_RUN_COMMIT <sha> <subject>
#   FOUNDRY_REVERTED_FILE reason=binary|oversized size=<bytes> blob=<blob id> sha256=<hex> mode=<mode> restored=<blob id>|none commit=<sha> path=<path>
#   FOUNDRY_GENERIC_FINDING commit=<sha> line=<n> rule=<rule id> path=<path>
# and, for published only, by one line per screenshot SCREENSHOTS names (see upload_screenshots):
#   FOUNDRY_SCREENSHOT file=<name> url=<url>|error=<kind>
# and, for secret_detected, by one line per provider finding, with nothing pushed:
#   FOUNDRY_SECRET_FINDING commit=<sha> line=<n> rule=<rule id> path=<path>
# <n> counts the commits on the pushed branch beyond the default branch. Diagnostics go to stderr.
# kind=rejected means the provider rejected the token (HTTP 401): Foundry retries it with backoff and has the
# account's token checked. kind=refused means the provider refused the token (HTTP 403, or a 404 hiding the
# repository): Foundry retries it with backoff and has the repository's write access probed again. A push a hook or ruleset refuses stays transient.
# Exit status: 0 for published, nothing_to_publish, diverged and secret_detected; 1 for failed.
# ===========================================================================

# redact — copies stdin to stdout with every occurrence of $GIT_PAT masked.
redact() {
    awk 'BEGIN { t = ENVIRON["GIT_PAT"] }
        {
            if (t != "") {
                while ((i = index($0, t)) > 0) {
                    $0 = substr($0, 1, i - 1) "***" substr($0, i + length(t))
                }
            }
            print
        }'
}

# one_line <text> — <text> redacted and collapsed to a single line.
one_line() {
    printf '%s\n' "$1" | redact | tr '\r\n\t' '   ' | sed 's/  */ /g; s/^ //; s/ $//'
}

publish_failed() {
    printf '%s result=failed kind=%s reason=%s\n' "$result_tag" "$1" "$(one_line "$2")"
    exit 1
}

publish_invalid() {
    publish_failed permanent "invalid: $1"
}

publish_nothing() {
    echo "Nothing to publish: $1" >&2
    printf 'FOUNDRY_PUBLISH result=nothing_to_publish\n'
    exit 0
}

# publish_published <head> — the run commit lines, then the published result.
publish_published() {
    commits="$(scratch_git rev-list --count "$1" --not refs/foundry/default)"
    cat "$run_commit_lines"
    cat "$reverted_lines"
    cat "$generic_lines"
    upload_screenshots
    printf 'FOUNDRY_PUBLISH result=published head=%s commits=%s\n' "$1" "$commits"
    exit 0
}

# publish_diverged <head> [reason] — pushes <head> to the side branch, then reports diverged.
publish_diverged() {
    echo "Pushing the run to the side branch $side_branch" >&2
    if ! push_ref "$1" "$side_branch"; then
        fail_push "pushing the side branch $side_branch failed"
    fi
    cat "$run_commit_lines"
    cat "$reverted_lines"
    cat "$generic_lines"
    if [ -n "${2:-}" ]; then
        printf 'FOUNDRY_PUBLISH result=diverged branch=%s side_branch=%s head=%s reason=%s\n' "$run_branch" "$side_branch" "$1" "$2"
    else
        printf 'FOUNDRY_PUBLISH result=diverged branch=%s side_branch=%s head=%s\n' "$run_branch" "$side_branch" "$1"
    fi
    exit 0
}

# ---------------------------------------------------------------------------
# Screenshots (ADR 0136)
#
# After a published result only, each name in SCREENSHOTS (one per line, in the verdict's order) is read as data from
# <handoff>/out/screenshots/<name> and uploaded to the provider, and one line is printed per name:
#   FOUNDRY_SCREENSHOT file=<name> url=<url>
#   FOUNDRY_SCREENSHOT file=<name> error=invalid|too_large|unsupported_host|forbidden|failed
# A name off the allowlist, a path that is not a regular file (a symlink included) or a file without the PNG
# signature is invalid; a file over SCREENSHOT_MAX_BYTES is too_large. Both are decided before any network call. A
# file in the directory that SCREENSHOTS does not name is never read. GitHub uploads only to github.com (Enterprise
# Server has no attachment endpoint). The token reaches curl only through a header file on the scratch space.
# ---------------------------------------------------------------------------
SCREENSHOT_NAME_PATTERN='[a-z0-9][a-z0-9-]{0,62}\.png'
SCREENSHOT_MAX_BYTES=10485760
PNG_SIGNATURE=89504e470d0a1a0a
GITHUB_API_PREFIX=https://api.github.com/

# shot_curl <body file> <args...> — one provider request with the token header; prints the HTTP status, or 000 when
# no response arrived. No retry: a failed upload is a warning line, never a failed run.
shot_curl() {
    body_file="$1"
    shift
    status="$(curl --silent --show-error --proto '=https' --connect-timeout 10 --max-time 60 \
        -H "@$shot_auth_header" -o "$body_file" -w '%{http_code}' "$@" 2> "$shot_dir/curl.err")" || true
    redact < "$shot_dir/curl.err" >&2
    case "$status" in
        [0-9][0-9][0-9]) printf '%s' "$status" ;;
        *) printf '000' ;;
    esac
}

# shot_kind <status> — the error kind for a non-success status: forbidden for 403 and 404, failed otherwise.
shot_kind() {
    case "$1" in
        403|404) printf 'forbidden' ;;
        *) printf 'failed' ;;
    esac
}

# shot_url <body file> — the first "url" string in a JSON response, when it holds no whitespace.
shot_url() {
    grep -o '"url"[[:space:]]*:[[:space:]]*"[^"[:space:]]*"' "$1" 2> /dev/null | head -n 1 \
        | sed 's/^"url"[[:space:]]*:[[:space:]]*"\(.*\)"$/\1/'
}

# shot_check <name> — "ok", "invalid" or "too_large" for one listed name, reading only that file's type, size and
# first eight bytes.
shot_check() {
    printf '%s' "$1" | grep -Eqx "$SCREENSHOT_NAME_PATTERN" || { printf 'invalid'; return 0; }
    shot_root="$HANDOFF_DIR/out/screenshots"
    if [ -L "$shot_root" ] || [ ! -d "$shot_root" ]; then
        printf 'invalid'
        return 0
    fi
    shot_path="$shot_root/$1"
    if [ -L "$shot_path" ] || [ ! -f "$shot_path" ]; then
        printf 'invalid'
        return 0
    fi
    size="$(wc -c < "$shot_path" | tr -d ' ')"
    if [ "$size" -gt "$SCREENSHOT_MAX_BYTES" ]; then
        printf 'too_large'
        return 0
    fi
    if [ "$(head -c 8 "$shot_path" | od -An -tx1 | tr -d ' \n')" != "$PNG_SIGNATURE" ]; then
        printf 'invalid'
        return 0
    fi
    printf 'ok'
}

# shot_upload <name> — uploads one checked file; prints "url=<url>" or "error=<kind>".
shot_upload() {
    shot_path="$HANDOFF_DIR/out/screenshots/$1"
    response="$shot_dir/response"
    : > "$response"
    case "$provider" in
        github)
            status="$(shot_curl "$response" -X POST \
                -H 'Accept: application/vnd.github+json' -H 'Content-Type: application/octet-stream' \
                --data-binary "@$shot_path" \
                "https://uploads.github.com/user-attachments/assets?name=$1&content_type=image/png&repository_id=$repository_id")"
            ;;
        gitlab)
            status="$(shot_curl "$response" -X POST -F "file=@$shot_path;type=image/png" "$api_url/uploads")"
            ;;
    esac
    case "$status" in
        2??)
            url="$(shot_url "$response")"
            if [ -n "$url" ]; then
                printf 'url=%s' "$url"
                return 0
            fi
            printf 'error=failed'
            ;;
        *) printf 'error=%s' "$(shot_kind "$status")" ;;
    esac
}

# shot_lookup_repository — sets repository_id from GET <api_url> (GitHub's numeric repository id, the response's first
# "id"), or sets lookup_error to the kind every upload then reports.
shot_lookup_repository() {
    lookup="$shot_dir/repository"
    status="$(shot_curl "$lookup" -H 'Accept: application/vnd.github+json' "$api_url")"
    case "$status" in
        2??)
            repository_id="$(grep -o '"id"[[:space:]]*:[[:space:]]*[0-9][0-9]*' "$lookup" | head -n 1 | sed 's/[^0-9]//g')"
            [ -n "$repository_id" ] || lookup_error=failed
            ;;
        *) lookup_error="$(shot_kind "$status")" ;;
    esac
}

# upload_screenshots — the FOUNDRY_SCREENSHOT lines for every name in SCREENSHOTS, in order.
upload_screenshots() {
    [ -n "${SCREENSHOTS:-}" ] || return 0
    shot_dir="$gate_dir/screenshots"
    mkdir -p "$shot_dir"
    shot_auth_header="$shot_dir/auth.header"
    provider="${PROVIDER:-}"
    api_url="${REPOSITORY_API_URL:-}"
    case "$provider" in
        github) printf 'Authorization: Bearer %s\n' "$GIT_PAT" > "$shot_auth_header" ;;
        gitlab) printf 'PRIVATE-TOKEN: %s\n' "$GIT_PAT" > "$shot_auth_header" ;;
        *) : > "$shot_auth_header" ;;
    esac
    chmod 600 "$shot_auth_header"

    host_error=""
    case "$provider" in
        github)
            case "$api_url" in
                "$GITHUB_API_PREFIX"*) ;;
                *) host_error=unsupported_host ;;
            esac
            ;;
        gitlab)
            case "$api_url" in
                https://*) ;;
                *) host_error=failed ;;
            esac
            ;;
        *) host_error=unsupported_host ;;
    esac

    checks="$shot_dir/checks"
    : > "$checks"
    attached="$shot_dir/attached"
    : > "$attached"
    printf '%s\n' "$SCREENSHOTS" | while IFS= read -r name; do
        [ -n "$name" ] || continue
        printf '%s %s\n' "$(shot_check "$name")" "$name" >> "$checks"
    done

    repository_id=""
    lookup_error="$host_error"
    if [ -z "$lookup_error" ] && [ "$provider" = github ] && grep -q '^ok ' "$checks"; then
        shot_lookup_repository
    fi

    while read -r check name; do
        if [ "$check" != ok ]; then
            result="error=$check"
        elif [ -n "$lookup_error" ]; then
            result="error=$lookup_error"
        else
            result="$(shot_upload "$name")"
        fi
        printf 'FOUNDRY_SCREENSHOT file=%s %s\n' "$name" "$result" | redact
        case "$result" in
            url=*) printf '%s\n' "$name" >> "$attached" ;;
        esac
    done < "$checks"

    if [ -s "$attached" ]; then
        if ! keep_screenshots "$attached" 2> "$shot_dir/keep.err"; then
            echo "The attached screenshots were not copied to the screenshot volume" >&2
            redact < "$shot_dir/keep.err" >&2
        fi
    fi
}

# keep_screenshots <names file> — replaces the issue's screenshot set in SCREENSHOTS_DIR with the attached files the
# names file lists, so the review run reads exactly the set the pull request shows. Each name already passed
# shot_check and is copied as data. The reviewer runs unprivileged, so files are 0644 and the directory 0755.
keep_screenshots() {
    if [ -L "$SCREENSHOTS_DIR" ] || [ ! -d "$SCREENSHOTS_DIR" ]; then
        echo "$SCREENSHOTS_DIR is not a directory" >&2
        return 1
    fi
    staging="$SCREENSHOTS_DIR/.next"
    rm -rf "$staging" || return 1
    mkdir "$staging" || return 1
    while IFS= read -r name; do
        cp "$HANDOFF_DIR/out/screenshots/$name" "$staging/$name" || return 1
        chmod 0644 "$staging/$name" || return 1
    done < "$1"
    find "$SCREENSHOTS_DIR" -maxdepth 1 ! -type d -name '*.png' -exec rm -f {} + || return 1
    mv "$staging"/*.png "$SCREENSHOTS_DIR/" || return 1
    rmdir "$staging" || return 1
    chmod 0755 "$SCREENSHOTS_DIR"
}

# classify_error <text> — "unreachable", "transient", "rejected", "refused" or "permanent" for a git transfer failure,
# checked in this order:
#   unreachable — git's libcurl transport prefix ("unable to access") with no HTTP status, or with 429 or a
#                 5xx: DNS, a refused or timed-out connection, or the provider shedding load. Keyed on git's own
#                 prefix and the status rather than curl's wording, which changes between curl versions.
#   transient   — a rate limit.
#   rejected    — the provider rejected the credentials (HTTP 401), or git had no credentials to offer. Checked
#                 ahead of refused because GitLab's 401 also says "Access denied".
#   refused     — the provider refused the token access to the repository: HTTP 403, or a 404 where the provider
#                 hides a repository the token cannot see. A wrong refused costs one write probe, while a missed
#                 one leaves the repository eligible with every run failing, so 403 and 404 both count.
#   permanent   — a missing ref or invalid input.
#   transient   — everything else, so Foundry's bounded retry gets a chance before the run needs attention.
# Prepare retries unreachable and transient itself; publish reports unreachable as kind=unreachable, which Foundry
# retries like transient and which also pauses the provider host until a probe reaches it.
classify_error() {
    lower="$(printf '%s' "$1" | tr '[:upper:]' '[:lower:]')"
    case "$lower" in
        *"unable to access"*)
            http_status="$(printf '%s\n' "$lower" | sed -n 's/.*returned error: \([0-9][0-9][0-9]\).*/\1/p' | head -n 1)"
            case "$http_status" in
                ""|429|5??)
                    echo unreachable
                    return 0
                    ;;
            esac
            ;;
    esac
    case "$lower" in
        *"rate limit"*) echo transient ;;
        *"authentication failed"*|*"could not read username"*|*"invalid username or password"*|*"invalid username or token"*|*"returned error: 401"*|*"http 401"*)
            echo rejected ;;
        *"returned error: 403"*|*"http 403"*|*"permission denied"*|*"access denied"*|*"repository not found"*|*"returned error: 404"*|*"fatal: repository '"*"' not found"*)
            echo refused ;;
        *"not our ref"*|*"invalid input"*)
            echo permanent ;;
        *) echo transient ;;
    esac
}

# fail_git <context> — fails with the last git error, classified.
fail_git() {
    kind="$(classify_error "$(cat "$git_err" 2> /dev/null)")"
    publish_failed "$kind" "$1: $(last_error)"
}

# refusal_detail — " (<reason>): <message>" for a refused push: the parenthesised reason on git's
# "[remote rejected]" line, then the provider's "remote:" lines in order, blank ones dropped. git's last line
# ("failed to push some refs") names nothing, so it is left out.
refusal_detail() {
    reason="$(sed -n 's/.*\[remote rejected\][^(]*(\(.*\))[[:space:]]*$/\1/p' "$git_err" | head -n 1)"
    message="$(sed -n 's/^remote:[[:space:]]*//p' "$git_err" | grep -v '^[[:space:]]*$' || true)"
    if [ -n "$reason" ]; then
        printf ' (%s)' "$reason"
    fi
    if [ -n "$message" ]; then
        printf ': %s' "$message"
    fi
}

# fail_push <context> — fails after a push: a provider refusal (a hook, a protected branch, a refusal that passes
# minutes later) is transient, so Foundry's bounded retry gets a chance before an operator does; a ref that moved
# under the push is transient (the retry merges); others are classified.
fail_push() {
    if grep -q '\[remote rejected\]' "$git_err"; then
        publish_failed transient "$1: the provider refused the push$(refusal_detail)"
    fi
    if grep -q '\[rejected\]' "$git_err"; then
        publish_failed transient "$1: the remote branch moved during publish: $(last_error)"
    fi
    fail_git "$1"
}

# git in the scratch repository with hooks off, never touching the network.
scratch_git() {
    git -C "$REPO_DIR" -c core.hooksPath=/dev/null "$@"
}

# push_ref <sha> <branch> [<expected_sha>] — pushes <sha> to refs/heads/<branch> of the remote, fast-forward
# only; with <expected_sha>, a forced update leased on the remote branch still being <expected_sha>
# (ADR 0101). Never `+` or --force. git's output lands in $git_err (and on stderr).
push_ref() {
    if [ -n "${3:-}" ]; then
        provider_git push "--force-with-lease=refs/heads/$2:$3" "$auth_url" "$1:refs/heads/$2" \
            > "$git_err" 2>&1 && status=0 || status=$?
    else
        provider_git push "$auth_url" "$1:refs/heads/$2" > "$git_err" 2>&1 && status=0 || status=$?
    fi
    redact < "$git_err" >&2
    return "$status"
}

is_sha() {
    printf '%s' "$1" | grep -Eqx '[0-9a-f]{40}([0-9a-f]{24})?'
}

# is_identity <value> — non-empty and free of the characters that would break a commit header.
is_identity() {
    [ -n "$1" ] || return 1
    case "$1" in
        *'<'*|*'>'*|*"$NEWLINE"*) return 1 ;;
    esac
    return 0
}

# rewrite_commit <commit_object_file> — prints the commit object rewritten for publishing:
#   - author and committer become AUTHOR_NAME <AUTHOR_EMAIL>, their dates kept;
#   - each parent already rewritten is replaced through $commit_map ("<old> <new>" lines); a parent
#     outside the Run commits (a default-branch commit merged in) keeps its SHA;
#   - a signature (gpgsig) is dropped: it no longer matches;
#   - every Co-Authored-By trailer (key matched case-insensitively) and every "Generated with
#     [Claude Code](...)" footer, with or without the robot emoji, is removed from the message, and
#     trailing blank lines left behind are trimmed. A message left empty keeps its subject.
# LC_ALL=C makes awk compare bytes, so the emoji matches whatever the message's encoding.
rewrite_commit() {
    LC_ALL=C ROBOT="$(printf '\360\237\244\226')" VS16="$(printf '\357\270\217')" awk -v mapfile="$commit_map" '
        function is_attribution(line,   s) {
            s = tolower(line)
            if (s ~ /^[ \t]*co-authored-by[ \t]*:/) {
                return 1
            }
            s = line
            sub(/^[ \t]+/, "", s)
            if (substr(s, 1, length(robot)) == robot) {
                s = substr(s, length(robot) + 1)
                if (substr(s, 1, length(vs16)) == vs16) {
                    s = substr(s, length(vs16) + 1)
                }
                sub(/^[ \t]+/, "", s)
            }
            return s ~ /^Generated with \[Claude Code\]\([^)]*\)[ \t]*$/
        }
        BEGIN {
            identity = ENVIRON["AUTHOR_NAME"] " <" ENVIRON["AUTHOR_EMAIL"] ">"
            robot = ENVIRON["ROBOT"]
            vs16 = ENVIRON["VS16"]
            in_header = 1
            in_signature = 0
            n = 0
        }
        FILENAME == mapfile {
            map[$1] = $2
            next
        }
        in_header {
            if ($0 == "") {
                in_header = 0
                print
                next
            }
            if (in_signature && substr($0, 1, 1) == " ") {
                next
            }
            in_signature = 0
            if ($1 == "gpgsig" || $1 == "gpgsig-sha256") {
                in_signature = 1
                next
            }
            if ($1 == "parent" && ($2 in map)) {
                print "parent " map[$2]
                next
            }
            if ($1 == "author" || $1 == "committer") {
                print $1 " " identity " " $(NF - 1) " " $NF
                next
            }
            print
            next
        }
        {
            message[++n] = $0
        }
        END {
            kept = 0
            for (i = 1; i <= n; i++) {
                if (!is_attribution(message[i])) {
                    out[++kept] = message[i]
                }
            }
            while (kept > 0 && out[kept] ~ /^[ \t]*$/) {
                kept--
            }
            if (kept == 0) {
                for (i = 1; i <= n; i++) {
                    if (message[i] !~ /^[ \t]*$/) {
                        out[++kept] = message[i]
                        break
                    }
                }
            }
            for (i = 1; i <= kept; i++) {
                print out[i]
            }
        }
    ' "$commit_map" "$1"
}

# map_sha <old> — the rewritten SHA of <old>.
map_sha() {
    awk -v old="$1" '$1 == old { print $2; exit }' "$commit_map"
}


# ===========================================================================
# Diff gate (#788, ADR 0100)
#
# Runs on the rewritten Run commits before anything is pushed:
#   - a provider-pattern secret anywhere in the content they add blocks the push, and a generic-pattern one is
#     pushed and reported for review (scan_secrets);
#   - a file they added or changed that is binary by git's detection, or larger than
#     DIFF_GATE_MAX_FILE_BYTES, is restored by one code-authored commit (revert_blocked_files).
# CI/CD files are not treated specially here: human review of the pull request is their gate, and the merge step
# enforces it by never merging a pull request that changes CI files itself (ADR 0105).
# ===========================================================================

# The largest file a run may add or change; a larger one is reverted.
DIFF_GATE_MAX_FILE_BYTES=5242880

DIFF_GATE_REVERT_SUBJECT="chore: revert files blocked by the Foundry diff gate"

# The exit status the scanner is told to use for findings, so a finding is never confused with an error (1).
SCANNER_FINDINGS_EXIT=3

# The tag that marks a rule in Foundry's scanner configuration as a generic pattern (#956, ADR 0107).
GENERIC_PATTERN_TAG=foundry-generic

# scan_secrets — scans the content added by the Run commits (new_tip --not <base> <D>) with Foundry's own
# scanner configuration, suppressing exactly the CONFIRMED_FINDINGS fingerprints, and splits the findings by tag:
#   - any finding of a provider pattern (a rule not tagged foundry-generic) ends the publish with nothing pushed,
#     listing the provider findings only:
#       FOUNDRY_SECRET_FINDING commit=<sha> line=<n> rule=<rule id> path=<path; the last field, may hold spaces>
#       FOUNDRY_PUBLISH result=secret_detected findings=<n>
#   - a finding of a generic pattern never blocks: it goes to $generic_lines, which every pushing result prints:
#       FOUNDRY_GENERIC_FINDING commit=<sha> line=<n> rule=<rule id> path=<path; the last field, may hold spaces>
# The matched value is never printed: the report template has no field for it, and the scanner redacts its logs.
scan_secrets() {
    : > "$generic_lines"
    # The tag list starts with a comma and ends each tag with one, so ",<tag>," matches one whole tag.
    printf '%s\n' \
        '{{ range . }}FOUNDRY_SECRET_FINDING commit={{ .Commit }} line={{ .StartLine }} rule={{ .RuleID }} tags=,{{ range .Tags }}{{ . }},{{ end }} path={{ .File }}' \
        '{{ end }}' > "$scan_template"

    # Only Foundry chooses what is ignored: the fingerprints an operator confirmed, never the repository's own file.
    ignore_path=/dev/null
    if [ -n "${CONFIRMED_FINDINGS:-}" ]; then
        printf '%s\n' "$CONFIRMED_FINDINGS" > "$scan_ignore"
        ignore_path="$scan_ignore"
    fi

    # --text scans every file as text, so an attribute marking it binary cannot hide content; the repository's
    # ignore file and inline allow comments are never honoured, because the agent can write them.
    gitleaks git \
        --no-banner --no-color --log-level error --redact \
        --config "$GITLEAKS_CONFIG_FILE" \
        --gitleaks-ignore-path "$ignore_path" \
        --ignore-gitleaks-allow \
        --exit-code "$SCANNER_FINDINGS_EXIT" \
        --report-format template --report-template "$scan_template" --report-path "$scan_report" \
        --log-opts "--text --no-ext-diff --no-textconv $new_tip --not $base $base_default" \
        "$REPO_DIR" > /dev/null 2> "$scan_err" && status=0 || status=$?

    # The scanner reports its own errors on stderr and may still exit 0, so only a silent zero exit is clean.
    if [ "$status" -eq 0 ] && ! grep -q . "$scan_err"; then
        echo "The secret scan found nothing" >&2
        return 0
    fi

    finding_line='^FOUNDRY_SECRET_FINDING commit=[0-9a-f]* line=[0-9]* rule=[A-Za-z0-9._-]* tags=,[^ ]* path=.'
    grep "$finding_line" "$scan_report" 2> /dev/null > "$scan_findings" || true
    if [ "$status" -ne "$SCANNER_FINDINGS_EXIT" ] || [ ! -s "$scan_findings" ]; then
        publish_failed transient "the secret scan failed: $(grep -v '^[[:space:]]*$' "$scan_err" | tail -n 1)"
    fi
    # Fails closed: a finding line the scan wrote but that does not parse (a tag holding a space) could be a
    # provider finding, so it can never be published past.
    if [ "$(grep -c '^FOUNDRY_SECRET_FINDING ' "$scan_report")" -ne "$(grep -c . "$scan_findings")" ]; then
        publish_failed transient "the secret scan wrote a finding that cannot be read"
    fi

    # The tags field only classifies a finding; it is dropped from every line printed. Anchored to the fields before the
    # path, none of which holds a space, so a path that spells out a tags field cannot make a finding generic.
    generic_tag="^FOUNDRY_SECRET_FINDING commit=[0-9a-f]* line=[0-9]* rule=[A-Za-z0-9._-]* tags=[^ ]*,$GENERIC_PATTERN_TAG,[^ ]* path="
    grep -v "$generic_tag" "$scan_findings" | sed 's/ tags=,[^ ]* path=/ path=/' | sort -u > "$scan_provider" || true
    if [ -s "$scan_provider" ]; then
        echo "The secret scan found $(grep -c . "$scan_provider") possible secret(s); nothing is pushed" >&2
        cat "$scan_provider"
        printf 'FOUNDRY_PUBLISH result=secret_detected findings=%s\n' "$(grep -c . "$scan_provider")"
        exit 0
    fi

    grep "$generic_tag" "$scan_findings" \
        | sed 's/ tags=,[^ ]* path=/ path=/; s/^FOUNDRY_SECRET_FINDING /FOUNDRY_GENERIC_FINDING /' \
        | sort -u > "$generic_lines"
    echo "The secret scan found $(grep -c . "$generic_lines") possible generic secret(s); they are published for review" >&2
}

# list_run_paths — writes to $gate_paths, one per line, every path the Run commits added, changed or deleted
# (a merge commit counts only for what it changed beyond all its parents, so default-branch work merged in is
# not the run's). A path holding a line break fails the publish: it cannot be reported on one line.
list_run_paths() {
    : > "$gate_paths_raw"
    while read -r old_sha; do
        scratch_git diff-tree -r --root --no-renames --no-commit-id --name-only -z --cc "$(map_sha "$old_sha")" \
            >> "$gate_paths_raw" 2> "$git_err" \
            || publish_failed transient "listing the files of run commit $old_sha failed: $(last_error)"
    done < "$run_commit_list"

    if [ "$(tr -cd '\n\r' < "$gate_paths_raw" | wc -c)" -ne 0 ]; then
        publish_invalid "a run commit adds a path that holds a line break"
    fi
    tr '\0' '\n' < "$gate_paths_raw" | sed '/^$/d' | sort -u > "$gate_paths"
}

# tree_entry <commit> <path> — "<mode> <type> <sha>" of exactly <path> in <commit>, or nothing.
tree_entry() {
    scratch_git --literal-pathspecs ls-tree -z --full-tree "$1" -- "$2" | tr '\000' '\n' \
        | GATE_PATH="$2" awk -F '\t' '$2 == ENVIRON["GATE_PATH"] { print $1; exit }'
}

# is_binary_blob <sha> — whether git's own detection (a NUL byte in the first 8000 bytes) finds <sha> binary.
# Repository attributes are switched off, so an agent-written .gitattributes cannot decide it.
is_binary_blob() {
    scratch_git cat-file blob "$1" | head -c 8000 > "$gate_sample"
    [ "$(tr -d '\000' < "$gate_sample" | wc -c)" -ne "$(wc -c < "$gate_sample")" ]
}

# revert_blocked_files — restores every binary or oversized file the Run commits added or changed to its content
# before them, in one commit on top of new_tip, and sets publish_tip to it (new_tip when nothing is blocked). The
# content before the run is <D> for a rebased tip and <base> otherwise: restoring a rebased tip to <base> would undo
# the default branch's own change to the path. A file that did not exist there is deleted; a deletion is never
# gated. Each reverted file is listed for the result, identifying the reverted bytes (blob, sha256 and mode of the path
# at new_tip, and commit=new_tip, which holds them) and the blob the revert put back (none when it deleted the path):
#   FOUNDRY_REVERTED_FILE reason=binary|oversized size=<bytes> blob=<blob id> sha256=<hex> mode=<mode> restored=<blob id>|none commit=<sha> path=<path; the last field, may hold spaces>
revert_blocked_files() {
    publish_tip="$new_tip"
    : > "$reverted_lines"
    if [ "$tip_kind" = rebased ]; then
        restore_point="$base_default"
    else
        restore_point="$base"
    fi

    list_run_paths
    : > "$gate_index_info"
    while IFS= read -r path; do
        entry="$(tree_entry "$new_tip" "$path")"
        # Deleted at the tip, or not a file (a submodule, or a path that became a directory).
        case "$entry" in
            "") continue ;;
        esac
        # shellcheck disable=SC2086 # entry is "<mode> <type> <sha>".
        set -- $entry
        [ "$2" = blob ] || continue
        mode="$1"
        blob="$3"
        before="$(tree_entry "$restore_point" "$path")"
        # Unchanged from the content before the run (changed, then changed back).
        if [ -n "$before" ] && [ "${before##* }" = "$blob" ]; then
            continue
        fi

        size="$(scratch_git cat-file -s "$blob")"
        if is_binary_blob "$blob"; then
            reason=binary
        elif [ "$size" -gt "$DIFF_GATE_MAX_FILE_BYTES" ]; then
            reason=oversized
        else
            continue
        fi

        sha256="$(scratch_git cat-file blob "$blob" | sha256sum)" \
            || publish_failed transient "hashing the blocked file $path failed"
        sha256="${sha256%% *}"
        # shellcheck disable=SC2086 # before is "<mode> <type> <sha>".
        set -- $before
        if [ "${2:-}" = blob ]; then
            restored="$3"
            printf '%s %s\t%s\000' "$1" "$3" "$path" >> "$gate_index_info"
        else
            restored=none
            printf '0 %s\t%s\000' "$ZERO_SHA" "$path" >> "$gate_index_info"
        fi
        printf 'FOUNDRY_REVERTED_FILE reason=%s size=%s blob=%s sha256=%s mode=%s restored=%s commit=%s path=%s\n' \
            "$reason" "$size" "$blob" "$sha256" "$mode" "$restored" "$new_tip" "$path" >> "$reverted_lines"
    done < "$gate_paths"

    if [ ! -s "$reverted_lines" ]; then
        return 0
    fi

    gate_index="$gate_dir/index"
    rm -f "$gate_index"
    GIT_INDEX_FILE="$gate_index" scratch_git read-tree "$new_tip" 2> "$git_err" \
        || publish_failed transient "reading the run tip for the revert failed: $(last_error)"
    GIT_INDEX_FILE="$gate_index" scratch_git update-index -z --index-info < "$gate_index_info" 2> "$git_err" \
        || publish_failed transient "restoring the blocked files failed: $(last_error)"
    revert_tree="$(GIT_INDEX_FILE="$gate_index" scratch_git write-tree 2> "$git_err")" \
        || publish_failed transient "writing the revert tree failed: $(last_error)"

    {
        printf '%s\n\n' "$DIFF_GATE_REVERT_SUBJECT"
        printf '%s\n\n' "Foundry's diff gate restored these files to their content before the run:"
        sed 's/^FOUNDRY_REVERTED_FILE reason=\([a-z]*\) size=\([0-9]*\) blob=[0-9a-f]* sha256=\([0-9a-f]*\) mode=[0-7]* restored=[0-9a-fnoe]* commit=[0-9a-f]* path=\(.*\)$/- \4 (\1, \2 bytes, sha256 \3)/' "$reverted_lines"
    } > "$gate_message"

    # Dated like the run tip, so publishing the same Run bundle again builds the same commit.
    tip_date="$(scratch_git show -s --format=%cd --date=raw "$new_tip")"
    publish_tip="$(GIT_AUTHOR_NAME="$AUTHOR_NAME" GIT_AUTHOR_EMAIL="$AUTHOR_EMAIL" GIT_AUTHOR_DATE="$tip_date" \
        GIT_COMMITTER_NAME="$AUTHOR_NAME" GIT_COMMITTER_EMAIL="$AUTHOR_EMAIL" GIT_COMMITTER_DATE="$tip_date" \
        scratch_git commit-tree "$revert_tree" -p "$new_tip" -F "$gate_message" 2> "$git_err")" \
        || publish_failed transient "creating the revert commit failed: $(last_error)"
    echo "Reverted $(grep -c . "$reverted_lines") file(s) blocked by the diff gate in $publish_tip" >&2
}

publish() {
    NEWLINE='
'
    run_branch="${RUN_BRANCH:-}"
    run_id="${RUN_ID:-}"
    base_default="${BASE_DEFAULT_SHA:-}"
    base_branch="${BASE_BRANCH_SHA:-}"

    # --- Validate every input before any transfer --------------------------------------------------
    [ -n "${CLONE_URL:-}" ] || publish_invalid "CLONE_URL is required"
    [ -n "${GIT_PAT:-}" ] || publish_invalid "GIT_PAT is required"
    if ! is_branch_name "$run_branch" || ! git check-ref-format "refs/heads/$run_branch"; then
        publish_invalid "RUN_BRANCH is not a valid branch name"
    fi
    printf '%s' "$run_id" | grep -Eqx '[a-zA-Z0-9-]+' || publish_invalid "RUN_ID must match [a-zA-Z0-9-]+"
    side_branch="$run_branch-run-$run_id"
    git check-ref-format "refs/heads/$side_branch" || publish_invalid "the side branch name is not valid"
    is_sha "$base_default" || publish_invalid "BASE_DEFAULT_SHA is not a commit SHA"
    if [ -n "$base_branch" ] && ! is_sha "$base_branch"; then
        publish_invalid "BASE_BRANCH_SHA is not a commit SHA"
    fi
    is_identity "${AUTHOR_NAME:-}" || publish_invalid "AUTHOR_NAME is empty or has unsupported characters"
    is_identity "${AUTHOR_EMAIL:-}" || publish_invalid "AUTHOR_EMAIL is empty or has unsupported characters"
    case "$AUTHOR_EMAIL" in
        *' '*) publish_invalid "AUTHOR_EMAIL is empty or has unsupported characters" ;;
    esac
    auth_url="$(make_clone_url "$CLONE_URL" 2> /dev/null)" || publish_invalid "CLONE_URL must be an https:// URL"

    # --- The Run bundle: the only file read from the Hand-off volume --------------------------------
    run_bundle="$HANDOFF_DIR/out/run.bundle"
    if [ ! -e "$run_bundle" ] && [ ! -L "$run_bundle" ]; then
        publish_nothing "the run left no run bundle"
    fi
    if [ -L "$run_bundle" ] || [ ! -f "$run_bundle" ]; then
        publish_invalid "the run bundle is not a regular file"
    fi

    ASKPASS_FILE="$(mktemp)"
    git_err="$(mktemp)"
    commit_map="$(mktemp)"
    commit_object="$(mktemp)"
    rewritten_object="$(mktemp)"
    run_commit_list="$(mktemp)"
    run_commit_lines="$(mktemp)"
    reverted_lines="$(mktemp)"
    generic_lines="$(mktemp)"
    gate_dir="$(mktemp -d)"
    gate_paths_raw="$gate_dir/paths.raw"
    gate_paths="$gate_dir/paths"
    gate_sample="$gate_dir/sample"
    gate_index_info="$gate_dir/index-info"
    gate_message="$gate_dir/message"
    scan_template="$gate_dir/scan.tmpl"
    scan_report="$gate_dir/scan.report"
    scan_findings="$gate_dir/scan.findings"
    scan_provider="$gate_dir/scan.provider"
    scan_err="$gate_dir/scan.err"
    scan_ignore="$gate_dir/scan.ignore"
    trap 'rm -rf "$ASKPASS_FILE" "$git_err" "$commit_map" "$commit_object" "$rewritten_object" "$run_commit_list" "$run_commit_lines" "$reverted_lines" "$generic_lines" "$gate_dir"' EXIT
    printf '%s\n' "#!/bin/sh" "$(make_askpass_script)" > "$ASKPASS_FILE"
    chmod 700 "$ASKPASS_FILE"

    # --- A fresh scratch repository with safe configuration ----------------------------------------
    REPO_DIR="$WORK_DIR/repo"
    rm -rf "$REPO_DIR"
    git init --quiet --bare --template= "$REPO_DIR" 2> "$git_err" \
        || publish_failed transient "could not create the scratch repository: $(last_error)"
    git -C "$REPO_DIR" config core.hooksPath /dev/null

    # --- The remote's run branch and default branch, into Foundry-owned refs ------------------------
    refs="$(provider_git ls-remote --symref "$auth_url" HEAD "refs/heads/$run_branch" 2> "$git_err")" \
        || fail_git "could not reach the repository"
    default_branch="$(printf '%s\n' "$refs" \
        | awk -F '\t' '$2 == "HEAD" && sub(/^ref: refs\/heads\//, "", $1) { print $1; exit }')"
    if [ -z "$default_branch" ] || ! is_branch_name "$default_branch"; then
        publish_failed permanent "the repository has no usable default branch"
    fi
    if [ "$default_branch" = "$run_branch" ]; then
        publish_invalid "RUN_BRANCH is the default branch"
    fi
    refspecs="+refs/heads/$default_branch:refs/foundry/default"
    if [ -n "$(remote_sha "refs/heads/$run_branch")" ]; then
        refspecs="$refspecs +refs/heads/$run_branch:refs/foundry/remote-branch"
    fi
    # shellcheck disable=SC2086 # refspecs holds whitespace-free refspecs.
    provider_git fetch --quiet --no-tags "$auth_url" $refspecs 2> "$git_err" \
        || fail_git "fetching the repository failed"

    # The base commits recorded at Prepare are normally ancestors of what was just fetched; one that a
    # force push removed from the branches is fetched by SHA.
    for base_sha in "$base_default" "$base_branch"; do
        [ -n "$base_sha" ] || continue
        if ! scratch_git cat-file -e "$base_sha^{commit}" 2> /dev/null; then
            provider_git fetch --quiet --no-tags "$auth_url" "$base_sha:refs/foundry/base-$base_sha" 2> "$git_err" \
                || fail_git "the run's base commit $base_sha is not on the remote"
        fi
    done

    # --- Verify the bundle and fetch its tip into a Foundry-owned ref --------------------------------
    scratch_git bundle verify "$run_bundle" > /dev/null 2> "$git_err" \
        || publish_invalid "the run bundle failed verification: $(last_error)"
    bundle_heads="$(scratch_git bundle list-heads "$run_bundle" 2> "$git_err")" \
        || publish_invalid "the run bundle's heads cannot be read: $(last_error)"
    tip_ref="$(printf '%s\n' "$bundle_heads" | awk '$2 == "HEAD" { print $2; exit }')"
    if [ -z "$tip_ref" ]; then
        if [ "$(printf '%s\n' "$bundle_heads" | grep -c .)" -ne 1 ]; then
            publish_invalid "the run bundle does not have a single tip"
        fi
        tip_ref="$(printf '%s\n' "$bundle_heads" | awk '{ print $2 }')"
    fi
    printf '%s' "$tip_ref" | grep -Eqx 'HEAD|refs/[A-Za-z0-9._/-]+' \
        || publish_invalid "the run bundle's tip has an unsupported ref name"
    scratch_git -c fetch.fsckObjects=true fetch --quiet --no-tags "$run_bundle" "$tip_ref:refs/foundry/run-tip" 2> "$git_err" \
        || publish_invalid "the run bundle cannot be fetched: $(last_error)"
    tip="$(scratch_git rev-parse --verify --quiet "refs/foundry/run-tip^{commit}")" \
        || publish_invalid "the run bundle's tip is not a commit"

    # --- Ancestry (ADR 0101): forward from the run's base, or rebased onto the default branch --------
    if [ -n "$base_branch" ]; then
        base="$base_branch"
    else
        base="$base_default"
    fi
    if scratch_git merge-base --is-ancestor "$base" "$tip"; then
        tip_kind=forward
    elif [ -n "$base_branch" ] && scratch_git merge-base --is-ancestor "$base_default" "$tip"; then
        tip_kind=rebased
    else
        publish_invalid "run tip does not descend from the run's base"
    fi
    echo "Run tip $tip is $tip_kind" >&2

    # --- Run commits: tip --not <base> <D>, rewritten oldest first ------------------------------------
    scratch_git rev-list --topo-order --reverse "$tip" --not "$base" "$base_default" > "$run_commit_list" \
        || publish_failed transient "listing the run commits failed"
    if [ ! -s "$run_commit_list" ]; then
        publish_nothing "the run bundle holds no commits beyond the run's base"
    fi

    : > "$commit_map"
    : > "$run_commit_lines"
    while read -r old_sha; do
        scratch_git cat-file commit "$old_sha" > "$commit_object" \
            || publish_invalid "the run commit $old_sha cannot be read"
        rewrite_commit "$commit_object" > "$rewritten_object" \
            || publish_failed transient "rewriting the run commit $old_sha failed"
        new_sha="$(scratch_git hash-object -t commit -w "$rewritten_object" 2> "$git_err")" \
            || publish_invalid "the run commit $old_sha cannot be rewritten: $(last_error)"
        printf '%s %s\n' "$old_sha" "$new_sha" >> "$commit_map"
        subject="$(scratch_git show -s --format=%s "$new_sha" | tr -d '\r')"
        printf 'FOUNDRY_RUN_COMMIT %s %s\n' "$new_sha" "$subject" >> "$run_commit_lines"
    done < "$run_commit_list"
    new_tip="$(map_sha "$tip")"
    [ -n "$new_tip" ] || publish_failed transient "the rewritten run tip is missing"
    echo "Rewrote $(grep -c . "$run_commit_list") run commit(s); new tip $new_tip" >&2

    # --- Diff gate: a secret pushes nothing; binary and oversized files are reverted ------------------
    scan_secrets
    revert_blocked_files

    # --- Push ----------------------------------------------------------------------------------------
    remote_head="$(scratch_git rev-parse --verify --quiet "refs/foundry/remote-branch^{commit}" || true)"

    # Already on the branch (a retried publish whose result was lost): nothing to push.
    if [ -n "$remote_head" ] && scratch_git merge-base --is-ancestor "$publish_tip" "$remote_head"; then
        echo "The run is already on $run_branch" >&2
        publish_published "$remote_head"
    fi

    if [ "$tip_kind" = rebased ]; then
        if [ "$remote_head" != "$base_branch" ]; then
            echo "$run_branch moved since Prepare; a rebased run is never merged" >&2
            publish_diverged "$publish_tip"
        fi
        if push_ref "$publish_tip" "$run_branch" "$base_branch"; then
            publish_published "$publish_tip"
        fi
        if grep -q '\[remote rejected\]' "$git_err"; then
            publish_diverged "$publish_tip" force-push-protected
        fi
        if grep -q '\[rejected\]' "$git_err"; then
            publish_diverged "$publish_tip"
        fi
        fail_git "pushing $run_branch failed"
    fi

    # A forward tip. An absent remote branch (a Fresh run, or a branch deleted during the run) is
    # created; a branch still at the run's base (or at any other ancestor of the tip) is fast-forwarded.
    if [ -z "$remote_head" ] || scratch_git merge-base --is-ancestor "$remote_head" "$publish_tip"; then
        push_ref "$publish_tip" "$run_branch" || fail_push "pushing $run_branch failed"
        publish_published "$publish_tip"
    fi

    # The remote branch moved since Prepare (someone pushed during the run): merge it with the run.
    echo "$run_branch moved since Prepare; merging it with the run" >&2
    if merge_tree="$(scratch_git merge-tree --write-tree --no-messages "$publish_tip" "$remote_head" 2> "$git_err")"; then
        merge_tree="$(printf '%s\n' "$merge_tree" | sed -n 1p)"
        merge_sha="$(GIT_AUTHOR_NAME="$AUTHOR_NAME" GIT_AUTHOR_EMAIL="$AUTHOR_EMAIL" \
            GIT_COMMITTER_NAME="$AUTHOR_NAME" GIT_COMMITTER_EMAIL="$AUTHOR_EMAIL" \
            scratch_git commit-tree "$merge_tree" -p "$publish_tip" -p "$remote_head" \
                -m "Merge remote-tracking branch 'origin/$run_branch' into $run_branch" 2> "$git_err")" \
            || publish_failed transient "creating the merge commit failed: $(last_error)"
        push_ref "$merge_sha" "$run_branch" || fail_push "pushing $run_branch failed"
        publish_published "$merge_sha"
    fi
    echo "The merge conflicts" >&2
    publish_diverged "$publish_tip"
}

# ===========================================================================
# Probe mode (host pause)
#
# Tells whether the provider can be reached now: one ls-remote HEAD against CLONE_URL, with the token offered only
# through GIT_ASKPASS, exactly as Prepare offers it. Prints one stdout line:
#   FOUNDRY_PROBE result=reachable|unreachable detail=<one line>
# unreachable is exactly classify_error's unreachable; every other outcome, success or failure (a refused token, a
# missing repository), is reachable: the provider answered. There is no retry here; Foundry's probe schedule is the
# retry. Exit status: 0 whenever the line was printed; non-zero, with no line, for invalid input.
# ===========================================================================
probe() {
    : "${CLONE_URL:?CLONE_URL is required}"
    : "${GIT_PAT:?GIT_PAT is required}"

    if ! auth_url="$(make_clone_url "$CLONE_URL")"; then
        echo "CLONE_URL must be an https:// URL" >&2
        exit 1
    fi

    ASKPASS_FILE="$(mktemp)"
    git_err="$(mktemp)"
    trap 'rm -f "$ASKPASS_FILE" "$git_err"' EXIT
    printf '%s\n' "#!/bin/sh" "$(make_askpass_script)" > "$ASKPASS_FILE"
    chmod 700 "$ASKPASS_FILE"

    # ls-remote runs in a fresh, template-free scratch repository, as Prepare's does, so no ambient repository
    # configuration applies.
    REPO_DIR="$WORK_DIR/repo"
    rm -rf "$REPO_DIR"
    if ! git init --quiet --bare --template= "$REPO_DIR" 2> "$git_err"; then
        echo "could not create the scratch repository: $(last_error)" >&2
        exit 1
    fi
    git -C "$REPO_DIR" config core.hooksPath /dev/null

    if provider_git ls-remote "$auth_url" HEAD > /dev/null 2> "$git_err"; then
        printf 'FOUNDRY_PROBE result=reachable detail=%s\n' "the provider answered ls-remote"
        exit 0
    fi

    result=reachable
    if [ "$(classify_error "$(cat "$git_err")")" = unreachable ]; then
        result=unreachable
    fi
    printf 'FOUNDRY_PROBE result=%s detail=%s\n' "$result" "$(one_line "$(last_error)")"
    exit 0
}

# ===========================================================================
# Proxy-probe mode (package-proxy pause)
#
# Tells whether the Package Source Proxy can be reached now: one unauthenticated request to PROXY_URL, the proxy's
# base URL as a worker sees it. Prints one stdout line:
#   FOUNDRY_PROXY_PROBE result=reachable|unreachable detail=<one line>
# reachable when any HTTP status line came back, whatever its status (a 404 at the base path included): the proxy
# answered. unreachable otherwise (DNS failure, refused or unreachable connection, timeout). There is no retry here;
# Foundry's probe schedule is the retry. Exit status: 0 whenever the line was printed; non-zero, with no line, for
# invalid input. The options used (-S, -T, -t, -O) are the ones BusyBox wget, which the image carries, and GNU wget
# share.
# ===========================================================================
PROXY_PROBE_TIMEOUT_SECONDS=10

proxy_probe() {
    : "${PROXY_URL:?PROXY_URL is required}"

    case "$PROXY_URL" in
        http://* | https://*) ;;
        *)
            echo "PROXY_URL must be an http:// or https:// URL" >&2
            exit 1
            ;;
    esac

    wget_err="$(mktemp)"
    trap 'rm -f "$wget_err"' EXIT

    # -S prints the server's status line on stderr, which is what tells an HTTP error (an answer) from no answer.
    if wget -S -T "$PROXY_PROBE_TIMEOUT_SECONDS" -t 1 -O /dev/null "$PROXY_URL" 2> "$wget_err"; then
        printf 'FOUNDRY_PROXY_PROBE result=reachable detail=%s\n' "the proxy answered"
        exit 0
    fi

    status_line="$(tr -d '\r' < "$wget_err" | grep -m 1 -o 'HTTP/[0-9.]* [0-9][0-9][0-9].*' || true)"
    if [ -n "$status_line" ]; then
        printf 'FOUNDRY_PROXY_PROBE result=reachable detail=the proxy answered %s\n' "$(one_line "$status_line")"
        exit 0
    fi

    error="$(grep -v '^ *$' "$wget_err" | tail -n 1 || true)"
    printf 'FOUNDRY_PROXY_PROBE result=unreachable detail=%s\n' "$(one_line "${error:-no HTTP response}")"
    exit 0
}

# ===========================================================================
# Rebase mode (run-less, like probe)
#
# Rebases a pull request's branch (RUN_BRANCH) onto the default-branch head and pushes it, leased on the branch head
# fetched here, so a push made meanwhile is never overwritten. Ancestry is decided after this mode's own fetch. The
# rebase is plain `git rebase` in a git worktree of the bare scratch repository: it keeps each commit's author and
# patch, drops commits already upstream, and leaves a merge commit out, so the result is linear. The committer is
# AUTHOR_NAME <AUTHOR_EMAIL>. Nothing is pushed anywhere but the branch itself: a rebase carries no new work, so
# there is no side branch.
#
# REBASE_CHECK_ONLY=1 asks only whether the branch would rebase cleanly: every step runs as above, but nothing is
# pushed, so a check starts no CI. A clean rebase, or one whose every commit is already upstream, reports clean;
# up_to_date, conflict, not_found and failed keep their meaning, and rebased, stale_head and force_push_protected never
# occur.
#
# Stdout carries, last, exactly one result line Foundry parses:
#   FOUNDRY_REBASE result=up_to_date
#   FOUNDRY_REBASE result=clean (check only)
#   FOUNDRY_REBASE result=rebased head=<sha>
#   FOUNDRY_REBASE result=conflict
#   FOUNDRY_REBASE result=already_upstream
#   FOUNDRY_REBASE result=stale_head
#   FOUNDRY_REBASE result=force_push_protected
#   FOUNDRY_REBASE result=not_found
#   FOUNDRY_REBASE result=failed kind=permanent|transient|unreachable|rejected|refused reason=<one line; the last field>
# Exit status: 1 for failed, 0 otherwise.
# ===========================================================================

rebase_result() {
    printf 'FOUNDRY_REBASE result=%s\n' "$1"
    exit 0
}

# git in the rebase worktree with hooks off, never touching the network.
worktree_git() {
    git -C "$WORKTREE_DIR" -c core.hooksPath=/dev/null "$@"
}

rebase() {
    NEWLINE='
'
    result_tag=FOUNDRY_REBASE
    run_branch="${RUN_BRANCH:-}"

    [ -n "${CLONE_URL:-}" ] || publish_invalid "CLONE_URL is required"
    [ -n "${GIT_PAT:-}" ] || publish_invalid "GIT_PAT is required"
    if ! is_branch_name "$run_branch" || ! git check-ref-format "refs/heads/$run_branch"; then
        publish_invalid "RUN_BRANCH is not a valid branch name"
    fi
    is_identity "${AUTHOR_NAME:-}" || publish_invalid "AUTHOR_NAME is empty or has unsupported characters"
    is_identity "${AUTHOR_EMAIL:-}" || publish_invalid "AUTHOR_EMAIL is empty or has unsupported characters"
    case "$AUTHOR_EMAIL" in
        *' '*) publish_invalid "AUTHOR_EMAIL is empty or has unsupported characters" ;;
    esac
    auth_url="$(make_clone_url "$CLONE_URL" 2> /dev/null)" || publish_invalid "CLONE_URL must be an https:// URL"

    REPO_DIR="$WORK_DIR/repo"
    WORKTREE_DIR="$WORK_DIR/rebase"
    ASKPASS_FILE="$(mktemp)"
    git_err="$(mktemp)"
    trap 'rm -rf "$ASKPASS_FILE" "$git_err" "$WORKTREE_DIR"' EXIT
    printf '%s\n' "#!/bin/sh" "$(make_askpass_script)" > "$ASKPASS_FILE"
    chmod 700 "$ASKPASS_FILE"

    rm -rf "$REPO_DIR" "$WORKTREE_DIR"
    git init --quiet --bare --template= "$REPO_DIR" 2> "$git_err" \
        || publish_failed transient "could not create the scratch repository: $(last_error)"
    git -C "$REPO_DIR" config core.hooksPath /dev/null

    refs="$(provider_git ls-remote --symref "$auth_url" HEAD "refs/heads/$run_branch" 2> "$git_err")" \
        || fail_git "could not reach the repository"
    default_branch="$(printf '%s\n' "$refs" \
        | awk -F '\t' '$2 == "HEAD" && sub(/^ref: refs\/heads\//, "", $1) { print $1; exit }')"
    if [ -z "$default_branch" ] || ! is_branch_name "$default_branch"; then
        publish_failed permanent "the repository has no usable default branch"
    fi
    if [ "$default_branch" = "$run_branch" ]; then
        publish_invalid "RUN_BRANCH is the default branch"
    fi
    if [ -z "$(remote_sha "refs/heads/$run_branch")" ]; then
        echo "$run_branch does not exist on the remote" >&2
        rebase_result not_found
    fi
    provider_git fetch --quiet --no-tags "$auth_url" \
        "+refs/heads/$default_branch:refs/foundry/default" "+refs/heads/$run_branch:refs/foundry/branch" 2> "$git_err" \
        || fail_git "fetching the repository failed"
    default_sha="$(scratch_git rev-parse --verify "refs/foundry/default^{commit}")"
    branch_sha="$(scratch_git rev-parse --verify "refs/foundry/branch^{commit}")"

    if scratch_git merge-base --is-ancestor "$default_sha" "$branch_sha"; then
        echo "$run_branch already contains $default_branch at $default_sha" >&2
        rebase_result up_to_date
    fi

    scratch_git worktree add --quiet --detach "$WORKTREE_DIR" "$branch_sha" > "$git_err" 2>&1 \
        || fail_git "checking out $run_branch failed"
    if ! GIT_COMMITTER_NAME="$AUTHOR_NAME" GIT_COMMITTER_EMAIL="$AUTHOR_EMAIL" \
        worktree_git rebase --no-autosquash "$default_sha" > "$git_err" 2>&1; then
        # Only a rebase stopped part-way has something to abort, and that is a conflict; any other failure never began.
        if worktree_git rebase --abort > /dev/null 2>&1; then
            echo "Rebasing $run_branch onto $default_branch conflicts; nothing is pushed" >&2
            rebase_result conflict
        fi
        fail_git "rebasing $run_branch failed"
    fi
    new_head="$(worktree_git rev-parse --verify HEAD)"

    if [ "${REBASE_CHECK_ONLY:-}" = 1 ]; then
        echo "Rebasing $run_branch onto $default_branch is clean; this is a check, so nothing is pushed" >&2
        rebase_result clean
    fi

    if [ "$new_head" = "$default_sha" ]; then
        echo "Every commit on $run_branch is already on $default_branch; nothing is pushed" >&2
        rebase_result already_upstream
    fi

    if push_ref "$new_head" "$run_branch" "$branch_sha"; then
        printf 'FOUNDRY_REBASE result=rebased head=%s\n' "$new_head"
        exit 0
    fi
    if grep -q '\[remote rejected\]' "$git_err"; then
        rebase_result force_push_protected
    fi
    if grep -q '\[rejected\]' "$git_err"; then
        rebase_result stale_head
    fi
    fail_git "pushing $run_branch failed"
}

# ===========================================================================
# Restore mode (run-less, like rebase)
#
# Restores files the diff gate reverted, once a person allowed them: their bytes are taken only from the branch's own
# history, where the run commit that the gate reverted still holds them, so the Publisher reaches nothing but the
# provider's git host. The request is <handoff>/in/restore/files.tsv, one line per file:
#   <blob id><TAB><sha256><TAB><mode><TAB><restored blob id|none><TAB><path; the last field, may hold spaces>
# as the gate's FOUNDRY_REVERTED_FILE line reported it. The branch (RUN_BRANCH) is fetched into a fresh repository and
# each file is checked: its blob must be reachable from the branch with content of that sha256, and its path at the head
# must still hold what the gate restored (nothing for none). The head must be EXPECTED_HEAD, the head the person saw.
# Only when every check passes is one commit made on the head with each blob at its path and mode, authored and
# committed as AUTHOR_NAME <AUTHOR_EMAIL>, and pushed leased on EXPECTED_HEAD. It is never retried: the person approved
# the files against that head.
#
# Stdout carries one refusal line per failing check, then, last, exactly one result line Foundry parses:
#   FOUNDRY_RESTORE_REFUSED reason=stale_head
#   FOUNDRY_RESTORE_REFUSED reason=blob_unreachable path=<path; the last field>
#   FOUNDRY_RESTORE_REFUSED reason=path_changed path=<path; the last field>
#   FOUNDRY_RESTORE result=pushed head=<sha> files=<n>
#   FOUNDRY_RESTORE result=refused
#   FOUNDRY_RESTORE result=failed kind=permanent|transient|unreachable|rejected|refused reason=<one line; the last field>
# Exit status: 1 for failed, 0 otherwise.
# ===========================================================================

RESTORE_SUBJECT="chore: allow files reverted by the Foundry diff gate"

restore_refused() {
    printf 'FOUNDRY_RESTORE result=refused\n'
    exit 0
}

# read_restore_request — validates every line of the request file into $restore_lines, one
# "<blob>\t<sha256>\t<mode>\t<restored>\t<path>" per line, before any network call.
read_restore_request() {
    request_file="$HANDOFF_DIR/in/restore/files.tsv"
    [ -f "$request_file" ] || publish_invalid "the restore request file is missing"
    : > "$restore_lines"
    : > "$restore_paths"
    count=0
    while IFS= read -r line || [ -n "$line" ]; do
        line="${line%"$CARRIAGE_RETURN"}"
        [ -n "$line" ] || continue
        count=$((count + 1))
        blob="${line%%"$TAB"*}"
        rest="${line#*"$TAB"}"
        sha256="${rest%%"$TAB"*}"
        rest="${rest#*"$TAB"}"
        mode="${rest%%"$TAB"*}"
        rest="${rest#*"$TAB"}"
        restored="${rest%%"$TAB"*}"
        path="${rest#*"$TAB"}"
        if [ "$path" = "$rest" ]; then
            publish_invalid "restore request line $count does not have five fields"
        fi
        is_sha "$blob" || publish_invalid "restore request line $count has an invalid blob id"
        printf '%s' "$sha256" | grep -Eqx '[0-9a-f]{64}' || publish_invalid "restore request line $count has an invalid sha256"
        case "$mode" in
            100644|100755) ;;
            *) publish_invalid "restore request line $count has an unsupported mode" ;;
        esac
        if [ "$restored" != none ] && ! is_sha "$restored"; then
            publish_invalid "restore request line $count has an invalid restored blob id"
        fi
        [ -n "$path" ] || publish_invalid "restore request line $count has an empty path"
        if grep -Fqx -- "$path" "$restore_paths"; then
            publish_invalid "restore request line $count lists a path twice"
        fi
        printf '%s\n' "$path" >> "$restore_paths"
        printf '%s\t%s\t%s\t%s\t%s\n' "$blob" "$sha256" "$mode" "$restored" "$path" >> "$restore_lines"
    done < "$request_file"
    [ "$count" -gt 0 ] || publish_invalid "the restore request lists no file"
}

# restore_check <blob> <sha256> <restored> <path> — prints the refusal line for one file whose check fails; nothing for
# a file that passes.
restore_check() {
    if [ "$(scratch_git cat-file -t "$1" 2> /dev/null)" != blob ]; then
        printf 'FOUNDRY_RESTORE_REFUSED reason=blob_unreachable path=%s\n' "$4"
        return 0
    fi
    actual="$(scratch_git cat-file blob "$1" | sha256sum)" \
        || publish_failed transient "hashing $4 failed"
    if [ "${actual%% *}" != "$2" ]; then
        printf 'FOUNDRY_RESTORE_REFUSED reason=blob_unreachable path=%s\n' "$4"
        return 0
    fi
    entry="$(tree_entry "$branch_sha" "$4")"
    if [ "$3" = none ]; then
        [ -z "$entry" ] && return 0
    else
        # shellcheck disable=SC2086 # entry is "<mode> <type> <sha>".
        set -- "$@" $entry
        [ "${6:-}" = blob ] && [ "${7:-}" = "$3" ] && return 0
    fi
    printf 'FOUNDRY_RESTORE_REFUSED reason=path_changed path=%s\n' "$4"
}

restore() {
    NEWLINE='
'
    TAB="$(printf '\t')"
    CARRIAGE_RETURN="$(printf '\r')"
    result_tag=FOUNDRY_RESTORE
    run_branch="${RUN_BRANCH:-}"
    expected_head="${EXPECTED_HEAD:-}"

    [ -n "${CLONE_URL:-}" ] || publish_invalid "CLONE_URL is required"
    [ -n "${GIT_PAT:-}" ] || publish_invalid "GIT_PAT is required"
    if ! is_branch_name "$run_branch" || ! git check-ref-format "refs/heads/$run_branch"; then
        publish_invalid "RUN_BRANCH is not a valid branch name"
    fi
    is_sha "$expected_head" || publish_invalid "EXPECTED_HEAD is not a commit sha"
    is_identity "${AUTHOR_NAME:-}" || publish_invalid "AUTHOR_NAME is empty or has unsupported characters"
    is_identity "${AUTHOR_EMAIL:-}" || publish_invalid "AUTHOR_EMAIL is empty or has unsupported characters"
    case "$AUTHOR_EMAIL" in
        *' '*) publish_invalid "AUTHOR_EMAIL is empty or has unsupported characters" ;;
    esac
    auth_url="$(make_clone_url "$CLONE_URL" 2> /dev/null)" || publish_invalid "CLONE_URL must be an https:// URL"

    REPO_DIR="$WORK_DIR/repo"
    ASKPASS_FILE="$(mktemp)"
    git_err="$(mktemp)"
    restore_lines="$(mktemp)"
    restore_paths="$(mktemp)"
    restore_index="$(mktemp -u)"
    restore_message="$(mktemp)"
    trap 'rm -f "$ASKPASS_FILE" "$git_err" "$restore_lines" "$restore_paths" "$restore_index" "$restore_message"' EXIT

    read_restore_request

    printf '%s\n' "#!/bin/sh" "$(make_askpass_script)" > "$ASKPASS_FILE"
    chmod 700 "$ASKPASS_FILE"

    rm -rf "$REPO_DIR"
    git init --quiet --bare --template= "$REPO_DIR" 2> "$git_err" \
        || publish_failed transient "could not create the scratch repository: $(last_error)"
    git -C "$REPO_DIR" config core.hooksPath /dev/null

    refs="$(provider_git ls-remote "$auth_url" "refs/heads/$run_branch" 2> "$git_err")" \
        || fail_git "could not reach the repository"
    if [ -z "$(remote_sha "refs/heads/$run_branch")" ]; then
        publish_failed permanent "$run_branch does not exist on the remote"
    fi
    provider_git fetch --quiet --no-tags "$auth_url" "+refs/heads/$run_branch:refs/foundry/branch" 2> "$git_err" \
        || fail_git "fetching the repository failed"
    branch_sha="$(scratch_git rev-parse --verify "refs/foundry/branch^{commit}")"

    if [ "$branch_sha" != "$expected_head" ]; then
        echo "$run_branch is at $branch_sha, not the expected $expected_head; nothing is pushed" >&2
        printf 'FOUNDRY_RESTORE_REFUSED reason=stale_head\n'
        restore_refused
    fi

    refused=""
    while IFS="$TAB" read -r blob sha256 mode restored path; do
        refusal="$(restore_check "$blob" "$sha256" "$restored" "$path")"
        if [ -n "$refusal" ]; then
            printf '%s\n' "$refusal"
            refused=1
        fi
    done < "$restore_lines"
    if [ -n "$refused" ]; then
        echo "A requested file failed its check; nothing is pushed" >&2
        restore_refused
    fi

    GIT_INDEX_FILE="$restore_index" scratch_git read-tree "$branch_sha" 2> "$git_err" \
        || publish_failed transient "reading the branch head failed: $(last_error)"
    {
        printf '%s\n\n' "$RESTORE_SUBJECT"
        while IFS="$TAB" read -r blob sha256 mode restored path; do
            GIT_INDEX_FILE="$restore_index" scratch_git update-index --add --cacheinfo "$mode,$blob,$path" 2> "$git_err" \
                || publish_failed permanent "restoring $path failed: $(last_error)"
            printf -- '- %s (sha256 %s)\n' "$path" "$sha256"
        done < "$restore_lines"
    } > "$restore_message"
    restore_tree="$(GIT_INDEX_FILE="$restore_index" scratch_git write-tree 2> "$git_err")" \
        || publish_failed transient "writing the restore tree failed: $(last_error)"
    new_head="$(GIT_AUTHOR_NAME="$AUTHOR_NAME" GIT_AUTHOR_EMAIL="$AUTHOR_EMAIL" \
        GIT_COMMITTER_NAME="$AUTHOR_NAME" GIT_COMMITTER_EMAIL="$AUTHOR_EMAIL" \
        scratch_git commit-tree "$restore_tree" -p "$branch_sha" -F "$restore_message" 2> "$git_err")" \
        || publish_failed transient "creating the restore commit failed: $(last_error)"

    if push_ref "$new_head" "$run_branch" "$expected_head"; then
        printf 'FOUNDRY_RESTORE result=pushed head=%s files=%s\n' "$new_head" "$count"
        exit 0
    fi
    if grep -q '\[rejected\]' "$git_err"; then
        echo "$run_branch moved after the fetch; nothing is pushed" >&2
        printf 'FOUNDRY_RESTORE_REFUSED reason=stale_head\n'
        restore_refused
    fi
    fail_push "pushing $run_branch failed"
}

case "${1:-}" in
    prepare) prepare ;;
    publish) publish ;;
    probe) probe ;;
    proxy-probe) proxy_probe ;;
    rebase) rebase ;;
    restore) restore ;;
    audit) audit ;;
    *)
        echo "usage: publisher.sh prepare|publish|probe|proxy-probe|rebase|restore|audit" >&2
        exit 64
        ;;
esac
