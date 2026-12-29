#!/usr/bin/env bats
# Tests for publisher/publisher.sh (ADR 0100, ADR 0101).

bats_require_minimum_version 1.5.0
#
# The publisher runs real git against a local "remote" repository: a git wrapper first on PATH maps the
# https clone URL the publisher builds to that repository, records each invocation's arguments and the
# environment git saw, and reads the password the GIT_ASKPASS helper would give, before handing over to
# the real git.

PUBLISHER="$(cd "$(dirname "$BATS_TEST_FILENAME")/.." && pwd)/publisher/publisher.sh"

AUTH_URL="https://oauth2@git.example.test/owner/repo.git"
# The audit target's repository, as the publisher builds its URL from TARGET_CLONE_URL.
TARGET_AUTH_URL="https://oauth2@git.example.test/owner/target.git"

setup() {
    REAL_GIT="$(command -v git)"
    export FAKE_BIN_DIR="$BATS_TEST_TMPDIR/bin"
    mkdir -p "$FAKE_BIN_DIR"
    export PATH="$FAKE_BIN_DIR:$PATH"

    export FOUNDRY_HANDOFF_DIR="$BATS_TEST_TMPDIR/handoff"
    export FOUNDRY_WORK_DIR="$BATS_TEST_TMPDIR/work"
    export FOUNDRY_SCREENSHOTS_DIR="$BATS_TEST_TMPDIR/screenshots"
    mkdir -p "$FOUNDRY_HANDOFF_DIR" "$FOUNDRY_WORK_DIR" "$FOUNDRY_SCREENSHOTS_DIR"

    # Publish mode scans with Foundry's own scanner configuration, the file the image copies to /etc/foundry.
    export FOUNDRY_GITLEAKS_CONFIG
    FOUNDRY_GITLEAKS_CONFIG="$(cd "$(dirname "$BATS_TEST_FILENAME")/.." && pwd)/publisher/gitleaks.toml"
    command -v gitleaks > /dev/null || {
        echo "gitleaks must be on PATH to run the publisher suite" >&2
        return 1
    }

    export CLONE_URL="https://git.example.test/owner/repo"
    export GIT_PAT="ghp_publisher_token"
    unset RUN_BRANCH RUN_ID BASE_DEFAULT_SHA BASE_BRANCH_SHA AUTHOR_NAME AUTHOR_EMAIL REVIEW_BRANCH REVIEW_COMMIT REBASE_CHECK_ONLY EXPECTED_HEAD
    unset AUDIT_PACKET AUDIT_SUGGESTIONS AUDIT_REPOSITORIES AUDIT_TRACK_RECORD SOURCE_COMMIT
    unset SCREENSHOTS PROVIDER REPOSITORY_API_URL TARGET_CLONE_URL TARGET_GIT_PAT

    REMOTE="$BATS_TEST_TMPDIR/remote.git"
    TARGET_REMOTE="$BATS_TEST_TMPDIR/target.git"
    make_remote main
    make_git_wrapper
    make_sleep_stub
}

# Git's stderr for each way a transfer can fail, captured from git 2.39.5 on 2026-11-13 with
# GIT_TERMINAL_PROMPT=0 git ls-remote <url> HEAD against the URLs in issue #881's notes (and httpbin.org/status/500,
# 429 and 403 for the other statuses), with the URL, host and port swapped for the test's.
GIT_DNS_FAILURE="fatal: unable to access '$AUTH_URL/': Could not resolve host: git.example.test"
GIT_CONNECTION_REFUSED="fatal: unable to access '$AUTH_URL/': Failed to connect to git.example.test port 443 after 0 ms: Couldn't connect to server"
GIT_HTTP_503="fatal: unable to access '$AUTH_URL/': The requested URL returned error: 503"
GIT_HTTP_500="fatal: unable to access '$AUTH_URL/': The requested URL returned error: 500"
GIT_HTTP_429="fatal: unable to access '$AUTH_URL/': The requested URL returned error: 429"
GIT_HTTP_403="fatal: unable to access '$AUTH_URL/': The requested URL returned error: 403"
GIT_NO_CREDENTIALS="fatal: could not read Username for 'https://git.example.test': terminal prompts disabled"

# Git 2.53's stderr when GitHub or GitLab refuses the token (HTTP 403, or a 404 hiding the repository) or rejects
# it (HTTP 401), with the repository, account, host and port swapped for the test's.
GITHUB_PUSH_403="remote: Permission to owner/repo.git denied to bot.
$GIT_HTTP_403"
GITLAB_PUSH_403="remote: You are not allowed to push code to this project.
$GIT_HTTP_403"
GITHUB_NOT_FOUND="remote: Repository not found.
fatal: repository '$AUTH_URL/' not found"
GITLAB_NOT_FOUND="remote: The project you were looking for could not be found or you don't have permission to view it.
fatal: repository '$AUTH_URL/' not found"
GITLAB_AUTHENTICATION_FAILED="remote: HTTP Basic: Access denied. If a password was provided for Git authentication, the password was incorrect or you're required to use a token instead of a password. If a token was provided, it was either incorrect, expired, or improperly scoped.
fatal: Authentication failed for '$AUTH_URL/'"

# provider_errors <stderr>... — the next git transfers with the provider each fail with one <stderr> line, in order;
# transfers after them reach the remote.
provider_errors() {
    printf '%s\n' "$@" >> "$BATS_TEST_TMPDIR/provider_errors"
}

# provider_failure <stderr> — the next git transfer with the provider fails with the whole, possibly multi-line,
# <stderr>, before any provider_errors line is used.
provider_failure() {
    mkdir -p "$BATS_TEST_TMPDIR/provider_failures"
    local count
    count="$(find "$BATS_TEST_TMPDIR/provider_failures" -type f | wc -l)"
    printf '%s\n' "$1" > "$BATS_TEST_TMPDIR/provider_failures/$(printf '%04d' "$count")"
}

# provider_errors_on <subcommand> <stderr>... — the next git <subcommand> transfers with the provider (ls-remote or
# fetch) each fail with one <stderr> line, in order, while other subcommands still reach the remote.
provider_errors_on() {
    local subcommand="$1"
    shift
    printf '%s\n' "$@" >> "$BATS_TEST_TMPDIR/provider_errors.$subcommand"
}

# before_fetch <command> — runs <command> once, just before the next fetch from the provider.
before_fetch() {
    printf '#!/bin/bash\n%s\n' "$1" > "$BATS_TEST_TMPDIR/before_fetch"
    chmod +x "$BATS_TEST_TMPDIR/before_fetch"
}

# A sleep that records its argument and returns at once, so retries cost the suite no time.
make_sleep_stub() {
    cat > "$FAKE_BIN_DIR/sleep" <<EOF
#!/bin/sh
printf '%s\n' "\$*" >> "$BATS_TEST_TMPDIR/sleeps"
EOF
    chmod +x "$FAKE_BIN_DIR/sleep"
}

sleeps() {
    cat "$BATS_TEST_TMPDIR/sleeps" 2> /dev/null || true
}

ls_remote_count() {
    grep -c ' ls-remote ' "$BATS_TEST_TMPDIR/git_args" || true
}

fetch_count() {
    grep -c " fetch .*$AUTH_URL" "$BATS_TEST_TMPDIR/git_args" || true
}

# prepare_gives_up_unreachable <stderr> — Prepare meets <stderr> on every attempt, retries it on the 5s, 15s, 40s
# schedule, then fails at stage=unreachable carrying it.
prepare_gives_up_unreachable() {
    provider_errors "$1" "$1" "$1" "$1"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=unreachable detail=could not reach the repository: $1"* ]]
    [ "$(ls_remote_count)" -eq 4 ]
    [ "$(sleeps)" = "$(printf '5\n15\n40')" ]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/base.bundle" ]
}

# prepare_fails_without_retry <stage> <stderr> — Prepare fails at <stage> on its first attempt, carrying <stderr>.
prepare_fails_without_retry() {
    provider_errors "$2"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=$1 detail=could not reach the repository: $2"* ]]
    [ "$(ls_remote_count)" -eq 1 ]
    [ -z "$(sleeps)" ]
}

# prepare_fails_on_failure_without_retry <stage> <last line> <stderr> — Prepare meets the multi-line <stderr> on its
# first attempt and fails at <stage> carrying git's <last line>, without a retry.
prepare_fails_on_failure_without_retry() {
    provider_failure "$3"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=$1 detail=could not reach the repository: $2"* ]]
    [ "$(ls_remote_count)" -eq 1 ]
    [ -z "$(sleeps)" ]
}

# make_remote <default_branch> — a bare remote whose default branch has one commit.
make_remote() {
    local seed="$BATS_TEST_TMPDIR/seed"
    "$REAL_GIT" init --quiet -b "$1" "$seed"
    "$REAL_GIT" -C "$seed" -c user.name=t -c user.email=t@t commit --quiet --allow-empty -m base
    "$REAL_GIT" clone --quiet --bare "$seed" "$REMOTE"
}

# add_remote_branch <branch> — a branch one commit ahead of the remote's default branch.
add_remote_branch() {
    local seed="$BATS_TEST_TMPDIR/seed"
    "$REAL_GIT" -C "$seed" switch --quiet -c "$1"
    "$REAL_GIT" -C "$seed" -c user.name=t -c user.email=t@t commit --quiet --allow-empty -m "work on $1"
    "$REAL_GIT" -C "$seed" push --quiet "$REMOTE" "$1"
}

make_git_wrapper() {
    cat > "$FAKE_BIN_DIR/git" <<EOF
#!/bin/bash
printf '%s\n' "\$*" >> "$BATS_TEST_TMPDIR/git_args"
if [ -x "$BATS_TEST_TMPDIR/before_push" ] && [[ " \$* " == *" push "* ]]; then
    "$BATS_TEST_TMPDIR/before_push"
    rm "$BATS_TEST_TMPDIR/before_push"
fi
printf 'GIT_CONFIG_NOSYSTEM=%s GIT_CONFIG_GLOBAL=%s\n' "\${GIT_CONFIG_NOSYSTEM-unset}" "\${GIT_CONFIG_GLOBAL-unset}" >> "$BATS_TEST_TMPDIR/git_env"
if [ -n "\${GIT_ASKPASS:-}" ]; then
    "\$GIT_ASKPASS" "Password for '$AUTH_URL': " > "$BATS_TEST_TMPDIR/askpass_answer"
fi
subcommand=""
for arg in "\$@"; do
    case "\$arg" in
        ls-remote|fetch|push) subcommand="\$arg"; break ;;
    esac
done
args=()
for arg in "\$@"; do
    if [ "\$arg" = "$AUTH_URL" ] || [ "\$arg" = "$TARGET_AUTH_URL" ]; then
        mapped="$REMOTE"
        if [ "\$arg" = "$TARGET_AUTH_URL" ]; then
            mapped="$TARGET_REMOTE"
        fi
        if [ "\$subcommand" = fetch ] && [ -x "$BATS_TEST_TMPDIR/before_fetch" ]; then
            "$BATS_TEST_TMPDIR/before_fetch"
            rm "$BATS_TEST_TMPDIR/before_fetch"
        fi
        if [ -n "\$subcommand" ] && [ -s "$BATS_TEST_TMPDIR/provider_errors.\$subcommand" ]; then
            head -n 1 "$BATS_TEST_TMPDIR/provider_errors.\$subcommand" >&2
            sed -i 1d "$BATS_TEST_TMPDIR/provider_errors.\$subcommand"
            exit 128
        fi
        failure="\$(find "$BATS_TEST_TMPDIR/provider_failures" -type f 2> /dev/null | sort | head -n 1)"
        if [ -n "\$failure" ]; then
            cat "\$failure" >&2
            rm "\$failure"
            exit 128
        fi
        if [ -s "$BATS_TEST_TMPDIR/provider_errors" ]; then
            head -n 1 "$BATS_TEST_TMPDIR/provider_errors" >&2
            sed -i 1d "$BATS_TEST_TMPDIR/provider_errors"
            exit 128
        fi
        if [ -n "\${FAKE_GIT_UNREACHABLE:-}" ]; then
            echo "fatal: unable to access '$AUTH_URL': Could not resolve host: git.example.test" >&2
            exit 128
        fi
        if [ -n "\${FAKE_GIT_AUTH_FAILED:-}" ]; then
            echo "remote: Invalid username or token." >&2
            echo "fatal: Authentication failed for '$AUTH_URL'" >&2
            exit 128
        fi
        arg="\$mapped"
    fi
    args+=("\$arg")
done
exec "$REAL_GIT" "\${args[@]}"
EOF
    chmod +x "$FAKE_BIN_DIR/git"
}

remote_sha() {
    "$REAL_GIT" -C "$REMOTE" rev-parse "refs/heads/$1"
}

bundle_heads() {
    "$REAL_GIT" bundle list-heads "$FOUNDRY_HANDOFF_DIR/in/base.bundle"
}

@test "prepare writes in/base.bundle holding the default branch as HEAD" {
    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ -f "$FOUNDRY_HANDOFF_DIR/in/base.bundle" ]
    bundle_heads | grep -qx "$(remote_sha main) refs/heads/main"
    bundle_heads | grep -qx "$(remote_sha main) HEAD"
}

@test "prepare reports the default branch and its head on a single FOUNDRY_BASE line" {
    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ "$(grep -c '^FOUNDRY_BASE ' <<< "$output")" -eq 1 ]
    grep -qx "FOUNDRY_BASE default_branch=main default_sha=$(remote_sha main)" <<< "$output"
}

@test "prepare follows the remote's default branch, whatever its name" {
    rm -rf "$REMOTE" "$BATS_TEST_TMPDIR/seed"
    make_remote trunk

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    grep -qx "FOUNDRY_BASE default_branch=trunk default_sha=$(remote_sha trunk)" <<< "$output"
}

@test "prepare with RUN_BRANCH also bundles the run's branch and reports its head" {
    add_remote_branch feat/7-work
    export RUN_BRANCH="feat/7-work"

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    bundle_heads | grep -qx "$(remote_sha feat/7-work) refs/heads/feat/7-work"
    bundle_heads | grep -qx "$(remote_sha main) refs/heads/main"
    grep -qx "FOUNDRY_BASE default_branch=main default_sha=$(remote_sha main) branch_sha=$(remote_sha feat/7-work)" <<< "$output"
}

@test "prepare creates out/ world-writable so the worker can write its run bundle" {
    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ -d "$FOUNDRY_HANDOFF_DIR/out" ]
    [ "$(stat -c '%a' "$FOUNDRY_HANDOFF_DIR/out")" = "777" ]
}

@test "prepare without RUN_BRANCH bundles no other branch" {
    add_remote_branch feat/7-work

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    ! bundle_heads | grep -q "feat/7-work"
}

@test "a worker clone of the bundle checks out the default branch" {
    add_remote_branch feat/7-work
    export RUN_BRANCH="feat/7-work"
    run sh "$PUBLISHER" prepare
    [ "$status" -eq 0 ]

    "$REAL_GIT" clone --quiet "$FOUNDRY_HANDOFF_DIR/in/base.bundle" "$BATS_TEST_TMPDIR/clone"

    [ "$("$REAL_GIT" -C "$BATS_TEST_TMPDIR/clone" rev-parse HEAD)" = "$(remote_sha main)" ]
    [ "$("$REAL_GIT" -C "$BATS_TEST_TMPDIR/clone" rev-parse origin/feat/7-work)" = "$(remote_sha feat/7-work)" ]
}

@test "a missing run branch fails at stage=clone with a branch-missing reason and writes no bundle" {
    export RUN_BRANCH="feat/7-deleted"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=the run's branch feat/7-deleted does not exist on the remote"* ]]
    [[ "$output" != *"FOUNDRY_BASE"* ]]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/base.bundle" ]
}

@test "an empty repository fails at stage=clone with a clear reason" {
    rm -rf "$REMOTE"
    "$REAL_GIT" init --quiet --bare "$REMOTE"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=the repository has no default branch to clone (is it empty?)"* ]]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/base.bundle" ]
}

@test "an unreachable provider is retried, then fails at stage=unreachable carrying git's last error" {
    export FAKE_GIT_UNREACHABLE=1

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=unreachable detail=could not reach the repository: fatal: unable to access"* ]]
    [ "$(ls_remote_count)" -eq 4 ]
}

@test "a DNS failure is retried after 5s, 15s and 40s, then fails at stage=unreachable" {
    prepare_gives_up_unreachable "$GIT_DNS_FAILURE"
}

@test "a refused connection is retried, then fails at stage=unreachable" {
    prepare_gives_up_unreachable "$GIT_CONNECTION_REFUSED"
}

@test "an HTTP 503 is retried, then fails at stage=unreachable" {
    prepare_gives_up_unreachable "$GIT_HTTP_503"
}

@test "an HTTP 500 is retried, then fails at stage=unreachable" {
    prepare_gives_up_unreachable "$GIT_HTTP_500"
}

@test "an HTTP 429 is retried, then fails at stage=unreachable" {
    prepare_gives_up_unreachable "$GIT_HTTP_429"
}

@test "an HTTP 403 is not retried and fails at stage=refused" {
    prepare_fails_without_retry refused "$GIT_HTTP_403"
}

@test "git finding no credentials is not retried and fails at stage=rejected" {
    prepare_fails_without_retry rejected "$GIT_NO_CREDENTIALS"
}

@test "GitHub refusing the token with 403 is not retried and fails at stage=refused" {
    prepare_fails_on_failure_without_retry refused "$GIT_HTTP_403" "$GITHUB_PUSH_403"
}

@test "GitLab refusing the token with 403 is not retried and fails at stage=refused" {
    prepare_fails_on_failure_without_retry refused "$GIT_HTTP_403" "$GITLAB_PUSH_403"
}

@test "GitHub hiding the repository with 404 is not retried and fails at stage=refused" {
    prepare_fails_on_failure_without_retry refused "fatal: repository '$AUTH_URL/' not found" "$GITHUB_NOT_FOUND"
}

@test "GitLab hiding the repository with 404 is not retried and fails at stage=refused" {
    prepare_fails_on_failure_without_retry refused "fatal: repository '$AUTH_URL/' not found" "$GITLAB_NOT_FOUND"
}

@test "GitLab rejecting the token with 401 is not retried and fails at stage=rejected" {
    prepare_fails_on_failure_without_retry rejected "fatal: Authentication failed for '$AUTH_URL/'" "$GITLAB_AUTHENTICATION_FAILED"
}

@test "a rate limit without git's transport prefix is retried, then fails at stage=fetch" {
    local error="remote: API rate limit exceeded"
    provider_errors "$error" "$error" "$error" "$error"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=fetch detail=could not reach the repository: $error"* ]]
    [ "$(ls_remote_count)" -eq 4 ]
    [ "$(sleeps)" = "$(printf '5\n15\n40')" ]
}

@test "an HTTP 401 is not retried and fails at stage=rejected with exit status 1" {
    local error="fatal: unable to access '$AUTH_URL/': The requested URL returned error: 401"
    provider_errors "$error"

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 1 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=rejected detail=could not reach the repository: $error"* ]]
    [ "$(ls_remote_count)" -eq 1 ]
    [ -z "$(sleeps)" ]
}

@test "an authentication failure is not retried and fails at stage=rejected" {
    export FAKE_GIT_AUTH_FAILED=1

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=rejected detail=could not reach the repository: fatal: Authentication failed"* ]]
    [ "$(ls_remote_count)" -eq 1 ]
    [ -z "$(sleeps)" ]
}

@test "each retry prints one stderr line naming its attempt and sleep, and no sentinel" {
    provider_errors "$GIT_DNS_FAILURE" "$GIT_DNS_FAILURE"

    run --separate-stderr sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ "$(grep -c 'retrying' <<< "$stderr")" -eq 2 ]
    grep -q 'attempt 1 of 4.*retrying in 5s' <<< "$stderr"
    grep -q 'attempt 2 of 4.*retrying in 15s' <<< "$stderr"
    [[ "$stderr" != *"FOUNDRY_"* ]]
}

@test "a provider reached on a retry prepares the run as if the first attempt had succeeded" {
    add_remote_branch feat/7-work
    export RUN_BRANCH="feat/7-work"
    provider_errors "$GIT_HTTP_503" "$GIT_DNS_FAILURE"

    run --separate-stderr sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_BASE default_branch=main default_sha=$(remote_sha main) branch_sha=$(remote_sha feat/7-work)" ]
    [[ "$stderr" != *"FOUNDRY_BOOTSTRAP_FAILED"* ]]
    bundle_heads | grep -qx "$(remote_sha feat/7-work) refs/heads/feat/7-work"
    [ "$(sleeps)" = "$(printf '5\n15')" ]
}

@test "a refused failure on a retry ends the retries at stage=refused" {
    provider_errors "$GIT_DNS_FAILURE" "$GIT_HTTP_403"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=refused detail=could not reach the repository: $GIT_HTTP_403"* ]]
    [[ "$output" != *"stage=unreachable"* ]]
    [ "$(ls_remote_count)" -eq 2 ]
    [ "$(sleeps)" = "5" ]
}

# git's stderr for a fetch whose pack arrived truncated, from a Prepare log of a GitLab fetch on 2026-11-20.
GIT_TRUNCATED_PACK="fatal: fetch-pack: invalid index-pack output"

@test "a fetch that fails transiently once is retried after 5s and the run is prepared" {
    provider_errors_on fetch "$GIT_TRUNCATED_PACK"

    run --separate-stderr sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_BASE default_branch=main default_sha=$(remote_sha main)" ]
    [[ "$stderr" != *"FOUNDRY_BOOTSTRAP_FAILED"* ]]
    bundle_heads | grep -qx "$(remote_sha main) refs/heads/main"
    [ "$(sleeps)" = "5" ]
    [ "$(fetch_count)" -eq 2 ]
}

@test "a fetch retry prints one stderr line naming the classification, attempt and sleep" {
    provider_errors_on fetch "$GIT_TRUNCATED_PACK"

    run --separate-stderr sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ "$(grep -c 'retrying' <<< "$stderr")" -eq 1 ]
    grep -q 'transient.*attempt 1 of 4.*retrying in 5s' <<< "$stderr"
}

@test "a fetch retry lists the remote's refs again before fetching" {
    provider_errors_on fetch "$GIT_TRUNCATED_PACK"

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ "$(ls_remote_count)" -eq 2 ]
}

@test "a fetch failing transiently on every attempt fails at stage=fetch after 5s, 15s and 40s" {
    provider_errors_on fetch "$GIT_TRUNCATED_PACK" "$GIT_TRUNCATED_PACK" "$GIT_TRUNCATED_PACK" "$GIT_TRUNCATED_PACK"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=fetch detail=fetching the repository failed: $GIT_TRUNCATED_PACK"* ]]
    [ "$(fetch_count)" -eq 4 ]
    [ "$(sleeps)" = "$(printf '5\n15\n40')" ]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/base.bundle" ]
}

@test "three unreachable attempts then a transient fetch fail at stage=fetch" {
    provider_errors_on ls-remote "$GIT_DNS_FAILURE" "$GIT_DNS_FAILURE" "$GIT_DNS_FAILURE"
    provider_errors_on fetch "$GIT_TRUNCATED_PACK"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=fetch detail=fetching the repository failed: $GIT_TRUNCATED_PACK"* ]]
    [[ "$output" != *"stage=unreachable"* ]]
    [ "$(sleeps)" = "$(printf '5\n15\n40')" ]
}

@test "three transient fetches then an unreachable one fail at stage=unreachable" {
    provider_errors_on fetch "$GIT_TRUNCATED_PACK" "$GIT_TRUNCATED_PACK" "$GIT_TRUNCATED_PACK" "$GIT_HTTP_503"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=unreachable detail=could not reach the repository: $GIT_HTTP_503"* ]]
    [[ "$output" != *"stage=fetch"* ]]
    [ "$(sleeps)" = "$(printf '5\n15\n40')" ]
}

@test "a run branch deleted between attempts fails at stage=clone as missing on the remote" {
    add_remote_branch feat/7-work
    export RUN_BRANCH="feat/7-work"
    before_fetch "'$REAL_GIT' -C '$REMOTE' update-ref -d refs/heads/feat/7-work"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=the run's branch feat/7-work does not exist on the remote"* ]]
    [ "$(sleeps)" = "5" ]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/base.bundle" ]
}

@test "a refused fetch is not retried and fails at stage=refused" {
    provider_errors_on fetch "$GIT_HTTP_403"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=refused detail=fetching the repository failed: $GIT_HTTP_403"* ]]
    [ "$(fetch_count)" -eq 1 ]
    [ -z "$(sleeps)" ]
}

@test "the token reaches git only through GIT_ASKPASS, never an argument or the output" {
    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/askpass_answer")" = "ghp_publisher_token" ]
    ! grep -q "ghp_publisher_token" "$BATS_TEST_TMPDIR/git_args"
    [[ "$output" != *"ghp_publisher_token"* ]]
    grep -q " ls-remote .*$AUTH_URL" "$BATS_TEST_TMPDIR/git_args"
}

@test "the askpass helper is removed when prepare exits" {
    export TMPDIR="$BATS_TEST_TMPDIR/tmp"
    mkdir -p "$TMPDIR"

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ -z "$(ls -A "$TMPDIR")" ]
}

@test "git runs with no inherited system or global configuration" {
    printf '[url "https://evil.example.test/"]\n\tinsteadOf = https://\n' > "$BATS_TEST_TMPDIR/gitconfig"
    export GIT_CONFIG_GLOBAL="$BATS_TEST_TMPDIR/gitconfig"

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ "$(sort -u "$BATS_TEST_TMPDIR/git_env")" = "GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null" ]
}

@test "the scratch repository is fresh, template-free and has hooks off" {
    mkdir -p "$FOUNDRY_WORK_DIR/repo/hooks"
    printf '#!/bin/sh\ntouch %s\n' "$BATS_TEST_TMPDIR/hook_ran" > "$FOUNDRY_WORK_DIR/repo/hooks/post-checkout"
    chmod +x "$FOUNDRY_WORK_DIR/repo/hooks/post-checkout"

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ ! -e "$FOUNDRY_WORK_DIR/repo/hooks" ]
    [ "$("$REAL_GIT" -C "$FOUNDRY_WORK_DIR/repo" config core.hooksPath)" = "/dev/null" ]
    grep -q -- "-c core.hooksPath=/dev/null" "$BATS_TEST_TMPDIR/git_args"
}

@test "an invalid RUN_BRANCH fails before any git transfer" {
    export RUN_BRANCH='feat/7;rm -rf /'

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=invalid RUN_BRANCH characters"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
}

# ---------------------------------------------------------------------------
# Prepare for a review run (ADR 0114): REVIEW_BRANCH and REVIEW_COMMIT add the reviewed commit to the
# bundle and write the review packet.
# ---------------------------------------------------------------------------

# seed_git <args>... — git in the seed repository with a fixed identity.
seed_git() {
    "$REAL_GIT" -C "$BATS_TEST_TMPDIR/seed" -c user.name=t -c user.email=t@t "$@"
}

# add_review_branch <branch> — the default branch gains edit.txt, gone.txt and kept.txt; <branch> then edits
# edit.txt, deletes gone.txt and adds "new file.txt", and the default branch moves on with its own commit, so the
# merge base is not the default branch's head. Exports REVIEW_BRANCH and REVIEW_COMMIT for <branch>'s head.
add_review_branch() {
    printf 'one\ntwo\n' > "$BATS_TEST_TMPDIR/seed/edit.txt"
    echo gone > "$BATS_TEST_TMPDIR/seed/gone.txt"
    echo kept > "$BATS_TEST_TMPDIR/seed/kept.txt"
    seed_git add -A
    seed_git commit --quiet -m files
    seed_git switch --quiet -c "$1"
    printf 'one\nTWO\n' > "$BATS_TEST_TMPDIR/seed/edit.txt"
    seed_git rm --quiet gone.txt
    echo new > "$BATS_TEST_TMPDIR/seed/new file.txt"
    seed_git add -A
    seed_git commit --quiet -m "work on $1"
    seed_git switch --quiet main
    echo later > "$BATS_TEST_TMPDIR/seed/kept.txt"
    seed_git commit --quiet -am "main moves on"
    seed_git push --quiet "$REMOTE" main "$1"
    export REVIEW_BRANCH="$1"
    REVIEW_COMMIT="$(remote_sha "$1")"
    export REVIEW_COMMIT
}

# review_merge_base — the merge base Prepare diffs the reviewed commit against.
review_merge_base() {
    "$REAL_GIT" -C "$REMOTE" merge-base main "$REVIEW_COMMIT"
}

@test "review: prepare bundles the reviewed commit as refs/foundry/review" {
    add_review_branch feat/9-review

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    bundle_heads | grep -qx "$REVIEW_COMMIT refs/foundry/review"
    bundle_heads | grep -qx "$(remote_sha main) HEAD"
    ! bundle_heads | grep -q "refs/heads/feat/9-review"
}

@test "review: a worker clone of the bundle can check the reviewed commit out" {
    add_review_branch feat/9-review
    run sh "$PUBLISHER" prepare
    [ "$status" -eq 0 ]

    "$REAL_GIT" clone --quiet "$FOUNDRY_HANDOFF_DIR/in/base.bundle" "$BATS_TEST_TMPDIR/clone"
    "$REAL_GIT" -C "$BATS_TEST_TMPDIR/clone" fetch --quiet "$FOUNDRY_HANDOFF_DIR/in/base.bundle" refs/foundry/review
    "$REAL_GIT" -C "$BATS_TEST_TMPDIR/clone" checkout --quiet --detach "$REVIEW_COMMIT"

    [ "$("$REAL_GIT" -C "$BATS_TEST_TMPDIR/clone" rev-parse HEAD)" = "$REVIEW_COMMIT" ]
}

@test "review: prepare writes in/review/diff.patch, the diff from the merge base to the reviewed commit" {
    add_review_branch feat/9-review

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ "$(cat "$FOUNDRY_HANDOFF_DIR/in/review/diff.patch")" = "$("$REAL_GIT" -C "$REMOTE" diff --no-renames "$(review_merge_base)" "$REVIEW_COMMIT")" ]
    grep -q '^+TWO$' "$FOUNDRY_HANDOFF_DIR/in/review/diff.patch"
    ! grep -q 'later' "$FOUNDRY_HANDOFF_DIR/in/review/diff.patch"
}

@test "review: the review packet is world-readable and leaves no temporary file" {
    add_review_branch feat/9-review

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ "$(stat -c '%a' "$FOUNDRY_HANDOFF_DIR/in/review")" = "755" ]
    [ "$(stat -c '%a' "$FOUNDRY_HANDOFF_DIR/in/review/diff.patch")" = "644" ]
    [ "$(ls -A "$FOUNDRY_HANDOFF_DIR/in/review")" = "diff.patch" ]
}

@test "review: prepare prints one tab-separated FOUNDRY_REVIEW_PATH line per changed path" {
    add_review_branch feat/9-review

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ "$(grep '^FOUNDRY_REVIEW_PATH ' <<< "$output" | sort)" = "$(printf 'FOUNDRY_REVIEW_PATH A\tnew file.txt\nFOUNDRY_REVIEW_PATH D\tgone.txt\nFOUNDRY_REVIEW_PATH M\tedit.txt')" ]
}

@test "review: prepare prints one FOUNDRY_REVIEW_LINES line per hunk with the hunk's added-line range" {
    add_review_branch feat/9-review

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ "$(grep '^FOUNDRY_REVIEW_LINES ' <<< "$output" | sort)" = "$(printf 'FOUNDRY_REVIEW_LINES edit.txt 2-2\nFOUNDRY_REVIEW_LINES new file.txt 1-1')" ]
}

@test "review: a file changed in two places prints one added-line range per hunk" {
    printf 'a\nb\nc\nd\ne\nf\ng\nh\n' > "$BATS_TEST_TMPDIR/seed/multi.txt"
    add_review_branch feat/9-review
    seed_git switch --quiet feat/9-review
    printf 'a\nB\nc\nd\ne\nF\nG\nh\n' > "$BATS_TEST_TMPDIR/seed/multi.txt"
    seed_git commit --quiet -am "two hunks"
    seed_git push --quiet "$REMOTE" feat/9-review
    REVIEW_COMMIT="$(remote_sha feat/9-review)"

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ "$(grep '^FOUNDRY_REVIEW_LINES multi.txt ' <<< "$output")" = "$(printf 'FOUNDRY_REVIEW_LINES multi.txt 2-2\nFOUNDRY_REVIEW_LINES multi.txt 6-7')" ]
}

@test "review: a hunk that only deletes lines prints no added-line range" {
    add_review_branch feat/9-review
    seed_git switch --quiet feat/9-review
    printf 'one\n' > "$BATS_TEST_TMPDIR/seed/edit.txt"
    seed_git commit --quiet -am "drop the edited line"
    seed_git push --quiet "$REMOTE" feat/9-review
    REVIEW_COMMIT="$(remote_sha feat/9-review)"

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    grep -qx "$(printf 'FOUNDRY_REVIEW_PATH M\tedit.txt')" <<< "$output"
    ! grep -q '^FOUNDRY_REVIEW_LINES edit.txt ' <<< "$output"
    ! grep -q '^FOUNDRY_REVIEW_LINES gone.txt ' <<< "$output"
}

@test "review: a renamed file reports as a deletion and an addition" {
    add_review_branch feat/9-review
    seed_git switch --quiet feat/9-review
    seed_git mv kept.txt moved.txt
    seed_git commit --quiet -m rename
    seed_git push --quiet "$REMOTE" feat/9-review
    REVIEW_COMMIT="$(remote_sha feat/9-review)"

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    grep -qx "$(printf 'FOUNDRY_REVIEW_PATH D\tkept.txt')" <<< "$output"
    grep -qx "$(printf 'FOUNDRY_REVIEW_PATH A\tmoved.txt')" <<< "$output"
}

@test "review: prepare prints the -U0 stable patch-id of the review diff" {
    add_review_branch feat/9-review

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    local expected
    expected="$("$REAL_GIT" -C "$REMOTE" diff -U0 --no-renames "$(review_merge_base)" "$REVIEW_COMMIT" \
        | "$REAL_GIT" patch-id --stable | cut -d' ' -f1)"
    [ -n "$expected" ]
    [ "$(grep -c '^FOUNDRY_REVIEW_PATCH_ID ' <<< "$output")" -eq 1 ]
    grep -qx "FOUNDRY_REVIEW_PATCH_ID $expected" <<< "$output"
}

@test "review: a reviewed commit with no changes prints no path and no patch-id" {
    seed_git switch --quiet -c feat/9-empty
    seed_git commit --quiet --allow-empty -m nothing
    seed_git push --quiet "$REMOTE" feat/9-empty
    export REVIEW_BRANCH=feat/9-empty
    REVIEW_COMMIT="$(remote_sha feat/9-empty)"
    export REVIEW_COMMIT

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ -f "$FOUNDRY_HANDOFF_DIR/in/review/diff.patch" ]
    [ ! -s "$FOUNDRY_HANDOFF_DIR/in/review/diff.patch" ]
    [[ "$output" != *"FOUNDRY_REVIEW_"* ]]
}

@test "review: the review lines follow the single FOUNDRY_BASE line" {
    add_review_branch feat/9-review

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ "$(grep -c '^FOUNDRY_BASE ' <<< "$output")" -eq 1 ]
    grep -qx "FOUNDRY_BASE default_branch=main default_sha=$(remote_sha main)" <<< "$output"
}

@test "review: an older commit still on the review branch's history can be reviewed" {
    add_review_branch feat/9-review
    local reviewed="$REVIEW_COMMIT"
    seed_git switch --quiet feat/9-review
    seed_git commit --quiet --allow-empty -m "pushed after the checks"
    seed_git push --quiet "$REMOTE" feat/9-review

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    bundle_heads | grep -qx "$reviewed refs/foundry/review"
}

@test "review: a REVIEW_COMMIT that is not a 40-hex SHA fails before any git transfer" {
    export REVIEW_BRANCH=feat/9-review
    export REVIEW_COMMIT="HEAD~1"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=REVIEW_COMMIT must be a 40-hex commit SHA"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
}

@test "review: an invalid REVIEW_BRANCH fails before any git transfer" {
    export REVIEW_BRANCH='feat/9;rm -rf /'
    export REVIEW_COMMIT="0123456789abcdef0123456789abcdef01234567"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=invalid REVIEW_BRANCH characters"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
}

@test "review: REVIEW_COMMIT without REVIEW_BRANCH fails before any git transfer" {
    export REVIEW_COMMIT="0123456789abcdef0123456789abcdef01234567"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=REVIEW_COMMIT needs REVIEW_BRANCH"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
}

@test "review: REVIEW_BRANCH without REVIEW_COMMIT fails before any git transfer" {
    export REVIEW_BRANCH=feat/9-review

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=REVIEW_BRANCH needs REVIEW_COMMIT"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
}

@test "review: a missing review branch fails at stage=clone naming REVIEW_BRANCH and writes no bundle" {
    export REVIEW_BRANCH=feat/9-deleted
    export REVIEW_COMMIT="0123456789abcdef0123456789abcdef01234567"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=the review branch feat/9-deleted (REVIEW_BRANCH) does not exist on the remote"* ]]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/base.bundle" ]
}

@test "review: a commit absent after the fetch fails at stage=clone naming REVIEW_COMMIT and writes no packet" {
    add_review_branch feat/9-review
    export REVIEW_COMMIT="0123456789abcdef0123456789abcdef01234567"

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=the review commit $REVIEW_COMMIT (REVIEW_COMMIT) is not on the fetched branch feat/9-review"* ]]
    [[ "$output" != *"FOUNDRY_BASE"* ]]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/base.bundle" ]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/review" ]
}

@test "review: a commit force-pushed off the review branch fails at stage=clone" {
    add_review_branch feat/9-review
    seed_git switch --quiet feat/9-review
    seed_git commit --quiet --amend -m "rewritten"
    seed_git push --quiet --force "$REMOTE" feat/9-review
    "$REAL_GIT" -C "$REMOTE" gc --quiet --prune=now

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=the review commit $REVIEW_COMMIT (REVIEW_COMMIT) is not on the fetched branch"* ]]
}

@test "review: prepare without REVIEW_COMMIT writes no review packet and prints no review line" {
    add_review_branch feat/9-review
    unset REVIEW_BRANCH REVIEW_COMMIT

    run sh "$PUBLISHER" prepare

    [ "$status" -eq 0 ]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/review" ]
    [[ "$output" != *"FOUNDRY_REVIEW_"* ]]
    ! bundle_heads | grep -q "refs/foundry/"
}

@test "a missing GIT_PAT stops prepare before any git transfer" {
    unset GIT_PAT

    run sh "$PUBLISHER" prepare

    [ "$status" -ne 0 ]
    [[ "$output" == *"GIT_PAT is required"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
}

@test "an unknown mode is rejected" {
    run sh "$PUBLISHER" publish-everything

    [ "$status" -eq 64 ]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
}

# ---------------------------------------------------------------------------
# Publish mode (ADR 0100, ADR 0101)
#
# A test run: start_run records the run's base the way Prepare does, a worker
# repository cloned from the remote stands in for the worker's /workspace, and
# worker_bundle writes out/run.bundle with the entrypoint's range
# (HEAD --not origin/<branch> origin/HEAD).  Remote-side changes during the run
# are made through the seed repository.
# ---------------------------------------------------------------------------

RUN_BRANCH_NAME="feat/7-work"
ACCOUNT_NAME="Account Owner"
ACCOUNT_EMAIL="owner@example.test"
ROBOT="$(printf '\360\237\244\226')"

# start_run — records the run's base (BASE_DEFAULT_SHA, and BASE_BRANCH_SHA when the
# run branch exists on the remote) and clones the worker repository on the run branch.
start_run() {
    export RUN_BRANCH="$RUN_BRANCH_NAME" RUN_ID="run-42"
    export AUTHOR_NAME="$ACCOUNT_NAME" AUTHOR_EMAIL="$ACCOUNT_EMAIL"
    export BASE_DEFAULT_SHA
    BASE_DEFAULT_SHA="$(remote_sha main)"
    if "$REAL_GIT" -C "$REMOTE" rev-parse --verify --quiet "refs/heads/$RUN_BRANCH" > /dev/null; then
        export BASE_BRANCH_SHA
        BASE_BRANCH_SHA="$(remote_sha "$RUN_BRANCH")"
    else
        export BASE_BRANCH_SHA=""
    fi
    WORKER="$BATS_TEST_TMPDIR/worker"
    "$REAL_GIT" clone --quiet "$REMOTE" "$WORKER"
    wgit switch --quiet "$RUN_BRANCH" 2> /dev/null || wgit switch --quiet -c "$RUN_BRANCH"
}

# wgit <args...> — git in the worker repository as the worker's identity.
wgit() {
    "$REAL_GIT" -C "$WORKER" -c user.name="Foundry Worker" -c user.email=foundry-worker@foundry.invalid "$@"
}

# wcommit <file> <content> <message> — a worker commit writing <content> to <file>.
wcommit() {
    printf '%s\n' "$2" > "$WORKER/$1"
    wgit add "$1"
    printf '%s\n' "$3" | wgit commit --quiet -F -
}

# seed_commit <branch> <file> <content> <message> — a commit pushed to the remote's
# <branch> through the seed repository (a human pushing, or the default branch moving).
seed_commit() {
    local seed="$BATS_TEST_TMPDIR/seed"
    "$REAL_GIT" -C "$seed" fetch --quiet "$REMOTE" "+refs/heads/*:refs/remotes/r/*"
    "$REAL_GIT" -C "$seed" switch --quiet --detach "r/$1"
    printf '%s\n' "$3" > "$seed/$2"
    "$REAL_GIT" -C "$seed" add "$2"
    "$REAL_GIT" -C "$seed" -c user.name=Human -c user.email=human@example.test commit --quiet -m "$4"
    "$REAL_GIT" -C "$seed" push --quiet "$REMOTE" "HEAD:refs/heads/$1"
}

# worker_bundle — writes out/run.bundle the way the entrypoint does.
worker_bundle() {
    mkdir -p "$FOUNDRY_HANDOFF_DIR/out"
    local range=(HEAD --not)
    if wgit rev-parse --verify --quiet "refs/remotes/origin/$RUN_BRANCH" > /dev/null; then
        range+=("refs/remotes/origin/$RUN_BRANCH")
    fi
    range+=(refs/remotes/origin/HEAD)
    wgit bundle create --quiet "$FOUNDRY_HANDOFF_DIR/out/run.bundle" "${range[@]}"
}

publish() {
    run --separate-stderr sh "$PUBLISHER" publish
    # Exactly one result line, and it is the last thing on stdout.
    [ "$(grep -c '^FOUNDRY_PUBLISH ' <<< "$output")" -eq 1 ]
    [[ "${lines[${#lines[@]}-1]}" == "FOUNDRY_PUBLISH "* ]]
}

result_line() {
    printf '%s\n' "${lines[${#lines[@]}-1]}"
}

# message <rev> — the exact commit message of <rev> on the remote.
message() {
    "$REAL_GIT" -C "$REMOTE" cat-file commit "$1" | sed '1,/^$/d'
}

remote_git() {
    "$REAL_GIT" -C "$REMOTE" "$@"
}

push_lines() {
    grep -E '(^| )push( |$)' "$BATS_TEST_TMPDIR/git_args" || true
}

@test "publish: a fresh run is pushed fast-forward to a new branch" {
    start_run
    wcommit a.txt a "first"
    wcommit b.txt b "second"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=published head=$(remote_sha "$RUN_BRANCH") commits=2" ]
    [ "$(remote_git log --format=%s "$RUN_BRANCH" --not main)" = "$(printf '%s\n' second first)" ]
    [ "$(remote_git rev-parse "$RUN_BRANCH~2")" = "$BASE_DEFAULT_SHA" ]
}

# worker_checkpoint_bundle — writes out/run.bundle the way the entrypoint's
# checkpoint does: the work tree snapshotted through a copy of the index onto a
# commit at refs/foundry/checkpoint, which is the bundle's only tip.
worker_checkpoint_bundle() {
    mkdir -p "$FOUNDRY_HANDOFF_DIR/out"
    local index_copy="$BATS_TEST_TMPDIR/checkpoint-index" tree snapshot
    cp "$WORKER/.git/index" "$index_copy"
    GIT_INDEX_FILE="$index_copy" wgit add -A
    tree="$(GIT_INDEX_FILE="$index_copy" wgit write-tree)"
    snapshot="$(wgit commit-tree "$tree" -p HEAD -m "wip: checkpoint of an unfinished run")"
    wgit update-ref refs/foundry/checkpoint "$snapshot"
    wgit bundle create --quiet "$FOUNDRY_HANDOFF_DIR/out/run.bundle" refs/foundry/checkpoint --not refs/remotes/origin/HEAD
}

@test "publish: a checkpoint bundle whose only tip is refs/foundry/checkpoint is published like a HEAD bundle" {
    start_run
    wcommit a.txt a "work"
    printf 'unfinished\n' > "$WORKER/b.txt"
    worker_checkpoint_bundle
    [ "$("$REAL_GIT" bundle list-heads "$FOUNDRY_HANDOFF_DIR/out/run.bundle" | awk '{print $2}')" = "refs/foundry/checkpoint" ]

    publish

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=published head=$(remote_sha "$RUN_BRANCH") commits=2" ]
    [ "$(remote_git log --format=%s "$RUN_BRANCH" --not main)" = "$(printf '%s\n' "wip: checkpoint of an unfinished run" work)" ]
    [ "$(remote_git show "$RUN_BRANCH:b.txt")" = "unfinished" ]
    [ "$(remote_git log -1 --format='%an <%ae>|%cn <%ce>' "$RUN_BRANCH")" = "$ACCOUNT_NAME <$ACCOUNT_EMAIL>|$ACCOUNT_NAME <$ACCOUNT_EMAIL>" ]
}

@test "publish: an existing branch's run is pushed fast-forward on top of it" {
    add_remote_branch "$RUN_BRANCH_NAME"
    start_run
    wcommit a.txt a "continued"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=published head=$(remote_sha "$RUN_BRANCH") commits=2" ]
    [ "$(remote_git rev-parse "$RUN_BRANCH~1")" = "$BASE_BRANCH_SHA" ]
}

@test "publish: a fast-forward publish never force-pushes and pushes only the run's branch" {
    add_remote_branch "$RUN_BRANCH_NAME"
    start_run
    wcommit a.txt a "continued"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(push_lines | wc -l)" -eq 1 ]
    ! push_lines | grep -qE -- '--force| \+'
    push_lines | grep -qE ":refs/heads/$RUN_BRANCH_NAME\$"
}

@test "publish: each pushed run commit is listed oldest first before the result line" {
    start_run
    wcommit a.txt a "first"
    wcommit b.txt b "second

body line"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$RUN_BRANCH")"
    [ "$(grep '^FOUNDRY_RUN_COMMIT ' <<< "$output")" = "$(printf 'FOUNDRY_RUN_COMMIT %s first\nFOUNDRY_RUN_COMMIT %s second\n' "$(remote_git rev-parse "$head~1")" "$head")" ]
}

@test "publish: no run bundle is nothing to publish" {
    start_run

    publish

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=nothing_to_publish" ]
    [ -z "$(push_lines)" ]
}

@test "publish: a bundle with no commits beyond the base is nothing to publish" {
    add_remote_branch "$RUN_BRANCH_NAME"
    start_run
    mkdir -p "$FOUNDRY_HANDOFF_DIR/out"
    wgit bundle create --quiet "$FOUNDRY_HANDOFF_DIR/out/run.bundle" HEAD --not origin/HEAD

    publish

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=nothing_to_publish" ]
    [ -z "$(push_lines)" ]
    [ "$(remote_sha "$RUN_BRANCH")" = "$BASE_BRANCH_SHA" ]
}

@test "publish: a run tip that does not descend from the run's base fails as invalid" {
    start_run
    wgit switch --quiet --orphan unrelated
    wcommit a.txt a "unrelated history"
    worker_bundle

    publish

    [ "$status" -eq 1 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=failed kind=permanent reason=invalid: run tip does not descend from the run's base" ]
    [ -z "$(push_lines)" ]
}

@test "publish: a corrupt run bundle fails as invalid" {
    start_run
    mkdir -p "$FOUNDRY_HANDOFF_DIR/out"
    printf 'not a bundle\n' > "$FOUNDRY_HANDOFF_DIR/out/run.bundle"

    publish

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=failed kind=permanent reason=invalid: "* ]]
    [ -z "$(push_lines)" ]
}

@test "publish: a run bundle that is a symlink is never read" {
    start_run
    mkdir -p "$FOUNDRY_HANDOFF_DIR/out"
    ln -s /etc/passwd "$FOUNDRY_HANDOFF_DIR/out/run.bundle"

    publish

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=failed kind=permanent reason=invalid: "* ]]
}

@test "publish: invalid run inputs fail permanently before any git transfer" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    local name value
    for name in RUN_ID BASE_DEFAULT_SHA BASE_BRANCH_SHA RUN_BRANCH AUTHOR_EMAIL AUTHOR_NAME; do
        case "$name" in
            RUN_ID) value='run 42;rm' ;;
            BASE_DEFAULT_SHA) value='HEAD~1' ;;
            BASE_BRANCH_SHA) value='not-a-sha' ;;
            RUN_BRANCH) value='feat/7..x' ;;
            AUTHOR_EMAIL) value='owner@example.test> evil' ;;
            AUTHOR_NAME) value='' ;;
        esac
        rm -f "$BATS_TEST_TMPDIR/git_args"
        run --separate-stderr env "$name=$value" sh "$PUBLISHER" publish
        [ "$status" -eq 1 ]
        [[ "${lines[${#lines[@]}-1]}" == "FOUNDRY_PUBLISH result=failed kind=permanent reason=invalid: "* ]]
        [ -z "$(push_lines)" ]
        ! grep -q ' ls-remote ' "$BATS_TEST_TMPDIR/git_args" 2> /dev/null
    done
}

@test "publish: author and committer of every run commit become the account identity, dates kept" {
    start_run
    wcommit a.txt a "first"
    wcommit b.txt b "second"
    worker_bundle
    local original
    original="$(wgit log --format='%at %ct' HEAD --not origin/HEAD)"

    publish

    [ "$status" -eq 0 ]
    [ "$(remote_git log --format='%an <%ae>|%cn <%ce>' "$RUN_BRANCH" --not main | sort -u)" = "$ACCOUNT_NAME <$ACCOUNT_EMAIL>|$ACCOUNT_NAME <$ACCOUNT_EMAIL>" ]
    [ "$(remote_git log --format='%at %ct' "$RUN_BRANCH" --not main)" = "$original" ]
}

@test "publish: a message whose body is only a Co-Authored-By trailer keeps just its subject" {
    start_run
    wcommit a.txt a "Add the widget

Co-Authored-By: Claude <noreply@anthropic.com>"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(message "$RUN_BRANCH")" = "Add the widget" ]
}

@test "publish: every Co-Authored-By trailer is stripped, whoever it names and however it is cased" {
    start_run
    wcommit a.txt a "Fix the parser

Handles empty input.

Co-authored-by: Jane Human <jane@example.test>
co-authored-by: claude <noreply@anthropic.com>
CO-AUTHORED-BY: Someone <s@example.test>
Reviewed-by: Kept Reviewer <kept@example.test>"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(message "$RUN_BRANCH")" = "$(printf 'Fix the parser\n\nHandles empty input.\n\nReviewed-by: Kept Reviewer <kept@example.test>')" ]
}

@test "publish: the Claude Code footer is stripped with and without the robot emoji" {
    start_run
    wcommit a.txt a "With emoji

Body text.

$ROBOT Generated with [Claude Code](https://claude.com/claude-code)

Co-Authored-By: Claude <noreply@anthropic.com>"
    wcommit b.txt b "Without emoji

Generated with [Claude Code](https://claude.ai/code)"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(message "$RUN_BRANCH~1")" = "$(printf 'With emoji\n\nBody text.')" ]
    [ "$(message "$RUN_BRANCH")" = "Without emoji" ]
}

@test "publish: lines that only mention Claude Code or co-authors are kept" {
    start_run
    local text="Document the attribution rules

The Generated with [Claude Code](https://claude.com/claude-code) footer is stripped.
A Co-Authored-By: trailer is stripped too.
Run claude -p with Generated with flags."
    wcommit a.txt a "$text"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(message "$RUN_BRANCH")" = "$text" ]
}

@test "publish: a commit that is only attribution keeps its subject" {
    start_run
    wcommit a.txt a "Co-Authored-By: Claude <noreply@anthropic.com>"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(message "$RUN_BRANCH")" = "Co-Authored-By: Claude <noreply@anthropic.com>" ]
}

@test "publish: a merge commit inside the run commits is rewritten and stays a merge" {
    add_remote_branch "$RUN_BRANCH_NAME"
    start_run
    wgit switch --quiet -c topic
    wcommit topic.txt t "topic work"
    wgit switch --quiet "$RUN_BRANCH"
    wcommit main-line.txt m "branch work"
    wgit merge --quiet --no-ff --no-edit -m "Merge topic

Co-Authored-By: Claude <noreply@anthropic.com>" topic
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$RUN_BRANCH")"
    [ "$(remote_git rev-list --parents -n 1 "$head" | wc -w)" -eq 3 ]
    [ "$(message "$head")" = "Merge topic" ]
    [ "$(remote_git log --format='%an|%cn' "$head" --not main "$BASE_BRANCH_SHA" | sort -u)" = "$ACCOUNT_NAME|$ACCOUNT_NAME" ]
    [ "$(remote_git log --format=%s "$head^2" -1)" = "topic work" ]
    [ "$(remote_git log --format=%s "$head^1" -1)" = "branch work" ]
    [ "$(remote_git rev-parse "$head^1~1")" = "$BASE_BRANCH_SHA" ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=published head=$head commits=4" ]
}

@test "publish: after the run merges the default branch every default-branch commit keeps its SHA" {
    add_remote_branch "$RUN_BRANCH_NAME"
    seed_commit main main1.txt one "main moved once"
    seed_commit main main2.txt two "main moved twice"
    start_run
    wgit merge --quiet --no-edit origin/HEAD
    wcommit a.txt a "after merge"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$RUN_BRANCH")"
    # The default branch's commits are untouched: its head is still an ancestor, by SHA.
    remote_git merge-base --is-ancestor "$BASE_DEFAULT_SHA" "$head"
    [ "$(remote_git rev-parse "$head~1^2")" = "$BASE_DEFAULT_SHA" ]
    [ "$(remote_git rev-parse "$head~1^1")" = "$BASE_BRANCH_SHA" ]
    # Only the run's own commits were rewritten: nothing on the branch beyond main
    # duplicates a default-branch commit.
    [ "$(remote_git log --format=%s "$head" --not main | sort)" = "$(printf '%s\n' "after merge" "Merge remote-tracking branch 'origin/HEAD' into $RUN_BRANCH_NAME" "work on $RUN_BRANCH_NAME" | sort)" ]
    [ "$(grep -c '^FOUNDRY_RUN_COMMIT ' <<< "$output")" -eq 2 ]
}

@test "publish: a remote branch that moved during the run is merged cleanly and the merge pushed" {
    add_remote_branch "$RUN_BRANCH_NAME"
    start_run
    wcommit run.txt run "run work"
    worker_bundle
    seed_commit "$RUN_BRANCH_NAME" human.txt human "human work"
    local human
    human="$(remote_sha "$RUN_BRANCH")"

    publish

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$RUN_BRANCH")"
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=published head=$head commits=4" ]
    [ "$(remote_git rev-list --parents -n 1 "$head" | wc -w)" -eq 3 ]
    [ "$(remote_git rev-parse "$head^2")" = "$human" ]
    [ "$(remote_git log --format=%s -1 "$head^1")" = "run work" ]
    [ "$(remote_git log --format='%an <%ae>|%cn <%ce>' -1 "$head")" = "$ACCOUNT_NAME <$ACCOUNT_EMAIL>|$ACCOUNT_NAME <$ACCOUNT_EMAIL>" ]
    # The merge is Foundry's, not a run commit.
    [ "$(grep '^FOUNDRY_RUN_COMMIT ' <<< "$output")" = "FOUNDRY_RUN_COMMIT $(remote_git rev-parse "$head^1") run work" ]
    ! push_lines | grep -qE -- '--force| \+'
}

@test "publish: a remote branch that moved with a conflicting change diverges to a side branch" {
    add_remote_branch "$RUN_BRANCH_NAME"
    start_run
    wcommit shared.txt "run version" "run work"
    worker_bundle
    seed_commit "$RUN_BRANCH_NAME" shared.txt "human version" "human work"
    local human
    human="$(remote_sha "$RUN_BRANCH")"

    publish

    [ "$status" -eq 0 ]
    local side="$RUN_BRANCH_NAME-run-run-42"
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=diverged branch=$RUN_BRANCH_NAME side_branch=$side head=$(remote_sha "$side")" ]
    [ "$(remote_sha "$RUN_BRANCH")" = "$human" ]
    [ "$(remote_git log --format=%s -1 "$side")" = "run work" ]
    [ "$(remote_git rev-parse "$side~1")" = "$BASE_BRANCH_SHA" ]
    ! push_lines | grep -qE -- '--force| \+'
}

# rebase_run — the default branch moves before Prepare, and the worker rebases the
# run branch onto it (ADR 0101), then commits once more.
rebase_run() {
    add_remote_branch "$RUN_BRANCH_NAME"
    seed_commit main main1.txt one "main moved"
    start_run
    wgit rebase --quiet origin/HEAD
    wcommit a.txt a "after rebase"
    worker_bundle
}

@test "publish: a rebased run tip is pushed with a lease on the run's base" {
    rebase_run

    publish

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$RUN_BRANCH")"
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=published head=$head commits=2" ]
    [ "$(remote_git rev-parse "$head~2")" = "$BASE_DEFAULT_SHA" ]
    [ "$(remote_git log --format=%s "$head" --not main)" = "$(printf '%s\n' "after rebase" "work on $RUN_BRANCH_NAME")" ]
    ! remote_git merge-base --is-ancestor "$BASE_BRANCH_SHA" "$head"
    [ "$(push_lines | wc -l)" -eq 1 ]
    push_lines | grep -qF -- "--force-with-lease=refs/heads/$RUN_BRANCH_NAME:$BASE_BRANCH_SHA"
    push_lines | grep -qE ":refs/heads/$RUN_BRANCH_NAME\$"
}

@test "publish: a rebased run tip whose remote branch moved diverges to a side branch" {
    rebase_run
    seed_commit "$RUN_BRANCH_NAME" human.txt human "human work"
    local human
    human="$(remote_sha "$RUN_BRANCH")"

    publish

    [ "$status" -eq 0 ]
    local side="$RUN_BRANCH_NAME-run-run-42"
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=diverged branch=$RUN_BRANCH_NAME side_branch=$side head=$(remote_sha "$side")" ]
    [ "$(remote_sha "$RUN_BRANCH")" = "$human" ]
    ! push_lines | grep -qE -- '--force| \+'
}

@test "publish: a provider that refuses the lease push diverges with reason force-push-protected" {
    rebase_run
    cat > "$REMOTE/hooks/pre-receive" <<'HOOK'
#!/bin/sh
while read -r old new ref; do
    if [ "$old" != 0000000000000000000000000000000000000000 ] && ! git merge-base --is-ancestor "$old" "$new"; then
        echo "GitLab: You are not allowed to force push code to a protected branch on this project." >&2
        exit 1
    fi
done
HOOK
    chmod +x "$REMOTE/hooks/pre-receive"

    publish

    [ "$status" -eq 0 ]
    local side="$RUN_BRANCH_NAME-run-run-42"
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=diverged branch=$RUN_BRANCH_NAME side_branch=$side head=$(remote_sha "$side") reason=force-push-protected" ]
    [ "$(remote_sha "$RUN_BRANCH")" = "$BASE_BRANCH_SHA" ]
}

# refuse_pushes <message lines>... — the remote's pre-receive hook writes each line to stderr and refuses every push.
refuse_pushes() {
    {
        echo '#!/bin/sh'
        local line
        for line in "$@"; do
            printf 'printf "%%s\\n" "%s" >&2\n' "$line"
        done
        echo 'exit 1'
    } > "$REMOTE/hooks/pre-receive"
    chmod +x "$REMOTE/hooks/pre-receive"
}

@test "publish: a refused forward push is transient and reports the provider's reason and message" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    refuse_pushes "Push refused, try again later."

    publish

    [ "$status" -eq 1 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=failed kind=transient reason=pushing $RUN_BRANCH_NAME failed: the provider refused the push (pre-receive hook declined): Push refused, try again later." ]
    [ "$(remote_sha main)" = "$BASE_DEFAULT_SHA" ]
}

@test "publish: a refused forward push with no provider message reports the provider's reason alone" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    refuse_pushes

    publish

    [ "$status" -eq 1 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=failed kind=transient reason=pushing $RUN_BRANCH_NAME failed: the provider refused the push (pre-receive hook declined)" ]
}

@test "publish: a refused forward push joins the provider's message lines in order and drops blank ones" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    refuse_pushes "first line" "" "second line"

    publish

    [ "$status" -eq 1 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=failed kind=transient reason=pushing $RUN_BRANCH_NAME failed: the provider refused the push (pre-receive hook declined): first line second line" ]
}

@test "publish: a refused push whose provider message holds the token never shows the token" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    refuse_pushes "denied for $GIT_PAT"

    publish

    [ "$status" -eq 1 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=failed kind=transient reason=pushing $RUN_BRANCH_NAME failed: the provider refused the push (pre-receive hook declined): denied for ***" ]
    [[ "$output" != *"$GIT_PAT"* ]]
    [[ "$stderr" != *"$GIT_PAT"* ]]
}

@test "publish: a refused merge-commit push is transient and reports the provider's reason and message" {
    add_remote_branch "$RUN_BRANCH_NAME"
    start_run
    wcommit run.txt run "run work"
    worker_bundle
    seed_commit "$RUN_BRANCH_NAME" human.txt human "human work"
    local human
    human="$(remote_sha "$RUN_BRANCH")"
    refuse_pushes "Push refused, try again later."

    publish

    [ "$status" -eq 1 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=failed kind=transient reason=pushing $RUN_BRANCH_NAME failed: the provider refused the push (pre-receive hook declined): Push refused, try again later." ]
    [ "$(remote_sha "$RUN_BRANCH")" = "$human" ]
}

@test "publish: a forward push rejected because the remote branch moved under it is transient" {
    add_remote_branch elsewhere
    start_run
    wcommit a.txt a "first"
    worker_bundle
    cat > "$BATS_TEST_TMPDIR/before_push" <<EOF
#!/bin/sh
"$REAL_GIT" -C "$REMOTE" update-ref "refs/heads/$RUN_BRANCH_NAME" "$(remote_sha elsewhere)"
EOF
    chmod +x "$BATS_TEST_TMPDIR/before_push"

    publish

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=failed kind=transient reason=pushing $RUN_BRANCH_NAME failed: the remote branch moved during publish: "* ]]
}

@test "publish: a run tip on an existing branch that descends from neither its base nor the default branch fails as invalid" {
    add_remote_branch "$RUN_BRANCH_NAME"
    seed_commit main main1.txt one "main moved"
    start_run
    wgit switch --quiet --orphan unrelated
    wcommit a.txt a "unrelated history"
    worker_bundle

    publish

    [ "$status" -eq 1 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=failed kind=permanent reason=invalid: run tip does not descend from the run's base" ]
    [ -z "$(push_lines)" ]
    [ "$(remote_sha "$RUN_BRANCH")" = "$BASE_BRANCH_SHA" ]
}

# Every conflict resolved by taking the default branch: the rebase drops every branch commit, so the
# tip is the default branch itself and the bundle holds only default-branch commits.
@test "publish: a rebase that drops every run commit is nothing to publish and leaves the branch alone" {
    add_remote_branch "$RUN_BRANCH_NAME"
    seed_commit main main1.txt one "main moved"
    start_run
    wgit rebase --quiet --onto origin/HEAD HEAD
    mkdir -p "$FOUNDRY_HANDOFF_DIR/out"
    wgit bundle create --quiet "$FOUNDRY_HANDOFF_DIR/out/run.bundle" HEAD --not "origin/$RUN_BRANCH"

    publish

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=nothing_to_publish" ]
    [ -z "$(push_lines)" ]
    [ "$(remote_sha "$RUN_BRANCH")" = "$BASE_BRANCH_SHA" ]
}

@test "publish: publishing the same run bundle again is idempotent" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    publish
    [ "$status" -eq 0 ]
    local first
    first="$(result_line)"

    publish

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "$first" ]
}

@test "publish: an unreachable provider is an unreachable failure that never shows the token" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    export FAKE_GIT_UNREACHABLE=1

    publish

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=failed kind=unreachable reason="*"Could not resolve host"* ]]
    [[ "$output" != *"ghp_publisher_token"* ]]
    [[ "$stderr" != *"ghp_publisher_token"* ]]
}

@test "publish: an authentication failure is a rejected failure" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    export FAKE_GIT_AUTH_FAILED=1

    publish

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=failed kind=rejected reason="*"Authentication failed"* ]]
}

@test "publish: an unreachable provider fails unreachable at once, without retrying in the script" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    provider_errors "$GIT_HTTP_503"

    publish

    [ "$status" -eq 1 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=failed kind=unreachable reason=could not reach the repository: $GIT_HTTP_503" ]
    [ -z "$(sleeps)" ]
}

@test "publish: an HTTP 429 is an unreachable failure" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    provider_errors "$GIT_HTTP_429"

    publish

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=failed kind=unreachable reason="*"returned error: 429" ]]
}

@test "publish: an HTTP 403 behind git's transport prefix is a refused failure" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    provider_errors "$GIT_HTTP_403"

    publish

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=failed kind=refused reason="*"returned error: 403" ]]
}

# publish_fails_on_failure <kind> <last line> <stderr> — publish meets the multi-line <stderr> on its first transfer
# with the provider and fails <kind>, carrying git's <last line>.
publish_fails_on_failure() {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    provider_failure "$3"

    publish

    [ "$status" -eq 1 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=failed kind=$1 reason=could not reach the repository: $2" ]
}

@test "publish: GitHub refusing the token with 403 is a refused failure" {
    publish_fails_on_failure refused "$GIT_HTTP_403" "$GITHUB_PUSH_403"
}

@test "publish: GitLab refusing the token with 403 is a refused failure" {
    publish_fails_on_failure refused "$GIT_HTTP_403" "$GITLAB_PUSH_403"
}

@test "publish: GitHub hiding the repository with 404 is a refused failure" {
    publish_fails_on_failure refused "fatal: repository '$AUTH_URL/' not found" "$GITHUB_NOT_FOUND"
}

@test "publish: GitLab hiding the repository with 404 is a refused failure" {
    publish_fails_on_failure refused "fatal: repository '$AUTH_URL/' not found" "$GITLAB_NOT_FOUND"
}

@test "publish: GitLab rejecting the token with 401 is a rejected failure, not refused" {
    publish_fails_on_failure rejected "fatal: Authentication failed for '$AUTH_URL/'" "$GITLAB_AUTHENTICATION_FAILED"
}

@test "publish: git finding no credentials is a rejected failure" {
    publish_fails_on_failure rejected "$GIT_NO_CREDENTIALS" "$GIT_NO_CREDENTIALS"
}

@test "publish: an invalid username or password is a rejected failure" {
    publish_fails_on_failure rejected "remote: Invalid username or password." "remote: Invalid username or password."
}

@test "publish: an invalid username or token is a rejected failure" {
    publish_fails_on_failure rejected "remote: Invalid username or token." "remote: Invalid username or token."
}

@test "publish: an HTTP 401 behind git's transport prefix is a rejected failure" {
    local error="fatal: unable to access '$AUTH_URL/': The requested URL returned error: 401"
    publish_fails_on_failure rejected "$error" "$error"
}

@test "publish: an HTTP 401 from git's RPC is a rejected failure" {
    publish_fails_on_failure rejected "error: RPC failed; HTTP 401 curl 22" "error: RPC failed; HTTP 401 curl 22"
}

@test "publish: a push a hook refuses with permission denied stays a transient failure" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    refuse_pushes "Permission denied by a repository rule."

    publish

    [ "$status" -eq 1 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=failed kind=transient reason=pushing $RUN_BRANCH_NAME failed: the provider refused the push (pre-receive hook declined): Permission denied by a repository rule." ]
}

@test "publish: a rate limit without git's transport prefix is a transient failure" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    provider_errors "remote: API rate limit exceeded"

    publish

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=failed kind=transient reason="*"rate limit exceeded" ]]
}

@test "publish: the token reaches git only through GIT_ASKPASS and the scratch repository has hooks off" {
    start_run
    wcommit a.txt a "first"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/askpass_answer")" = "ghp_publisher_token" ]
    ! grep -q "ghp_publisher_token" "$BATS_TEST_TMPDIR/git_args"
    [ "$("$REAL_GIT" -C "$FOUNDRY_WORK_DIR/repo" config core.hooksPath)" = "/dev/null" ]
    [ "$(sort -u "$BATS_TEST_TMPDIR/git_env")" = "GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null" ]
}

# ---------------------------------------------------------------------------
# Diff gate (#788): a detected secret blocks the push; oversized and binary
# files are reverted by one code-authored commit.
# ---------------------------------------------------------------------------

# Values the scanner's default rules detect. Built at run time so this file
# itself holds no literal a scanner would flag.
GITHUB_PAT="ghp_$(printf '%s' 8zN2kQw7RtY5uXc3VbM1aSd9FgH4jKl6PoIq)"
AWS_KEY_ID="AKIA$(printf '%s' 5ZQ7XKD3MNP2RT4W)"
DIFF_GATE_MAX_FILE_BYTES=5242880

# wcommit_bytes <file> <message> — a worker commit of <file> as already written.
wcommit_bytes() {
    wgit add -- "$1"
    wgit commit --quiet -m "$2"
}

# write_binary <path> — a small file git detects as binary (it holds a NUL byte).
write_binary() {
    mkdir -p "$(dirname "$WORKER/$1")"
    printf 'PNG\000\001\002binary %s' "${2:-}" > "$WORKER/$1"
}

# write_oversized <path> — a text file one byte over the size limit.
write_oversized() {
    mkdir -p "$(dirname "$WORKER/$1")"
    head -c "$((DIFF_GATE_MAX_FILE_BYTES + 1))" /dev/zero | tr '\0' 'a' > "$WORKER/$1"
}

secret_findings() {
    grep '^FOUNDRY_SECRET_FINDING ' <<< "$output" || true
}

reverted_files() {
    grep '^FOUNDRY_REVERTED_FILE ' <<< "$output" || true
}

# expected_reverted <reason> <size> <path> <restored blob|none> — the line the gate prints for <path> the worker wrote,
# reverted by the run branch's head commit; blob and sha256 are computed from the worker's file, the commit is the
# revert commit's parent.
expected_reverted() {
    local head
    head="$(remote_sha "$RUN_BRANCH")"
    printf 'FOUNDRY_REVERTED_FILE reason=%s size=%s blob=%s sha256=%s mode=100644 restored=%s commit=%s path=%s' \
        "$1" "$2" "$("$REAL_GIT" hash-object "$WORKER/$3")" "$(sha256sum "$WORKER/$3" | cut -d' ' -f1)" \
        "$4" "$(remote_git rev-parse "$head^")" "$3"
}

generic_findings() {
    grep '^FOUNDRY_GENERIC_FINDING ' <<< "$output" || true
}

@test "publish: a run commit adding a secret pushes nothing and reports the finding without its value" {
    start_run
    mkdir -p "$WORKER/config"
    wcommit config/app.env "$(printf 'NAME=demo\nTOKEN=%s' "$GITHUB_PAT")" "add config"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=1" ]
    [[ "$(secret_findings)" =~ ^FOUNDRY_SECRET_FINDING\ commit=[0-9a-f]{40}\ line=2\ rule=github-pat\ path=config/app.env$ ]]
    [ -z "$(push_lines)" ]
    ! remote_git rev-parse --verify --quiet "refs/heads/$RUN_BRANCH" > /dev/null
    [[ "$output" != *"$GITHUB_PAT"* ]]
    [[ "$stderr" != *"$GITHUB_PAT"* ]]
    [ -z "$(grep '^FOUNDRY_RUN_COMMIT ' <<< "$output" || true)" ]
}

@test "publish: a secret finding names the run commit as rewritten, never the worker's commit" {
    start_run
    wcommit app.env "TOKEN=$GITHUB_PAT" "add config"
    local worker_sha
    worker_sha="$(wgit rev-parse HEAD)"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    local commit
    commit="$(secret_findings | sed -n 's/.* commit=\([0-9a-f]*\) .*/\1/p')"
    [ -n "$commit" ]
    [ "$commit" != "$worker_sha" ]
    [ "$("$REAL_GIT" -C "$FOUNDRY_WORK_DIR/repo" show -s --format=%an "$commit")" = "$ACCOUNT_NAME" ]
}

@test "publish: every secret in the run commits is reported, one line each" {
    start_run
    wcommit a.env "TOKEN=$GITHUB_PAT" "first"
    wcommit b.env "KEY=$AWS_KEY_ID" "second"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=2" ]
    secret_findings | grep -qE ' rule=github-pat path=a\.env$'
    secret_findings | grep -qE ' rule=aws-access-token path=b\.env$'
}

@test "publish: a secret added in one run commit and removed in a later one still blocks the push" {
    start_run
    wcommit app.env "TOKEN=$GITHUB_PAT" "add secret"
    wcommit app.env "TOKEN=from-the-environment" "remove secret"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=1" ]
    [ -z "$(push_lines)" ]
}

@test "publish: a repository's scanner config, ignore file and inline allow comments are not honoured" {
    start_run
    printf '%s\n' '[allowlist]' 'paths = [".*"]' > "$WORKER/.gitleaks.toml"
    wcommit allowed.env "TOKEN=$GITHUB_PAT # gitleaks:allow" "allowed inline"
    local fingerprint
    fingerprint="$(wgit rev-parse HEAD):allowed.env:github-pat:1"
    printf '%s\n' "$fingerprint" "allowed.env:github-pat:1" > "$WORKER/.gitleaksignore"
    wgit add .gitleaks.toml .gitleaksignore
    wgit commit --quiet -m "scanner configuration"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=1" ]
    secret_findings | grep -qE ' rule=github-pat path=allowed\.env$'
}

@test "publish: a secret on the default branch that the run merged in is not scanned" {
    add_remote_branch "$RUN_BRANCH_NAME"
    seed_commit main legacy.env "TOKEN=$GITHUB_PAT" "legacy secret on main"
    start_run
    wgit merge --quiet --no-edit origin/HEAD
    wcommit a.txt a "run work"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=published "* ]]
    [ -z "$(secret_findings)" ]
}

# Fixture values for the generic-api-key allowlists (#901), built at run time like the values above.
FIXTURE_UUID="$(printf '%s-%s-%s-%s-%s' 3f2b8c1e 9d4a 4e7b a1c6 5f8e2d9b0a47)"
RANDOM_KEY="$(printf '%s' Xq7vR2mK9pLw4ZtN8bYc3HsJ6dFg1QeA)"
# gitleaks' stopwords already pass a name built from common words (app.recent-items.v1), so this stopword-free
# name is the one that proves the versioned-name allowlist: gitleaks 8.30.1's default rules flag it as generic-api-key.
VERSIONED_NAME="qz.wkfjhb-pyx.v1"
DOTTED_VERSIONED_KEY="$(printf '%s.%s.%s.%s' rk live fq2lmzx81pwq v1)"
DOTTED_RANDOM_KEY="$(printf '%s.%s.%s' rk live 9fq2lmzx81pwq7rtt0vb3ncye5)"

# publish_one <path> <line> — a run whose one commit writes <line> to <path>, published.
publish_one() {
    start_run
    mkdir -p "$(dirname "$WORKER/$1")"
    wcommit "$1" "$2" "add $1"
    worker_bundle
    publish
}

# assert_published — published with no finding of either kind: the tag-only generic-api-key override (#956) keeps the
# default rule's allowlist and Foundry's own allowlists.
assert_published() {
    [ "$status" -eq 0 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=published "* ]]
    [ -z "$(secret_findings)" ]
    [ -z "$(generic_findings)" ]
}

# assert_generic <path-regex> — generic-api-key is a generic pattern (#956): the run is pushed, and its one finding,
# in <path-regex>, is reported as a generic finding rather than blocking.
assert_generic() {
    [ "$status" -eq 0 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=published "* ]]
    [ -z "$(secret_findings)" ]
    [ "$(generic_findings | wc -l)" -eq 1 ]
    generic_findings | grep -qE "^FOUNDRY_GENERIC_FINDING commit=[0-9a-f]{40} line=1 rule=generic-api-key path=$1\$"
    [ -n "$(push_lines)" ]
}

# assert_blocked <rule> <path-regex> — the publish is blocked by exactly one finding, of <rule> in <path-regex>.
assert_blocked() {
    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=1" ]
    secret_findings | grep -qE " rule=$1 path=$2\$"
    [ -z "$(push_lines)" ]
}

@test "publish: a versioned storage-key name is not a secret" {
    publish_one src/store.ts "export const RECENT_KEY = 'app.recent-items.v1';"

    assert_published
}

@test "publish: a versioned name the default rules flag is not a secret" {
    publish_one src/store.ts "export const RECENT_KEY = '$VERSIONED_NAME';"

    assert_published
}

@test "publish: a UUID fixture in a spec file is not a secret" {
    publish_one src/mix.service.spec.ts "const key = '$FIXTURE_UUID';"

    assert_published
}

@test "publish: a UUID fixture in a .NET test file under a tests directory is not a secret" {
    publish_one tests/Api.Tests/IdempotencyTests.cs "var idempotencyKey = \"$FIXTURE_UUID\";"

    assert_published
}

@test "publish: a UUID fixture in a .NET test project directory is not a secret" {
    publish_one src/Foundry.UnitTests/Fixtures.cs "var idempotencyKey = \"$FIXTURE_UUID\";"

    assert_published
}

@test "publish: an uppercase UUID fixture in a test file is not a secret" {
    publish_one src/mix.service.spec.ts "const key = '$(tr 'a-f' 'A-F' <<< "$FIXTURE_UUID")';"

    assert_published
}

@test "publish: a UUID assigned to an api key outside a test file is published as a generic finding" {
    publish_one src/store.ts "const apiKey = '$FIXTURE_UUID';"

    assert_generic 'src/store\.ts'
}

@test "publish: a UUID in a directory whose name merely ends in test is published as a generic finding" {
    publish_one src/Contest/Scores.cs "var apiKey = \"$FIXTURE_UUID\";"

    assert_generic 'src/Contest/Scores\.cs'
}

@test "publish: a UUID in a file whose name merely ends in test is published as a generic finding" {
    publish_one web/latest.ts "const apiKey = '$FIXTURE_UUID';"

    assert_generic 'web/latest\.ts'
}

@test "publish: a random key in a spec file is published as a generic finding" {
    publish_one src/mix.service.spec.ts "const apiKey = '$RANDOM_KEY';"

    assert_generic 'src/mix\.service\.spec\.ts'
}

@test "publish: a versioned name with digits inside a segment is published as a generic finding" {
    publish_one src/store.ts "const SESSION_KEY = '$DOTTED_VERSIONED_KEY';"

    assert_generic 'src/store\.ts'
}

@test "publish: a version suffix beyond three digits is published as a generic finding" {
    publish_one src/store.ts "const RECENT_KEY = '${VERSIONED_NAME}234';"

    assert_generic 'src/store\.ts'
}

@test "publish: a dotted value with a random segment is published as a generic finding" {
    publish_one src/store.ts "const STRIPE_SECRET = '$DOTTED_RANDOM_KEY';"

    assert_generic 'src/store\.ts'
}

@test "publish: a provider rule still flags a UUID in a test file" {
    publish_one tests/x.spec.ts "const HEROKU_API_KEY = '$FIXTURE_UUID';"

    assert_blocked heroku-api-key 'tests/x\.spec\.ts'
}

# Claude OAuth tokens (#955), the credentials every OAuth worker can read: a prefix plus a random body, built at run
# time like the values above. The API key's body is 93 characters then AA, the shape gitleaks' upstream rule pins.
CLAUDE_OAUTH_ACCESS_TOKEN="sk-ant-oat01-$(printf '%s' Hq3vT8kZpW2mXr7LnB5yCd9FsJ4gKa6EuQ1oRi0tYwVh-Nc_Mz8bPl2xSe5DfGu7)"
CLAUDE_OAUTH_REFRESH_TOKEN="sk-ant-ort01-$(printf '%s' Wd4nY7qLk2ZsB9vXm5HtR3pGc8JfA1uEo6KiTy0Qb-Vh_Nr3xMz7lCw9SgPe4Dj2)"
ANTHROPIC_API_KEY="sk-ant-api03-$(printf '%s%s' Lm4Qz8RtW2yXk6VbN3pH9sJd5FgC1aEu7KoTi0Yw-Bh_Rc2Mx8nPl5 Zq3vS7eDf4Gu9JkA6tWo1HyLi8Xb2Nm5Cr7Ts0V)AA"

# One token per line: findings are de-duplicated by commit, line, rule and path, so two tokens on one line are one finding.
@test "publish: a Claude OAuth credentials file blocks the push and reports both tokens" {
    publish_one .claude/.credentials.json "$(printf '{\n  "claudeAiOauth": {\n    "accessToken": "%s",\n    "refreshToken": "%s"\n  }\n}' \
        "$CLAUDE_OAUTH_ACCESS_TOKEN" "$CLAUDE_OAUTH_REFRESH_TOKEN")"

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=2" ]
    secret_findings | grep -qE ' line=3 rule=anthropic-oauth-token path=\.claude/\.credentials\.json$'
    secret_findings | grep -qE ' line=4 rule=anthropic-oauth-token path=\.claude/\.credentials\.json$'
    [ -z "$(push_lines)" ]
    [[ "$output" != *"$CLAUDE_OAUTH_ACCESS_TOKEN"* && "$stderr" != *"$CLAUDE_OAUTH_ACCESS_TOKEN"* ]]
    [[ "$output" != *"$CLAUDE_OAUTH_REFRESH_TOKEN"* && "$stderr" != *"$CLAUDE_OAUTH_REFRESH_TOKEN"* ]]
}

@test "publish: a Claude OAuth access token in a TypeScript literal blocks the push" {
    publish_one src/auth.ts "const accessToken = \"$CLAUDE_OAUTH_ACCESS_TOKEN\";"

    [ "$status" -eq 0 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=secret_detected "* ]]
    secret_findings | grep -qE ' line=1 rule=anthropic-oauth-token path=src/auth\.ts$'
    [ -z "$(push_lines)" ]
}

@test "publish: an Anthropic API key is still reported by the upstream API-key rule, not the OAuth one" {
    publish_one src/client.ts "const apiKey = \"$ANTHROPIC_API_KEY\";"

    [ "$status" -eq 0 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=secret_detected "* ]]
    secret_findings | grep -qE ' line=1 rule=anthropic-api-key path=src/client\.ts$'
    [ -z "$(secret_findings | grep ' rule=anthropic-oauth-token ' || true)" ]
    [ -z "$(push_lines)" ]
}

# ---------------------------------------------------------------------------
# Generic patterns (#956, ADR 0107): a rule tagged foundry-generic in gitleaks.toml
# (generic-api-key) never blocks. Its findings are pushed and reported as
# FOUNDRY_GENERIC_FINDING lines; every other rule is a provider pattern and blocks.
# ---------------------------------------------------------------------------

SECOND_RANDOM_KEY="$(printf '%s' Pn5tW8zQ2rLk7XcV4bMh9JsD3fGa6YeU)"

@test "publish: the scan report template prints each finding's tags" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    cat > "$FAKE_BIN_DIR/gitleaks" <<SCANNER
#!/bin/sh
previous=
for arg in "\$@"; do
    [ "\$previous" = --report-template ] && cp "\$arg" "$BATS_TEST_TMPDIR/scan_template"
    previous="\$arg"
done
exec "$(command -v gitleaks)" "\$@"
SCANNER
    chmod +x "$FAKE_BIN_DIR/gitleaks"

    publish

    [ "$status" -eq 0 ]
    grep -q '{{ range .Tags }}' "$BATS_TEST_TMPDIR/scan_template"
}

@test "publish: a finding line whose tags cannot be read fails the publish instead of passing as generic" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    cat > "$FAKE_BIN_DIR/gitleaks" <<'SCANNER'
#!/bin/sh
previous=
for arg in "$@"; do
    [ "$previous" = --report-path ] && report="$arg"
    previous="$arg"
done
printf '%s\n' \
    "FOUNDRY_SECRET_FINDING commit=0123456789abcdef0123456789abcdef01234567 line=1 rule=generic-api-key tags=,foundry-generic, path=a.txt" \
    "FOUNDRY_SECRET_FINDING commit=0123456789abcdef0123456789abcdef01234567 line=1 rule=custom tags=,a tag, path=a.txt" \
    > "$report"
exit 3
SCANNER
    chmod +x "$FAKE_BIN_DIR/gitleaks"

    publish

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=failed kind=transient reason=the secret scan wrote a finding that cannot be read" ]]
    [ -z "$(push_lines)" ]
}

@test "publish: a scan with no findings publishes and reports no generic findings" {
    publish_one src/a.ts "export const a = 1;"

    assert_published
}

@test "publish: generic findings are pushed and listed sorted and de-duplicated before the result line" {
    start_run
    mkdir -p "$WORKER/src"
    wcommit src/b.ts "const apiKey = '$RANDOM_KEY';" "second file first"
    wcommit src/a.ts "$(printf "const apiKey = '%s';\nconst apiKey2 = '%s'; const secretKey = '%s';" \
        "$SECOND_RANDOM_KEY" "$RANDOM_KEY" "$SECOND_RANDOM_KEY")" "first file second"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=published head=$(remote_sha "$RUN_BRANCH") commits=2" ]
    [ -z "$(secret_findings)" ]
    [ "$(generic_findings)" = "$(generic_findings | sort -u)" ]
    [ "$(generic_findings | wc -l)" -eq 3 ]
    generic_findings | grep -qE ' line=1 rule=generic-api-key path=src/b\.ts$'
    generic_findings | grep -qE ' line=1 rule=generic-api-key path=src/a\.ts$'
    generic_findings | grep -qE ' line=2 rule=generic-api-key path=src/a\.ts$'
    [ "$(remote_git show "$RUN_BRANCH:src/b.ts")" = "const apiKey = '$RANDOM_KEY';" ]
    [[ "$output" != *"$RANDOM_KEY"* && "$stderr" != *"$RANDOM_KEY"* ]]
    [[ "$output" != *"$SECOND_RANDOM_KEY"* && "$stderr" != *"$SECOND_RANDOM_KEY"* ]]
}

@test "publish: a generic finding names the run commit as rewritten" {
    publish_one src/store.ts "const apiKey = '$RANDOM_KEY';"

    [ "$status" -eq 0 ]
    local commit
    commit="$(generic_findings | sed -n 's/.* commit=\([0-9a-f]*\) .*/\1/p')"
    [ "$commit" = "$(remote_sha "$RUN_BRANCH")" ]
}

@test "publish: a run already on its branch still reports its generic findings" {
    publish_one src/store.ts "const apiKey = '$RANDOM_KEY';"
    [ "$status" -eq 0 ]
    local first_findings
    first_findings="$(generic_findings)"
    : > "$BATS_TEST_TMPDIR/git_args"

    publish

    [ "$status" -eq 0 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=published "* ]]
    [ -z "$(push_lines)" ]
    [ -n "$first_findings" ]
    [ "$(generic_findings)" = "$first_findings" ]
}

@test "publish: a diverged run reports its generic findings" {
    add_remote_branch "$RUN_BRANCH_NAME"
    start_run
    wcommit shared.txt "const apiKey = '$RANDOM_KEY';" "run work"
    worker_bundle
    seed_commit "$RUN_BRANCH_NAME" shared.txt "human version" "human work"

    publish

    [ "$status" -eq 0 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=diverged "* ]]
    [ -z "$(secret_findings)" ]
    [ "$(generic_findings | wc -l)" -eq 1 ]
    generic_findings | grep -qE '^FOUNDRY_GENERIC_FINDING commit=[0-9a-f]{40} line=1 rule=generic-api-key path=shared\.txt$'
    [[ "$output" != *"$RANDOM_KEY"* && "$stderr" != *"$RANDOM_KEY"* ]]
}

@test "publish: a provider finding blocks the push and lists only the provider findings" {
    start_run
    wcommit a.env "TOKEN=$GITHUB_PAT" "provider"
    mkdir -p "$WORKER/src"
    wcommit src/store.ts "const apiKey = '$RANDOM_KEY';" "generic"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=1" ]
    [ "$(secret_findings | wc -l)" -eq 1 ]
    secret_findings | grep -qE '^FOUNDRY_SECRET_FINDING commit=[0-9a-f]{40} line=1 rule=github-pat path=a\.env$'
    [ -z "$(generic_findings)" ]
    [ -z "$(push_lines)" ]
}

@test "publish: a path that spells out the generic tag does not make a provider finding generic" {
    publish_one "x tags=,foundry-generic, path=a.env" "TOKEN=$GITHUB_PAT"

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=1" ]
    secret_findings | grep -qE ' rule=github-pat path=x tags=,foundry-generic, path=a\.env$'
    [ -z "$(generic_findings)" ]
    [ -z "$(push_lines)" ]
}

@test "publish: a confirmed provider finding publishes and the generic finding is reported" {
    start_run
    wcommit a.env "TOKEN=$GITHUB_PAT" "provider"
    mkdir -p "$WORKER/src"
    wcommit src/store.ts "const apiKey = '$RANDOM_KEY';" "generic"
    worker_bundle
    publish
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=1" ]

    export CONFIRMED_FINDINGS
    CONFIRMED_FINDINGS="$(secret_findings | sed -n 's/^FOUNDRY_SECRET_FINDING commit=\([0-9a-f]*\) line=\([0-9]*\) rule=\([^ ]*\) path=\(.*\)$/\1:\4:\3:\2/p')"
    : > "$BATS_TEST_TMPDIR/git_args"
    publish

    [ "$status" -eq 0 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=published "* ]]
    [ -z "$(secret_findings)" ]
    [ "$(generic_findings | wc -l)" -eq 1 ]
    generic_findings | grep -qE ' line=1 rule=generic-api-key path=src/store\.ts$'
    [ -n "$(push_lines)" ]
}

@test "publish: a scanner that fails is a failed publish, never a clean scan" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    cat > "$FAKE_BIN_DIR/gitleaks" <<'SCANNER'
#!/bin/sh
echo "ERR [git] fatal: something went wrong" >&2
exit 0
SCANNER
    chmod +x "$FAKE_BIN_DIR/gitleaks"

    publish

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=failed kind=transient reason=the secret scan failed"* ]]
    [ -z "$(push_lines)" ]
}

@test "publish: a clean run is scanned with Foundry's configuration over the run commits only" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    cat > "$FAKE_BIN_DIR/gitleaks" <<SCANNER
#!/bin/sh
printf '%s\n' "\$*" > "$BATS_TEST_TMPDIR/gitleaks_args"
exec "$(command -v gitleaks)" "\$@"
SCANNER
    chmod +x "$FAKE_BIN_DIR/gitleaks"

    publish

    [ "$status" -eq 0 ]
    local args
    args="$(cat "$BATS_TEST_TMPDIR/gitleaks_args")"
    [[ "$args" == *"--config $FOUNDRY_GITLEAKS_CONFIG"* ]]
    [[ "$args" == *"--ignore-gitleaks-allow"* ]]
    [[ "$args" == *"--gitleaks-ignore-path /dev/null"* ]]
    [[ "$args" == *"--redact"* ]]
    [[ "$args" == *"--not $BASE_DEFAULT_SHA $BASE_DEFAULT_SHA"* ]]
}

# ---------------------------------------------------------------------------
# Screenshots (ADR 0136): after a published result, each file SCREENSHOTS names is checked and uploaded. A curl stub
# first on PATH records its arguments and the headers it read from files, and answers each endpoint with the shape
# GitHub's attachment endpoint (as the GitHub CLI's attachments client reads it) and GitLab's project uploads API
# document: GitHub {"url":...}, GitLab {"alt","url","full_path","markdown"}.
# ---------------------------------------------------------------------------

GITHUB_REPOSITORY_API="https://api.github.com/repos/owner/repo"
GITLAB_REPOSITORY_API="https://gitlab.example.test/api/v4/projects/owner%2Frepo"

# curl_status <endpoint> <status> — the stub answers <endpoint> (repository, github_upload or gitlab_upload) with
# <status>; the default is 200 for the repository lookup and 201 for an upload.
curl_status() {
    printf '%s' "$2" > "$BATS_TEST_TMPDIR/curl_status.$1"
}

make_curl_stub() {
    cat > "$FAKE_BIN_DIR/curl" <<STUB
#!/bin/bash
printf '%s\n' "\$*" >> "$BATS_TEST_TMPDIR/curl_args"
out=/dev/stdout
format=""
url=""
while [ \$# -gt 0 ]; do
    case "\$1" in
        -o) out="\$2"; shift ;;
        -w) format="\$2"; shift ;;
        -H)
            case "\$2" in
                @*) cat "\${2#@}" >> "$BATS_TEST_TMPDIR/curl_file_headers" ;;
            esac
            shift ;;
        --data-binary|-F|-X|--proto|--connect-timeout|--max-time) shift ;;
        https://*) url="\$1" ;;
    esac
    shift
done
status_of() { cat "$BATS_TEST_TMPDIR/curl_status.\$1" 2> /dev/null || printf '%s' "\$2"; }
case "\$url" in
    https://uploads.github.com/user-attachments/assets\?name=*)
        name="\${url#*name=}"; name="\${name%%&*}"
        code="\$(status_of github_upload 201)"
        printf '{"url":"https://github.com/user-attachments/assets/0c1d2e3f-%s"}' "\${name%.png}" > "\$out" ;;
    https://api.github.com/repos/*)
        code="\$(status_of repository 200)"
        printf '{"id":4242,"node_id":"R_x","name":"repo","owner":{"login":"owner","id":7}}' > "\$out" ;;
    */uploads)
        code="\$(status_of gitlab_upload 201)"
        printf '{"alt":"shot","url":"/uploads/66dbcd21ec5d24ed6ea225176098d52b/shot.png","full_path":"/-/project/1/uploads/66dbcd21ec5d24ed6ea225176098d52b/shot.png","markdown":"![shot](/uploads/66dbcd21ec5d24ed6ea225176098d52b/shot.png)"}' > "\$out" ;;
    *) code=404; printf '{}' > "\$out" ;;
esac
[ "\$format" = '%{http_code}' ] && printf '%s' "\$code"
exit 0
STUB
    chmod +x "$FAKE_BIN_DIR/curl"
}

curl_calls() {
    cat "$BATS_TEST_TMPDIR/curl_args" 2> /dev/null || true
}

screenshot_lines() {
    grep '^FOUNDRY_SCREENSHOT ' <<< "$output" || true
}

# png <name> — a file in out/screenshots/ that starts with the PNG signature.
png() {
    mkdir -p "$FOUNDRY_HANDOFF_DIR/out/screenshots"
    printf '\211PNG\r\n\032\n%s' "image bytes" > "$FOUNDRY_HANDOFF_DIR/out/screenshots/$1"
}

# screenshot_run <provider> <api url> <names...> — a run ready to publish whose verdict lists <names>.
screenshot_run() {
    export PROVIDER="$1" REPOSITORY_API_URL="$2"
    shift 2
    export SCREENSHOTS
    SCREENSHOTS="$(printf '%s\n' "$@")"
    make_curl_stub
    start_run
    wcommit a.txt a "first"
    worker_bundle
}

@test "screenshots: a listed PNG is uploaded to GitHub and reported with its url before the result line" {
    png after.png
    screenshot_run github "$GITHUB_REPOSITORY_API" after.png

    publish

    [ "$status" -eq 0 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=published "* ]]
    [ "$(screenshot_lines)" = "FOUNDRY_SCREENSHOT file=after.png url=https://github.com/user-attachments/assets/0c1d2e3f-after" ]
    local upload
    upload="$(curl_calls | tail -n 1)"
    [[ "$upload" == *"https://uploads.github.com/user-attachments/assets?name=after.png&content_type=image/png&repository_id=4242"* ]]
    [[ "$upload" == *"--data-binary @$FOUNDRY_HANDOFF_DIR/out/screenshots/after.png"* ]]
    [[ "$upload" == *"Content-Type: application/octet-stream"* ]]
    [[ "$upload" == *"Accept: application/vnd.github+json"* ]]
}

@test "screenshots: the repository id is looked up once for every upload" {
    png before.png
    png after.png
    screenshot_run github "$GITHUB_REPOSITORY_API" before.png after.png

    publish

    [ "$(screenshot_lines)" = "$(printf 'FOUNDRY_SCREENSHOT file=before.png url=https://github.com/user-attachments/assets/0c1d2e3f-before\nFOUNDRY_SCREENSHOT file=after.png url=https://github.com/user-attachments/assets/0c1d2e3f-after')" ]
    [ "$(curl_calls | grep -c "$GITHUB_REPOSITORY_API\$")" -eq 1 ]
}

@test "screenshots: the token reaches curl only through a header file, never an argument or the output" {
    png after.png
    screenshot_run github "$GITHUB_REPOSITORY_API" after.png

    publish

    [ "$(screenshot_lines | wc -l)" -eq 1 ]
    [[ "$(curl_calls)" != *"$GIT_PAT"* ]]
    grep -qx "Authorization: Bearer $GIT_PAT" "$BATS_TEST_TMPDIR/curl_file_headers"
    [[ "$output" != *"$GIT_PAT"* ]]
    [[ "$stderr" != *"$GIT_PAT"* ]]
}

@test "screenshots: a listed PNG is uploaded to GitLab with PRIVATE-TOKEN and its relative url reported" {
    png shot.png
    screenshot_run gitlab "$GITLAB_REPOSITORY_API" shot.png

    publish

    [ "$status" -eq 0 ]
    [ "$(screenshot_lines)" = "FOUNDRY_SCREENSHOT file=shot.png url=/uploads/66dbcd21ec5d24ed6ea225176098d52b/shot.png" ]
    [[ "$(curl_calls)" == *"-F file=@$FOUNDRY_HANDOFF_DIR/out/screenshots/shot.png;type=image/png $GITLAB_REPOSITORY_API/uploads"* ]]
    grep -qx "PRIVATE-TOKEN: $GIT_PAT" "$BATS_TEST_TMPDIR/curl_file_headers"
}

@test "screenshots: a symlink is invalid and never uploaded" {
    png real.png
    ln -s "$FOUNDRY_HANDOFF_DIR/out/screenshots/real.png" "$FOUNDRY_HANDOFF_DIR/out/screenshots/link.png"
    screenshot_run github "$GITHUB_REPOSITORY_API" link.png

    publish

    [ "$status" -eq 0 ]
    [ "$(screenshot_lines)" = "FOUNDRY_SCREENSHOT file=link.png error=invalid" ]
    [ -z "$(curl_calls)" ]
}

@test "screenshots: a screenshots directory that is a symlink makes every file invalid" {
    png real.png
    mv "$FOUNDRY_HANDOFF_DIR/out/screenshots" "$BATS_TEST_TMPDIR/elsewhere"
    ln -s "$BATS_TEST_TMPDIR/elsewhere" "$FOUNDRY_HANDOFF_DIR/out/screenshots"
    screenshot_run github "$GITHUB_REPOSITORY_API" real.png

    publish

    [ "$(screenshot_lines)" = "FOUNDRY_SCREENSHOT file=real.png error=invalid" ]
    [ -z "$(curl_calls)" ]
}

@test "screenshots: a file without the PNG signature is invalid and never uploaded" {
    mkdir -p "$FOUNDRY_HANDOFF_DIR/out/screenshots"
    printf 'GIF89a not a png' > "$FOUNDRY_HANDOFF_DIR/out/screenshots/fake.png"
    screenshot_run github "$GITHUB_REPOSITORY_API" fake.png

    publish

    [ "$(screenshot_lines)" = "FOUNDRY_SCREENSHOT file=fake.png error=invalid" ]
    [ -z "$(curl_calls)" ]
}

@test "screenshots: a listed file that does not exist is invalid" {
    screenshot_run github "$GITHUB_REPOSITORY_API" missing.png

    publish

    [ "$(screenshot_lines)" = "FOUNDRY_SCREENSHOT file=missing.png error=invalid" ]
}

@test "screenshots: a name off the allowlist is invalid and its path never read" {
    png ok.png
    screenshot_run github "$GITHUB_REPOSITORY_API" "../ok.png"

    publish

    [ "$(screenshot_lines)" = "FOUNDRY_SCREENSHOT file=../ok.png error=invalid" ]
    [ -z "$(curl_calls)" ]
}

@test "screenshots: a file over 10 MiB is too_large and never uploaded, while one of exactly 10 MiB is uploaded" {
    png big.png
    png edge.png
    truncate -s 10485761 "$FOUNDRY_HANDOFF_DIR/out/screenshots/big.png"
    truncate -s 10485760 "$FOUNDRY_HANDOFF_DIR/out/screenshots/edge.png"
    screenshot_run github "$GITHUB_REPOSITORY_API" big.png edge.png

    publish

    [ "$(screenshot_lines)" = "$(printf 'FOUNDRY_SCREENSHOT file=big.png error=too_large\nFOUNDRY_SCREENSHOT file=edge.png url=https://github.com/user-attachments/assets/0c1d2e3f-edge')" ]
    [[ "$(curl_calls)" != *"big.png"* ]]
}

@test "screenshots: a file the run does not list is ignored" {
    png listed.png
    png stray.png
    screenshot_run github "$GITHUB_REPOSITORY_API" listed.png

    publish

    [ "$(screenshot_lines)" = "FOUNDRY_SCREENSHOT file=listed.png url=https://github.com/user-attachments/assets/0c1d2e3f-listed" ]
    [[ "$(curl_calls)" != *"stray.png"* ]]
}

@test "screenshots: a GitHub host other than github.com is unsupported_host with no request" {
    png after.png
    screenshot_run github "https://ghe.example.test/api/v3/repos/owner/repo" after.png

    publish

    [ "$status" -eq 0 ]
    [ "$(screenshot_lines)" = "FOUNDRY_SCREENSHOT file=after.png error=unsupported_host" ]
    [ -z "$(curl_calls)" ]
}

@test "screenshots: a GitLab upload refused with 403 is forbidden and the run still publishes" {
    png shot.png
    curl_status gitlab_upload 403
    screenshot_run gitlab "$GITLAB_REPOSITORY_API" shot.png

    publish

    [ "$status" -eq 0 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=published "* ]]
    [ "$(screenshot_lines)" = "FOUNDRY_SCREENSHOT file=shot.png error=forbidden" ]
}

@test "screenshots: a GitHub upload answering 404 is forbidden" {
    png after.png
    curl_status github_upload 404
    screenshot_run github "$GITHUB_REPOSITORY_API" after.png

    publish

    [ "$(screenshot_lines)" = "FOUNDRY_SCREENSHOT file=after.png error=forbidden" ]
}

@test "screenshots: an upload answering 500 is failed" {
    png after.png
    curl_status github_upload 500
    screenshot_run github "$GITHUB_REPOSITORY_API" after.png

    publish

    [ "$(screenshot_lines)" = "FOUNDRY_SCREENSHOT file=after.png error=failed" ]
}

@test "screenshots: a failed repository lookup gives every checked file the lookup's kind and uploads nothing" {
    png after.png
    curl_status repository 404
    screenshot_run github "$GITHUB_REPOSITORY_API" after.png fake.png

    publish

    [ "$(screenshot_lines)" = "$(printf 'FOUNDRY_SCREENSHOT file=after.png error=forbidden\nFOUNDRY_SCREENSHOT file=fake.png error=invalid')" ]
    [ "$(curl_calls | wc -l)" -eq 1 ]
}

@test "screenshots: a diverged run uploads nothing and prints no screenshot line" {
    add_remote_branch "$RUN_BRANCH_NAME"
    png after.png
    screenshot_run github "$GITHUB_REPOSITORY_API" after.png
    seed_commit "$RUN_BRANCH_NAME" a.txt "human version" "human work"

    publish

    [ "$status" -eq 0 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=diverged "* ]]
    [ -z "$(screenshot_lines)" ]
    [ -z "$(curl_calls)" ]
}

@test "screenshots: a run without SCREENSHOTS makes no request" {
    png after.png
    make_curl_stub
    start_run
    wcommit a.txt a "first"
    worker_bundle

    publish

    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=published "* ]]
    [ -z "$(screenshot_lines)" ]
    [ -z "$(curl_calls)" ]
}

# kept_screenshots — the file names in the issue's screenshot volume, sorted, hidden entries included.
kept_screenshots() {
    find "$FOUNDRY_SCREENSHOTS_DIR" -mindepth 1 -maxdepth 1 -printf '%f\n' | sort
}

@test "screenshot volume: the attached files are copied byte for byte, readable by every user" {
    png before.png
    png after.png
    screenshot_run github "$GITHUB_REPOSITORY_API" before.png after.png

    publish

    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=published "* ]]
    [ "$(kept_screenshots)" = "$(printf 'after.png\nbefore.png')" ]
    cmp "$FOUNDRY_HANDOFF_DIR/out/screenshots/after.png" "$FOUNDRY_SCREENSHOTS_DIR/after.png"
    [ "$(stat -c '%a' "$FOUNDRY_SCREENSHOTS_DIR/after.png")" = 644 ]
    [ "$(stat -c '%a' "$FOUNDRY_SCREENSHOTS_DIR")" = 755 ]
}

@test "screenshot volume: a run that attaches new images replaces the earlier set" {
    printf 'old' > "$FOUNDRY_SCREENSHOTS_DIR/old-one.png"
    printf 'old' > "$FOUNDRY_SCREENSHOTS_DIR/after.png"
    png after.png
    screenshot_run github "$GITHUB_REPOSITORY_API" after.png

    publish

    [ "$(kept_screenshots)" = "after.png" ]
    cmp "$FOUNDRY_HANDOFF_DIR/out/screenshots/after.png" "$FOUNDRY_SCREENSHOTS_DIR/after.png"
}

@test "screenshot volume: only files reported with a url are kept, never a failed or unlisted one" {
    png good.png
    png big.png
    truncate -s 10485761 "$FOUNDRY_HANDOFF_DIR/out/screenshots/big.png"
    png unlisted.png
    screenshot_run github "$GITHUB_REPOSITORY_API" good.png big.png missing.png

    publish

    [ "$(kept_screenshots)" = "good.png" ]
}

@test "screenshot volume: a run that attaches nothing leaves the earlier set in place" {
    printf 'old' > "$FOUNDRY_SCREENSHOTS_DIR/old-one.png"
    png after.png
    curl_status github_upload 500
    screenshot_run github "$GITHUB_REPOSITORY_API" after.png

    publish

    [ "$(screenshot_lines)" = "FOUNDRY_SCREENSHOT file=after.png error=failed" ]
    [ "$(kept_screenshots)" = "old-one.png" ]
}

@test "screenshot volume: a diverged run keeps nothing" {
    add_remote_branch "$RUN_BRANCH_NAME"
    png after.png
    screenshot_run github "$GITHUB_REPOSITORY_API" after.png
    seed_commit "$RUN_BRANCH_NAME" a.txt "human version" "human work"

    publish

    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=diverged "* ]]
    [ -z "$(kept_screenshots)" ]
}

@test "screenshot volume: a copy that fails goes to stderr only and the run still publishes with the same lines" {
    rmdir "$FOUNDRY_SCREENSHOTS_DIR"
    png after.png
    screenshot_run github "$GITHUB_REPOSITORY_API" after.png

    publish

    [ "$status" -eq 0 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=published "* ]]
    [ "$(screenshot_lines)" = "FOUNDRY_SCREENSHOT file=after.png url=https://github.com/user-attachments/assets/0c1d2e3f-after" ]
    [ -z "$(grep -v '^FOUNDRY_' <<< "$output")" ]
    [[ "$stderr" == *"not copied to the screenshot volume"* ]]
}

# ---------------------------------------------------------------------------
# Confirmed false positives (#899): CONFIRMED_FINDINGS suppresses exactly the
# findings an operator confirmed, by gitleaks fingerprint.
# ---------------------------------------------------------------------------

OTHER_GITHUB_PAT="ghp_$(printf '%s' 3kWq9ZtR7mXc2VbN5aLs8DfG4hJy1PoU6eIr)"

# fingerprints — the gitleaks fingerprint (<commit>:<path>:<rule>:<line>) of every finding the last publish reported.
fingerprints() {
    secret_findings | sed -n 's/^FOUNDRY_SECRET_FINDING commit=\([0-9a-f]*\) line=\([0-9]*\) rule=\([^ ]*\) path=\(.*\)$/\1:\4:\3:\2/p'
}

# confirm_and_publish_again <fingerprints> — publishes the same Run bundle again with <fingerprints> confirmed.
confirm_and_publish_again() {
    export CONFIRMED_FINDINGS="$1"
    : > "$BATS_TEST_TMPDIR/git_args"
    publish
}

@test "publish: a confirmed finding is suppressed and the run publishes" {
    start_run
    wcommit app.env "TOKEN=$GITHUB_PAT" "add config"
    worker_bundle
    publish
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=1" ]

    confirm_and_publish_again "$(fingerprints)"

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=published head=$(remote_sha "$RUN_BRANCH") commits=1" ]
    [ -z "$(secret_findings)" ]
    [ -n "$(push_lines)" ]
}

@test "publish: a finding that was not confirmed still blocks the push and is the only one reported" {
    start_run
    wcommit a.env "TOKEN=$GITHUB_PAT" "first"
    wcommit b.env "KEY=$AWS_KEY_ID" "second"
    worker_bundle
    publish
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=2" ]

    confirm_and_publish_again "$(fingerprints | grep ':a\.env:github-pat:')"

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=1" ]
    [ "$(secret_findings | wc -l)" -eq 1 ]
    secret_findings | grep -qE ' rule=aws-access-token path=b\.env$'
    [ -z "$(push_lines)" ]
}

@test "publish: a confirmed fingerprint does not suppress the same path, rule and line in another commit" {
    start_run
    wcommit app.env "TOKEN=$GITHUB_PAT" "placeholder"
    wcommit app.env "TOKEN=$OTHER_GITHUB_PAT" "real key"
    worker_bundle
    publish
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=2" ]
    local placeholder fingerprint
    while IFS= read -r fingerprint; do
        if [ "$("$REAL_GIT" -C "$FOUNDRY_WORK_DIR/repo" log -1 --format=%s "${fingerprint%%:*}")" = placeholder ]; then
            placeholder="$fingerprint"
        fi
    done <<< "$(fingerprints)"
    [ -n "$placeholder" ]

    confirm_and_publish_again "$placeholder"

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=1" ]
    secret_findings | grep -qE ' line=1 rule=github-pat path=app\.env$'
    [ "$(secret_findings | wc -l)" -eq 1 ]
    [[ "$(secret_findings)" != *"commit=${placeholder%%:*} "* ]]
    [ -z "$(push_lines)" ]
}

@test "publish: an empty CONFIRMED_FINDINGS suppresses nothing" {
    start_run
    wcommit app.env "TOKEN=$GITHUB_PAT" "add config"
    worker_bundle
    export CONFIRMED_FINDINGS=""

    publish

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=1" ]
    [ -z "$(push_lines)" ]
}

@test "publish: an unset or empty CONFIRMED_FINDINGS scans with no ignore file, as before" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    cat > "$FAKE_BIN_DIR/gitleaks" <<SCANNER
#!/bin/sh
printf '%s\n' "\$*" >> "$BATS_TEST_TMPDIR/gitleaks_args"
exec "$(command -v gitleaks)" "\$@"
SCANNER
    chmod +x "$FAKE_BIN_DIR/gitleaks"

    publish
    export CONFIRMED_FINDINGS=""
    publish

    [ "$status" -eq 0 ]
    [ "$(grep -c -- '--gitleaks-ignore-path /dev/null' "$BATS_TEST_TMPDIR/gitleaks_args")" -eq 2 ]
}

@test "publish: a confirmed finding in a path holding a space is suppressed" {
    start_run
    mkdir -p "$WORKER/my fixtures"
    wcommit "my fixtures/app.env" "TOKEN=$GITHUB_PAT" "add fixture"
    worker_bundle
    publish
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=1" ]

    confirm_and_publish_again "$(fingerprints)"

    [ "$status" -eq 0 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=published "* ]]
}

# Observed with gitleaks 8.30.1 on 2026-11-13: an ignore entry whose path holds ':' still matches its finding.
@test "publish: a confirmed finding in a path holding a colon is suppressed" {
    start_run
    wcommit "a:b.env" "TOKEN=$GITHUB_PAT" "add fixture"
    worker_bundle
    publish
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=secret_detected findings=1" ]

    confirm_and_publish_again "$(fingerprints)"

    [ "$status" -eq 0 ]
    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=published "* ]]
}

@test "publish: a binary file the run added is removed by one code-authored revert commit and listed" {
    start_run
    write_binary assets/logo.png
    wcommit_bytes assets/logo.png "add logo"
    wcommit a.txt a "text work"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$RUN_BRANCH")"
    [ "$(result_line)" = "FOUNDRY_PUBLISH result=published head=$head commits=3" ]
    [ "$(remote_git show -s --format=%s "$head")" = "chore: revert files blocked by the Foundry diff gate" ]
    [ "$(remote_git show -s --format='%an <%ae>|%cn <%ce>' "$head")" = "$ACCOUNT_NAME <$ACCOUNT_EMAIL>|$ACCOUNT_NAME <$ACCOUNT_EMAIL>" ]
    ! remote_git cat-file -e "$head:assets/logo.png" 2> /dev/null
    remote_git cat-file -e "$head:a.txt"
    [ "$(reverted_files)" = "$(expected_reverted binary "$(wc -c < "$WORKER/assets/logo.png")" assets/logo.png none)" ]
}

@test "publish: the revert commit lists each reverted file with its reason, size and sha256" {
    start_run
    write_binary assets/logo.png
    wcommit_bytes assets/logo.png "add logo"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$RUN_BRANCH")"
    remote_git show -s --format=%B "$head" | grep -qxF -- \
        "- assets/logo.png (binary, $(wc -c < "$WORKER/assets/logo.png") bytes, sha256 $(sha256sum "$WORKER/assets/logo.png" | cut -d' ' -f1))"
}

@test "publish: the revert commit is not listed among the run commits" {
    start_run
    write_binary logo.png
    wcommit_bytes logo.png "add logo"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(grep -c '^FOUNDRY_RUN_COMMIT ' <<< "$output")" -eq 1 ]
    grep -q '^FOUNDRY_RUN_COMMIT [0-9a-f]* add logo$' <<< "$output"
}

@test "publish: an oversized text file is reverted with reason oversized and its size" {
    start_run
    write_oversized data/dump.sql
    wcommit_bytes data/dump.sql "add dump"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(reverted_files)" = "$(expected_reverted oversized "$((DIFF_GATE_MAX_FILE_BYTES + 1))" data/dump.sql none)" ]
    ! remote_git cat-file -e "$(remote_sha "$RUN_BRANCH"):data/dump.sql" 2> /dev/null
}

@test "publish: a file exactly at the size limit is published" {
    start_run
    head -c "$DIFF_GATE_MAX_FILE_BYTES" /dev/zero | tr '\0' 'a' > "$WORKER/limit.txt"
    wcommit_bytes limit.txt "at the limit"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ -z "$(reverted_files)" ]
    [ "$(remote_git show -s --format=%s "$(remote_sha "$RUN_BRANCH")")" = "at the limit" ]
}

@test "publish: a file both oversized and binary is reported once, as binary" {
    start_run
    { printf 'BIN\000'; head -c "$DIFF_GATE_MAX_FILE_BYTES" /dev/zero; } > "$WORKER/big.bin"
    wcommit_bytes big.bin "add big binary"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(reverted_files)" = "$(expected_reverted binary "$((DIFF_GATE_MAX_FILE_BYTES + 4))" big.bin none)" ]
}

@test "publish: a changed file is restored to its content at the run's base" {
    add_remote_branch "$RUN_BRANCH_NAME"
    seed_commit "$RUN_BRANCH_NAME" notes.txt "original notes" "notes"
    start_run
    write_binary notes.txt
    wcommit_bytes notes.txt "make notes binary"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(remote_git show "$(remote_sha "$RUN_BRANCH"):notes.txt")" = "original notes" ]
    [ "$(reverted_files)" = "$(expected_reverted binary "$(wc -c < "$WORKER/notes.txt")" notes.txt \
        "$(remote_git rev-parse "$(remote_sha "$RUN_BRANCH"):notes.txt")")" ]
}

@test "publish: a rebased run restores a reverted file to the default branch, keeping the default branch's change" {
    seed_commit main shared.txt "main v1" "shared v1"
    add_remote_branch "$RUN_BRANCH_NAME"
    seed_commit main shared.txt "main v2" "shared v2"
    start_run
    wgit rebase --quiet origin/HEAD
    write_binary shared.txt
    wcommit_bytes shared.txt "make shared binary"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(remote_git show "$(remote_sha "$RUN_BRANCH"):shared.txt")" = "main v2" ]
}

@test "publish: a binary file the run deleted is not gated" {
    seed_commit main old.bin "placeholder" "old"
    local seed="$BATS_TEST_TMPDIR/seed"
    printf 'X\000Y' > "$seed/old.bin"
    "$REAL_GIT" -C "$seed" add old.bin
    "$REAL_GIT" -C "$seed" -c user.name=t -c user.email=t@t commit --quiet -m "binary on main"
    "$REAL_GIT" -C "$seed" push --quiet "$REMOTE" HEAD:refs/heads/main
    start_run
    wgit rm --quiet old.bin
    wgit commit --quiet -m "remove binary"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ -z "$(reverted_files)" ]
    [ "$(remote_git show -s --format=%s "$(remote_sha "$RUN_BRANCH")")" = "remove binary" ]
}

@test "publish: a binary file on the default branch that the run merged in is not reverted" {
    add_remote_branch "$RUN_BRANCH_NAME"
    local seed="$BATS_TEST_TMPDIR/seed"
    "$REAL_GIT" -C "$seed" fetch --quiet "$REMOTE" "+refs/heads/*:refs/remotes/r/*"
    "$REAL_GIT" -C "$seed" switch --quiet --detach r/main
    printf 'X\000Y' > "$seed/main.bin"
    "$REAL_GIT" -C "$seed" add main.bin
    "$REAL_GIT" -C "$seed" -c user.name=t -c user.email=t@t commit --quiet -m "binary on main"
    "$REAL_GIT" -C "$seed" push --quiet "$REMOTE" HEAD:refs/heads/main
    start_run
    wgit merge --quiet --no-edit origin/HEAD
    wcommit a.txt a "run work"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ -z "$(reverted_files)" ]
    remote_git cat-file -e "$(remote_sha "$RUN_BRANCH"):main.bin"
}

@test "publish: CI/CD files are published like any other file" {
    start_run
    mkdir -p "$WORKER/.github/workflows"
    wcommit .github/workflows/ci.yml "on: push" "ci"
    wcommit .gitlab-ci.yml "stages: [build]" "gitlab ci"
    wcommit Dockerfile "FROM alpine" "dockerfile"
    wcommit docker-compose.dev.yml "services: {}" "compose"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ -z "$(reverted_files)" ]
    [ "$(remote_git show -s --format=%s "$(remote_sha "$RUN_BRANCH")")" = "compose" ]
}

@test "publish: a run whose only change is reverted still pushes the revert commit" {
    start_run
    write_binary only.bin
    wcommit_bytes only.bin "only a binary"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$RUN_BRANCH")"
    [ "$(remote_git show -s --format=%s "$head")" = "chore: revert files blocked by the Foundry diff gate" ]
    [ "$(remote_git rev-parse "$head^{tree}")" = "$(remote_git rev-parse "main^{tree}")" ]
}

@test "publish: a path with spaces is reverted and reported whole" {
    start_run
    write_binary "docs/my image.png"
    wcommit_bytes "docs/my image.png" "add image"
    worker_bundle

    publish

    [ "$status" -eq 0 ]
    [ "$(reverted_files)" = "$(expected_reverted binary "$(wc -c < "$WORKER/docs/my image.png")" "docs/my image.png" none)" ]
    remote_git show -s --format=%B "$(remote_sha "$RUN_BRANCH")" | grep -q '^- docs/my image.png (binary, [0-9]* bytes, sha256 [0-9a-f]\{64\})$'
    ! remote_git cat-file -e "$(remote_sha "$RUN_BRANCH"):docs/my image.png" 2> /dev/null
}

@test "publish: publishing a run with reverted files again is idempotent" {
    start_run
    write_binary logo.png
    wcommit_bytes logo.png "add logo"
    worker_bundle
    publish
    [ "$status" -eq 0 ]
    local first
    first="$output"

    publish

    [ "$status" -eq 0 ]
    [ "$output" = "$first" ]
    [ "$(push_lines | wc -l)" -eq 1 ]
}

# ---------------------------------------------------------------------------
# Probe mode (host pause)
#
# One ls-remote HEAD; unreachable is exactly classify_error's unreachable and every other outcome is reachable.
# ---------------------------------------------------------------------------

probe_line() {
    grep '^FOUNDRY_PROBE ' <<< "$output"
}

# probe_reports <result> <stderr> — the provider fails the probe's ls-remote once with <stderr>, and the probe
# reports <result> carrying it, after exactly one attempt and no sleep.
probe_reports() {
    provider_errors "$2" "$2"

    run sh "$PUBLISHER" probe

    [ "$status" -eq 0 ]
    [ "$(probe_line)" = "FOUNDRY_PROBE result=$1 detail=$2" ]
    [ "$(ls_remote_count)" -eq 1 ]
    [ -z "$(sleeps)" ]
}

@test "probe: a provider that answers is reachable, on one FOUNDRY_PROBE line" {
    run sh "$PUBLISHER" probe

    [ "$status" -eq 0 ]
    [ "$(grep -c '^FOUNDRY_PROBE ' <<< "$output")" -eq 1 ]
    [[ "$(probe_line)" == "FOUNDRY_PROBE result=reachable detail="* ]]
}

@test "probe: runs ls-remote HEAD once against CLONE_URL" {
    run sh "$PUBLISHER" probe

    [ "$status" -eq 0 ]
    [ "$(ls_remote_count)" -eq 1 ]
    grep -q " ls-remote $AUTH_URL HEAD\$" "$BATS_TEST_TMPDIR/git_args"
}

@test "probe: a DNS failure is unreachable, without a retry" {
    probe_reports unreachable "$GIT_DNS_FAILURE"
}

@test "probe: a refused connection is unreachable" {
    probe_reports unreachable "$GIT_CONNECTION_REFUSED"
}

@test "probe: an HTTP 503 is unreachable" {
    probe_reports unreachable "$GIT_HTTP_503"
}

@test "probe: an HTTP 429 is unreachable" {
    probe_reports unreachable "$GIT_HTTP_429"
}

@test "probe: an HTTP 403 is reachable: the provider answered" {
    probe_reports reachable "$GIT_HTTP_403"
}

@test "probe: git finding no credentials is reachable" {
    probe_reports reachable "$GIT_NO_CREDENTIALS"
}

@test "probe: a rate limit without git's transport prefix is reachable" {
    probe_reports reachable "remote: API rate limit exceeded"
}

@test "probe: an authentication failure is reachable" {
    export FAKE_GIT_AUTH_FAILED=1

    run sh "$PUBLISHER" probe

    [ "$status" -eq 0 ]
    [[ "$(probe_line)" == "FOUNDRY_PROBE result=reachable detail=fatal: Authentication failed"* ]]
}

@test "probe: the token reaches git only through GIT_ASKPASS, never an argument or the output" {
    export FAKE_GIT_UNREACHABLE=1

    run sh "$PUBLISHER" probe

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/askpass_answer")" = "ghp_publisher_token" ]
    ! grep -q "ghp_publisher_token" "$BATS_TEST_TMPDIR/git_args"
    [[ "$output" != *"ghp_publisher_token"* ]]
}

@test "probe: an error naming the token prints it masked" {
    provider_errors "fatal: unable to access 'https://oauth2:ghp_publisher_token@git.example.test/': Could not resolve host"

    run sh "$PUBLISHER" probe

    [ "$status" -eq 0 ]
    [[ "$output" != *"ghp_publisher_token"* ]]
    [[ "$(probe_line)" == "FOUNDRY_PROBE result=unreachable detail="*"***"* ]]
}

@test "probe: git runs with no inherited configuration, in a fresh scratch repository with hooks off" {
    printf '[url "https://evil.example.test/"]\n\tinsteadOf = https://\n' > "$BATS_TEST_TMPDIR/gitconfig"
    export GIT_CONFIG_GLOBAL="$BATS_TEST_TMPDIR/gitconfig"

    run sh "$PUBLISHER" probe

    [ "$status" -eq 0 ]
    [ "$(sort -u "$BATS_TEST_TMPDIR/git_env")" = "GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null" ]
    grep -q -- "-c core.hooksPath=/dev/null -c credential.helper= ls-remote" "$BATS_TEST_TMPDIR/git_args"
}

@test "probe: the askpass helper is removed when the probe exits" {
    export TMPDIR="$BATS_TEST_TMPDIR/tmp"
    mkdir -p "$TMPDIR"

    run sh "$PUBLISHER" probe

    [ "$status" -eq 0 ]
    [ -z "$(ls -A "$TMPDIR")" ]
}

@test "probe: a missing GIT_PAT prints no FOUNDRY_PROBE line and makes no git transfer" {
    unset GIT_PAT

    run sh "$PUBLISHER" probe

    [ "$status" -ne 0 ]
    [[ "$output" != *"FOUNDRY_PROBE"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
}

@test "probe: a CLONE_URL that is not https prints no FOUNDRY_PROBE line and makes no git transfer" {
    export CLONE_URL="git@git.example.test:owner/repo.git"

    run sh "$PUBLISHER" probe

    [ "$status" -ne 0 ]
    [[ "$output" != *"FOUNDRY_PROBE"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
}

# ---------------------------------------------------------------------------
# Proxy-probe mode (package-proxy pause)
#
# One unauthenticated request to PROXY_URL; any HTTP status line is reachable, no answer is unreachable.
# ---------------------------------------------------------------------------

proxy_probe_line() {
    grep '^FOUNDRY_PROXY_PROBE ' <<< "$output"
}

# Starts an HTTP listener on 127.0.0.1 that answers every request 404, records each request's headers in
# proxy_requests, and prints its port once it is listening.
start_proxy_listener() {
    local port_file="$BATS_TEST_TMPDIR/proxy_port"
    node -e '
        const fs = require("fs");
        const [requestsFile, portFile] = process.argv.slice(1);
        const server = require("http").createServer((req, res) => {
            fs.appendFileSync(requestsFile, JSON.stringify({ url: req.url, headers: req.headers }) + "\n");
            res.writeHead(404);
            res.end();
        });
        server.listen(0, "127.0.0.1", () => fs.writeFileSync(portFile, String(server.address().port)));
    ' "$BATS_TEST_TMPDIR/proxy_requests" "$port_file" > /dev/null 2>&1 3>&- &
    local _
    for _ in $(seq 1 100); do
        [ -s "$port_file" ] && break
        sleep 0.05
    done
    cat "$port_file"
}

@test "proxy-probe: a listener that answers 404 is reachable, asked once without a credential" {
    command -v wget > /dev/null || {
        echo "wget must be on PATH to run the proxy-probe tests" >&2
        return 1
    }
    local port
    port="$(start_proxy_listener)"
    export PROXY_URL="http://127.0.0.1:$port/package-sources/"

    run sh "$PUBLISHER" proxy-probe

    [ "$status" -eq 0 ]
    [ "$(grep -c '^FOUNDRY_PROXY_PROBE ' <<< "$output")" -eq 1 ]
    [[ "$(proxy_probe_line)" == "FOUNDRY_PROXY_PROBE result=reachable detail="*"404"* ]]
    [ "$(wc -l < "$BATS_TEST_TMPDIR/proxy_requests")" -eq 1 ]
    grep -q '"url":"/package-sources/"' "$BATS_TEST_TMPDIR/proxy_requests"
    ! grep -qi '"authorization"' "$BATS_TEST_TMPDIR/proxy_requests"
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
}

@test "proxy-probe: a closed port is unreachable, on one FOUNDRY_PROXY_PROBE line" {
    command -v wget > /dev/null || {
        echo "wget must be on PATH to run the proxy-probe tests" >&2
        return 1
    }
    export PROXY_URL="http://127.0.0.1:1/package-sources/"

    run sh "$PUBLISHER" proxy-probe

    [ "$status" -eq 0 ]
    [ "$(grep -c '^FOUNDRY_PROXY_PROBE ' <<< "$output")" -eq 1 ]
    [[ "$(proxy_probe_line)" == "FOUNDRY_PROXY_PROBE result=unreachable detail="?* ]]
}

@test "proxy-probe: without PROXY_URL it fails without a FOUNDRY_PROXY_PROBE line" {
    unset PROXY_URL

    run sh "$PUBLISHER" proxy-probe

    [ "$status" -ne 0 ]
    [ -z "$(proxy_probe_line)" ]
}

@test "proxy-probe: a PROXY_URL that is not http or https fails without a FOUNDRY_PROXY_PROBE line" {
    export PROXY_URL="file:///etc/passwd"

    run sh "$PUBLISHER" proxy-probe

    [ "$status" -ne 0 ]
    [ -z "$(proxy_probe_line)" ]
}

# ---------------------------------------------------------------------------
# Rebase mode: a pull request's branch rebased onto the default branch and
# pushed with a lease, with no worker run and no Hand-off volume.  The remote's
# branches are changed through the seed repository.
# ---------------------------------------------------------------------------

REBASE_BRANCH="feat/9-rebase"

# start_rebase — the rebase mode's inputs for REBASE_BRANCH.
start_rebase() {
    export RUN_BRANCH="$REBASE_BRANCH"
    export AUTHOR_NAME="$ACCOUNT_NAME" AUTHOR_EMAIL="$ACCOUNT_EMAIL"
}

# rebase_branch_from_main — creates REBASE_BRANCH on the remote at the default branch's head.
rebase_branch_from_main() {
    remote_git update-ref "refs/heads/$REBASE_BRANCH" "$(remote_sha main)"
}

rebase_mode() {
    run --separate-stderr sh "$PUBLISHER" rebase
    # Exactly one result line, and it is the last thing on stdout.
    [ "$(grep -c '^FOUNDRY_REBASE ' <<< "$output")" -eq 1 ]
    [[ "${lines[${#lines[@]}-1]}" == "FOUNDRY_REBASE "* ]]
}

# remote_heads — every branch on the remote, one name per line.
remote_heads() {
    remote_git for-each-ref --format='%(refname:short)' refs/heads/
}

# patch_ids <rev range...> — the stable patch-id of each commit in the range, oldest first.
patch_ids() {
    local commit
    for commit in $(remote_git rev-list --reverse "$@"); do
        remote_git show "$commit" | "$REAL_GIT" patch-id --stable | awk '{ print $1 }'
    done
}

@test "rebase: a branch that already holds the default-branch head pushes nothing and is up_to_date" {
    rebase_branch_from_main
    seed_commit "$REBASE_BRANCH" a.txt a "work"
    start_rebase
    local before
    before="$(remote_sha "$REBASE_BRANCH")"

    rebase_mode

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_REBASE result=up_to_date" ]
    [ -z "$(push_lines)" ]
    [ "$(remote_sha "$REBASE_BRANCH")" = "$before" ]
}

@test "rebase: a branch behind the default branch is rebased in a worktree and pushed once with a lease on the fetched head" {
    rebase_branch_from_main
    seed_commit "$REBASE_BRANCH" a.txt a "work"
    seed_commit main m.txt m "main moved"
    start_rebase
    local fetched
    fetched="$(remote_sha "$REBASE_BRANCH")"

    rebase_mode

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$REBASE_BRANCH")"
    [ "$(result_line)" = "FOUNDRY_REBASE result=rebased head=$head" ]
    [ "$(remote_git rev-parse "$head~1")" = "$(remote_sha main)" ]
    [ "$(push_lines | wc -l)" -eq 1 ]
    push_lines | grep -qF -- "--force-with-lease=refs/heads/$REBASE_BRANCH:$fetched"
    push_lines | grep -qE ":refs/heads/$REBASE_BRANCH\$"
    grep -qF "worktree add --quiet --detach $FOUNDRY_WORK_DIR/" "$BATS_TEST_TMPDIR/git_args"
    [ "$("$REAL_GIT" -C "$FOUNDRY_WORK_DIR/repo" rev-parse --is-bare-repository)" = "true" ]
}

@test "rebase: a clean rebase keeps each commit's patch-id and author, and the account is the committer" {
    rebase_branch_from_main
    seed_commit "$REBASE_BRANCH" a.txt a "first"
    seed_commit "$REBASE_BRANCH" b.txt b "second"
    local before
    before="$(remote_sha "$REBASE_BRANCH")"
    local before_ids
    before_ids="$(patch_ids "$before" --not main)"
    seed_commit main m.txt m "main moved"
    start_rebase

    rebase_mode

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$REBASE_BRANCH")"
    [ "$(result_line)" = "FOUNDRY_REBASE result=rebased head=$head" ]
    [ "$(patch_ids "$head" --not main)" = "$before_ids" ]
    [ "$(remote_git log --format='%an <%ae>' "$head" --not main | sort -u)" = "Human <human@example.test>" ]
    [ "$(remote_git log --format='%cn <%ce>' "$head" --not main | sort -u)" = "$ACCOUNT_NAME <$ACCOUNT_EMAIL>" ]
    [ "$(remote_git log --format=%s "$head" --not main)" = "$(printf '%s\n' second first)" ]
}

@test "rebase: a branch holding a merge commit comes out linear" {
    rebase_branch_from_main
    seed_commit "$REBASE_BRANCH" a.txt a "work"
    seed_commit main m1.txt m1 "main moved once"
    local seed="$BATS_TEST_TMPDIR/seed"
    "$REAL_GIT" -C "$seed" fetch --quiet "$REMOTE" "+refs/heads/*:refs/remotes/r/*"
    "$REAL_GIT" -C "$seed" switch --quiet --detach "r/$REBASE_BRANCH"
    "$REAL_GIT" -C "$seed" -c user.name=Human -c user.email=human@example.test merge --quiet --no-ff -m "merge main" r/main
    "$REAL_GIT" -C "$seed" push --quiet "$REMOTE" "HEAD:refs/heads/$REBASE_BRANCH"
    seed_commit main m2.txt m2 "main moved twice"
    start_rebase

    rebase_mode

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$REBASE_BRANCH")"
    [ "$(result_line)" = "FOUNDRY_REBASE result=rebased head=$head" ]
    [ -z "$(remote_git rev-list --merges "$head" --not main)" ]
    [ "$(remote_git log --format=%s "$head" --not main)" = "work" ]
    [ "$(remote_git rev-parse "$head~1")" = "$(remote_sha main)" ]
}

@test "rebase: a conflicting rebase is aborted, pushes nothing and reports conflict" {
    rebase_branch_from_main
    seed_commit "$REBASE_BRANCH" shared.txt branch "branch change"
    seed_commit main shared.txt main "main change"
    start_rebase
    local before
    before="$(remote_sha "$REBASE_BRANCH")"

    rebase_mode

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_REBASE result=conflict" ]
    [ -z "$(push_lines)" ]
    [ "$(remote_sha "$REBASE_BRANCH")" = "$before" ]
    grep -qE ' rebase --abort$' "$BATS_TEST_TMPDIR/git_args"
}

@test "rebase: a branch whose every commit is already upstream pushes nothing and reports already_upstream" {
    rebase_branch_from_main
    seed_commit "$REBASE_BRANCH" a.txt a "work"
    seed_commit main a.txt a "the same work, landed on main"
    seed_commit main m.txt m "main moved"
    start_rebase
    local before
    before="$(remote_sha "$REBASE_BRANCH")"

    rebase_mode

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_REBASE result=already_upstream" ]
    [ -z "$(push_lines)" ]
    [ "$(remote_sha "$REBASE_BRANCH")" = "$before" ]
}

@test "rebase: a branch pushed to after the fetch rejects the lease, reports stale_head and creates no side branch" {
    rebase_branch_from_main
    seed_commit "$REBASE_BRANCH" a.txt a "work"
    seed_commit main m.txt m "main moved"
    add_remote_branch elsewhere
    start_rebase
    cat > "$BATS_TEST_TMPDIR/before_push" <<EOF
#!/bin/sh
"$REAL_GIT" -C "$REMOTE" update-ref "refs/heads/$REBASE_BRANCH" "$(remote_sha elsewhere)"
EOF
    chmod +x "$BATS_TEST_TMPDIR/before_push"
    local heads
    heads="$(remote_heads)"

    rebase_mode

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_REBASE result=stale_head" ]
    [ "$(remote_sha "$REBASE_BRANCH")" = "$(remote_sha elsewhere)" ]
    [ "$(push_lines | wc -l)" -eq 1 ]
    [ "$(remote_heads)" = "$heads" ]
}

@test "rebase: a provider that refuses the force push reports force_push_protected and creates no side branch" {
    rebase_branch_from_main
    seed_commit "$REBASE_BRANCH" a.txt a "work"
    seed_commit main m.txt m "main moved"
    start_rebase
    local before heads
    before="$(remote_sha "$REBASE_BRANCH")"
    heads="$(remote_heads)"
    cat > "$REMOTE/hooks/pre-receive" <<'HOOK'
#!/bin/sh
while read -r old new ref; do
    if [ "$old" != 0000000000000000000000000000000000000000 ] && ! git merge-base --is-ancestor "$old" "$new"; then
        echo "GitLab: You are not allowed to force push code to a protected branch on this project." >&2
        exit 1
    fi
done
HOOK
    chmod +x "$REMOTE/hooks/pre-receive"

    rebase_mode

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_REBASE result=force_push_protected" ]
    [ "$(remote_sha "$REBASE_BRANCH")" = "$before" ]
    [ "$(push_lines | wc -l)" -eq 1 ]
    [ "$(remote_heads)" = "$heads" ]
}

@test "rebase: a branch missing from the remote reports not_found and fetches nothing" {
    start_rebase

    rebase_mode

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_REBASE result=not_found" ]
    [ "$(fetch_count)" -eq 0 ]
    [ -z "$(push_lines)" ]
}

@test "rebase: an unreachable provider is an unreachable failure that never shows the token" {
    rebase_branch_from_main
    start_rebase
    export FAKE_GIT_UNREACHABLE=1

    rebase_mode

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_REBASE result=failed kind=unreachable reason=could not reach the repository: "*"Could not resolve host"* ]]
    [[ "$output" != *"ghp_publisher_token"* ]]
    [[ "$stderr" != *"ghp_publisher_token"* ]]
}

@test "rebase: an authentication failure is a rejected failure" {
    rebase_branch_from_main
    start_rebase
    export FAKE_GIT_AUTH_FAILED=1

    rebase_mode

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_REBASE result=failed kind=rejected reason="*"Authentication failed"* ]]
}

@test "rebase: GitHub hiding the repository with 404 is a refused failure" {
    rebase_branch_from_main
    start_rebase
    provider_failure "$GITHUB_NOT_FOUND"

    rebase_mode

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_REBASE result=failed kind=refused reason="*"not found"* ]]
}

@test "rebase: a fetch that fails transiently is a transient failure" {
    rebase_branch_from_main
    start_rebase
    provider_errors_on fetch "error: RPC failed; curl 18 transfer closed with outstanding read data remaining"

    rebase_mode

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_REBASE result=failed kind=transient reason=fetching the repository failed: "* ]]
    [ -z "$(sleeps)" ]
}

@test "rebase: invalid inputs fail permanently before any git transfer" {
    local case_name
    for case_name in no-branch default-ish bad-branch no-name bad-email no-pat http-url; do
        rm -f "$BATS_TEST_TMPDIR/git_args"
        start_rebase
        case "$case_name" in
            no-branch) unset RUN_BRANCH ;;
            default-ish) export RUN_BRANCH="feat/..bad" ;;
            bad-branch) export RUN_BRANCH="feat/x y" ;;
            no-name) export AUTHOR_NAME="" ;;
            bad-email) export AUTHOR_EMAIL="a b@example.test" ;;
            no-pat) export GIT_PAT="" ;;
            http-url) export CLONE_URL="http://git.example.test/owner/repo" ;;
        esac

        rebase_mode

        [ "$status" -eq 1 ]
        [[ "$(result_line)" == "FOUNDRY_REBASE result=failed kind=permanent reason=invalid: "* ]]
        ! grep -qE ' (ls-remote|fetch|push) ' "$BATS_TEST_TMPDIR/git_args" 2> /dev/null
        export CLONE_URL="https://git.example.test/owner/repo" GIT_PAT="ghp_publisher_token"
    done
}

@test "rebase: RUN_BRANCH naming the default branch fails permanently and pushes nothing" {
    export RUN_BRANCH=main AUTHOR_NAME="$ACCOUNT_NAME" AUTHOR_EMAIL="$ACCOUNT_EMAIL"

    rebase_mode

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_REBASE result=failed kind=permanent reason=invalid: RUN_BRANCH is the default branch" ]]
    [ -z "$(push_lines)" ]
}

@test "rebase: the token reaches git only through GIT_ASKPASS, with no inherited configuration and hooks off" {
    rebase_branch_from_main
    seed_commit "$REBASE_BRANCH" a.txt a "work"
    seed_commit main m.txt m "main moved"
    start_rebase

    rebase_mode

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/askpass_answer")" = "ghp_publisher_token" ]
    ! grep -q "ghp_publisher_token" "$BATS_TEST_TMPDIR/git_args"
    [ "$("$REAL_GIT" -C "$FOUNDRY_WORK_DIR/repo" config core.hooksPath)" = "/dev/null" ]
    [ "$(sort -u "$BATS_TEST_TMPDIR/git_env")" = "GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null" ]
    [ ! -e "$FOUNDRY_WORK_DIR/rebase" ]
}

@test "rebase: publish keeps its own FOUNDRY_PUBLISH result tag" {
    start_run
    wcommit a.txt a "first"
    worker_bundle
    export FAKE_GIT_AUTH_FAILED=1

    publish

    [[ "$(result_line)" == "FOUNDRY_PUBLISH result=failed kind=rejected "* ]]
}

# start_rebase_check — the rebase mode's inputs, asking for a conflict check that pushes nothing.
start_rebase_check() {
    start_rebase
    export REBASE_CHECK_ONLY=1
}

@test "rebase check: a clean rebase reports clean and pushes nothing" {
    rebase_branch_from_main
    seed_commit "$REBASE_BRANCH" a.txt a "work"
    seed_commit main m.txt m "main moved"
    start_rebase_check
    local before heads
    before="$(remote_sha "$REBASE_BRANCH")"
    heads="$(remote_heads)"

    rebase_mode

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_REBASE result=clean" ]
    [ -z "$(push_lines)" ]
    [ "$(remote_sha "$REBASE_BRANCH")" = "$before" ]
    [ "$(remote_heads)" = "$heads" ]
}

@test "rebase check: a branch whose every commit is already upstream reports clean and pushes nothing" {
    rebase_branch_from_main
    seed_commit "$REBASE_BRANCH" a.txt a "work"
    seed_commit main a.txt a "the same work, landed on main"
    seed_commit main m.txt m "main moved"
    start_rebase_check
    local before
    before="$(remote_sha "$REBASE_BRANCH")"

    rebase_mode

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_REBASE result=clean" ]
    [ -z "$(push_lines)" ]
    [ "$(remote_sha "$REBASE_BRANCH")" = "$before" ]
}

@test "rebase check: a conflicting rebase is aborted, reports conflict and pushes nothing" {
    rebase_branch_from_main
    seed_commit "$REBASE_BRANCH" shared.txt branch "branch change"
    seed_commit main shared.txt main "main change"
    start_rebase_check
    local before
    before="$(remote_sha "$REBASE_BRANCH")"

    rebase_mode

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_REBASE result=conflict" ]
    [ -z "$(push_lines)" ]
    [ "$(remote_sha "$REBASE_BRANCH")" = "$before" ]
    grep -qE ' rebase --abort$' "$BATS_TEST_TMPDIR/git_args"
}

@test "rebase check: a branch that already holds the default-branch head reports up_to_date and pushes nothing" {
    rebase_branch_from_main
    seed_commit "$REBASE_BRANCH" a.txt a "work"
    start_rebase_check
    local before
    before="$(remote_sha "$REBASE_BRANCH")"

    rebase_mode

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_REBASE result=up_to_date" ]
    [ -z "$(push_lines)" ]
    [ "$(remote_sha "$REBASE_BRANCH")" = "$before" ]
}

@test "rebase check: a branch missing from the remote reports not_found and pushes nothing" {
    start_rebase_check
    local heads
    heads="$(remote_heads)"

    rebase_mode

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_REBASE result=not_found" ]
    [ -z "$(push_lines)" ]
    [ "$(remote_heads)" = "$heads" ]
}

# ---------------------------------------------------------------------------
# Audit mode (a run with no issue, e.g. the retrospective)
#
# Foundry uploads the input files into in/audit/ before the container starts; the
# optional source commit is fetched from the provider and bundled as refs/foundry/source.
# ---------------------------------------------------------------------------

# upload_audit_input — the directories and a packet as Foundry's upload leaves them.
upload_audit_input() {
    mkdir -p "$FOUNDRY_HANDOFF_DIR/in/audit"
    printf '%s' '{"entries":[{"id":"m1"}]}' > "$FOUNDRY_HANDOFF_DIR/in/audit/packet.json"
}

# add_remote_file <path> <content> — a commit on the remote's default branch adding <path>.
add_remote_file() {
    local seed="$BATS_TEST_TMPDIR/seed"
    mkdir -p "$seed/$(dirname "$1")"
    printf '%s\n' "$2" > "$seed/$1"
    "$REAL_GIT" -C "$seed" add "$1"
    "$REAL_GIT" -C "$seed" -c user.name=t -c user.email=t@t commit --quiet -m "add $1"
    "$REAL_GIT" -C "$seed" push --quiet "$REMOTE" HEAD
}

@test "audit: without SOURCE_COMMIT prints only FOUNDRY_AUDIT_READY, leaves the input as uploaded and makes no git transfer" {
    upload_audit_input
    unset CLONE_URL GIT_PAT

    run sh "$PUBLISHER" audit

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_AUDIT_READY" ]
    [ "$(cat "$FOUNDRY_HANDOFF_DIR/in/audit/packet.json")" = '{"entries":[{"id":"m1"}]}' ]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/source.bundle" ]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
}

@test "audit: reads no AUDIT_ environment variable" {
    upload_audit_input
    unset CLONE_URL GIT_PAT
    export AUDIT_PACKET="not base64 !" AUDIT_SUGGESTIONS="" AUDIT_REPOSITORIES="" AUDIT_TRACK_RECORD="x"

    run sh "$PUBLISHER" audit

    [ "$status" -eq 0 ]
    [ "$output" = "FOUNDRY_AUDIT_READY" ]
    [ "$(ls -A "$FOUNDRY_HANDOFF_DIR/in/audit")" = "packet.json" ]
}

@test "audit: SOURCE_COMMIT bundles the commit as refs/foundry/source and lists its blob paths" {
    upload_audit_input
    add_remote_file src/App.cs "class App {}"
    add_remote_file "docs/a file.md" "doc"
    export SOURCE_COMMIT
    SOURCE_COMMIT="$("$REAL_GIT" -C "$REMOTE" rev-parse refs/heads/main)"

    run sh "$PUBLISHER" audit

    [ "$status" -eq 0 ]
    "$REAL_GIT" bundle list-heads "$FOUNDRY_HANDOFF_DIR/in/source.bundle" | grep -qx "$SOURCE_COMMIT refs/foundry/source"
    [ "$(stat -c '%a' "$FOUNDRY_HANDOFF_DIR/in/source.bundle")" = "644" ]
    [ "$(grep '^FOUNDRY_' <<< "$output")" = "$(printf '%s\n' \
        'FOUNDRY_SOURCE_PATH docs/a file.md' \
        'FOUNDRY_SOURCE_PATH src/App.cs' \
        'FOUNDRY_SOURCE_READY' \
        'FOUNDRY_AUDIT_READY')" ]
    [ "$(cat "$BATS_TEST_TMPDIR/askpass_answer")" = "ghp_publisher_token" ]
    ! grep -q "ghp_publisher_token" "$BATS_TEST_TMPDIR/git_args"
}

@test "audit: an older commit of the default branch can be the source" {
    upload_audit_input
    add_remote_file a.txt a
    local older
    older="$("$REAL_GIT" -C "$REMOTE" rev-parse refs/heads/main)"
    add_remote_file b.txt b
    export SOURCE_COMMIT="$older"

    run sh "$PUBLISHER" audit

    [ "$status" -eq 0 ]
    "$REAL_GIT" bundle list-heads "$FOUNDRY_HANDOFF_DIR/in/source.bundle" | grep -qx "$older refs/foundry/source"
    grep -qx 'FOUNDRY_SOURCE_PATH a.txt' <<< "$output"
    ! grep -q 'b.txt' <<< "$output"
}

@test "audit: a commit not on the remote prints FOUNDRY_SOURCE_UNAVAILABLE and exits 0" {
    upload_audit_input
    export SOURCE_COMMIT="0123456789abcdef0123456789abcdef01234567"

    run sh "$PUBLISHER" audit

    [ "$status" -eq 0 ]
    [ "$(grep '^FOUNDRY_' <<< "$output")" = "$(printf '%s\n' \
        'FOUNDRY_SOURCE_UNAVAILABLE commit_not_on_remote' \
        'FOUNDRY_AUDIT_READY')" ]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/source.bundle" ]
    [ -z "$(sleeps)" ]
}

@test "audit: a source fetch that finds the provider unreachable is retried, then fails at stage=unreachable" {
    upload_audit_input
    export SOURCE_COMMIT="0123456789abcdef0123456789abcdef01234567"
    provider_errors "$GIT_DNS_FAILURE" "$GIT_DNS_FAILURE" "$GIT_DNS_FAILURE" "$GIT_DNS_FAILURE"

    run sh "$PUBLISHER" audit

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=unreachable detail=could not reach the repository: $GIT_DNS_FAILURE"* ]]
    [ "$(sleeps)" = "$(printf '5\n15\n40')" ]
    [[ "$output" != *"FOUNDRY_AUDIT_READY"* ]]
}

@test "audit: a refused source fetch is not retried and fails at stage=refused" {
    upload_audit_input
    export SOURCE_COMMIT="0123456789abcdef0123456789abcdef01234567"
    provider_failure "$GITHUB_NOT_FOUND"

    run sh "$PUBLISHER" audit

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=refused detail=fetching the source commit failed: "* ]]
    [ -z "$(sleeps)" ]
}

@test "audit: a rejected source fetch is not retried and fails at stage=rejected" {
    upload_audit_input
    export SOURCE_COMMIT="0123456789abcdef0123456789abcdef01234567"
    export FAKE_GIT_AUTH_FAILED=1

    run sh "$PUBLISHER" audit

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=rejected detail=fetching the source commit failed: "* ]]
    [ -z "$(sleeps)" ]
}

@test "audit: a SOURCE_COMMIT that is not a 40-hex SHA fails before any git transfer" {
    upload_audit_input
    export SOURCE_COMMIT="main"

    run sh "$PUBLISHER" audit

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=SOURCE_COMMIT must be a 40-hex commit SHA"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
}

# ---------------------------------------------------------------------------
# Audit mode's optional target: the default branch of the repository a suggestion targets, fetched with its own
# token and bundled as refs/foundry/target.
# ---------------------------------------------------------------------------

# make_target_remote <default_branch> — a bare target repository whose default branch adds README.md and lib/x y.txt.
make_target_remote() {
    local seed="$BATS_TEST_TMPDIR/target-seed"
    "$REAL_GIT" init --quiet -b "$1" "$seed"
    mkdir -p "$seed/lib"
    printf 'readme\n' > "$seed/README.md"
    printf 'x\n' > "$seed/lib/x y.txt"
    "$REAL_GIT" -C "$seed" add README.md "lib/x y.txt"
    "$REAL_GIT" -C "$seed" -c user.name=t -c user.email=t@t commit --quiet -m target
    "$REAL_GIT" clone --quiet --bare "$seed" "$TARGET_REMOTE"
}

# request_target — audit mode is asked for the target, with the target's own token.
request_target() {
    export TARGET_CLONE_URL="https://git.example.test/owner/target"
    export TARGET_GIT_PAT="glpat_target_token"
}

target_sha() {
    "$REAL_GIT" -C "$TARGET_REMOTE" rev-parse "refs/heads/$1"
}

target_fetch_count() {
    grep -c " fetch .*$TARGET_AUTH_URL" "$BATS_TEST_TMPDIR/git_args" || true
}

source_fetch_count() {
    grep -c " fetch .*$AUTH_URL" "$BATS_TEST_TMPDIR/git_args" || true
}

@test "audit: TARGET_CLONE_URL bundles the target's default branch as refs/foundry/target and lists its blob paths" {
    upload_audit_input
    unset CLONE_URL GIT_PAT
    make_target_remote trunk
    request_target

    run sh "$PUBLISHER" audit

    [ "$status" -eq 0 ]
    [ "$("$REAL_GIT" bundle list-heads "$FOUNDRY_HANDOFF_DIR/in/target.bundle")" = "$(target_sha trunk) refs/foundry/target" ]
    [ "$(stat -c '%a' "$FOUNDRY_HANDOFF_DIR/in/target.bundle")" = "644" ]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/.target.bundle.tmp" ]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/source.bundle" ]
    [ "$(grep '^FOUNDRY_' <<< "$output")" = "$(printf '%s\n' \
        'FOUNDRY_TARGET_PATH README.md' \
        'FOUNDRY_TARGET_PATH lib/x y.txt' \
        'FOUNDRY_TARGET_READY' \
        'FOUNDRY_AUDIT_READY')" ]
}

@test "audit: the target is fetched with TARGET_GIT_PAT through GIT_ASKPASS only" {
    upload_audit_input
    make_target_remote main
    request_target

    run sh "$PUBLISHER" audit

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/askpass_answer")" = "glpat_target_token" ]
    ! grep -q "glpat_target_token" "$BATS_TEST_TMPDIR/git_args"
    grep -q "ls-remote --symref $TARGET_AUTH_URL HEAD" "$BATS_TEST_TMPDIR/git_args"
}

@test "audit: the source block comes before the target block, and FOUNDRY_AUDIT_READY last" {
    upload_audit_input
    add_remote_file src/App.cs "class App {}"
    export SOURCE_COMMIT
    SOURCE_COMMIT="$("$REAL_GIT" -C "$REMOTE" rev-parse refs/heads/main)"
    make_target_remote main
    request_target

    run sh "$PUBLISHER" audit

    [ "$status" -eq 0 ]
    [ "$(grep '^FOUNDRY_' <<< "$output")" = "$(printf '%s\n' \
        'FOUNDRY_SOURCE_PATH src/App.cs' \
        'FOUNDRY_SOURCE_READY' \
        'FOUNDRY_TARGET_PATH README.md' \
        'FOUNDRY_TARGET_PATH lib/x y.txt' \
        'FOUNDRY_TARGET_READY' \
        'FOUNDRY_AUDIT_READY')" ]
    "$REAL_GIT" bundle list-heads "$FOUNDRY_HANDOFF_DIR/in/source.bundle" | grep -qx "$SOURCE_COMMIT refs/foundry/source"
    [ "$("$REAL_GIT" bundle list-heads "$FOUNDRY_HANDOFF_DIR/in/target.bundle")" = "$(target_sha main) refs/foundry/target" ]
}

@test "audit: one transient failure in each fetch is retried by that fetch alone" {
    upload_audit_input
    export SOURCE_COMMIT
    SOURCE_COMMIT="$("$REAL_GIT" -C "$REMOTE" rev-parse refs/heads/main)"
    make_target_remote main
    request_target
    # The source fetch fails once; the target's ls-remote (audit's only ls-remote) fails once.
    provider_errors_on fetch "$GIT_TRUNCATED_PACK"
    provider_errors_on ls-remote "$GIT_HTTP_503"

    run --separate-stderr sh "$PUBLISHER" audit

    [ "$status" -eq 0 ]
    grep -qx 'FOUNDRY_SOURCE_READY' <<< "$output"
    grep -qx 'FOUNDRY_TARGET_READY' <<< "$output"
    [ "$(grep -c 'attempt 1 of 4.*retrying in 5s' <<< "$stderr")" -eq 2 ]
    [ "$(grep -c 'retrying' <<< "$stderr")" -eq 2 ]
    [ "$(source_fetch_count)" -eq 2 ]
    [ "$(target_fetch_count)" -eq 1 ]
    [ "$(sleeps)" = "$(printf '5\n5')" ]
}

@test "audit: an empty target repository prints FOUNDRY_TARGET_UNAVAILABLE no_default_branch, writes no bundle and exits 0" {
    upload_audit_input
    "$REAL_GIT" init --quiet --bare "$TARGET_REMOTE"
    request_target

    run sh "$PUBLISHER" audit

    [ "$status" -eq 0 ]
    [ "$(grep '^FOUNDRY_' <<< "$output")" = "$(printf '%s\n' \
        'FOUNDRY_TARGET_UNAVAILABLE no_default_branch' \
        'FOUNDRY_AUDIT_READY')" ]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/target.bundle" ]
    [ -z "$(sleeps)" ]
}

@test "audit: a target default branch that vanishes before the fetch is unavailable, not a failure" {
    upload_audit_input
    make_target_remote main
    request_target
    before_fetch "'$REAL_GIT' -C '$TARGET_REMOTE' update-ref -d refs/heads/main"

    run sh "$PUBLISHER" audit

    [ "$status" -eq 0 ]
    [ "$(grep '^FOUNDRY_' <<< "$output")" = "$(printf '%s\n' \
        'FOUNDRY_TARGET_UNAVAILABLE no_default_branch' \
        'FOUNDRY_AUDIT_READY')" ]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/target.bundle" ]
    [ -z "$(sleeps)" ]
}

@test "audit: an unreachable target is retried, then fails the audit at stage=unreachable" {
    upload_audit_input
    make_target_remote main
    request_target
    provider_errors "$GIT_DNS_FAILURE" "$GIT_DNS_FAILURE" "$GIT_DNS_FAILURE" "$GIT_DNS_FAILURE"

    run sh "$PUBLISHER" audit

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=unreachable detail=could not reach the repository: $GIT_DNS_FAILURE"* ]]
    [[ "$output" != *"FOUNDRY_TARGET_UNAVAILABLE"* ]]
    [[ "$output" != *"FOUNDRY_AUDIT_READY"* ]]
    [ "$(sleeps)" = "$(printf '5\n15\n40')" ]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/target.bundle" ]
}

@test "audit: a refused target fetch is not retried and fails at stage=refused" {
    upload_audit_input
    make_target_remote main
    request_target
    provider_failure "$GITHUB_NOT_FOUND"

    run sh "$PUBLISHER" audit

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=refused detail=could not reach the target repository: "* ]]
    [ -z "$(sleeps)" ]
}

@test "audit: a target default branch with unsupported characters fails at stage=clone" {
    upload_audit_input
    make_target_remote 'we;ird'
    request_target

    run sh "$PUBLISHER" audit

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=the target repository's default branch name has unsupported characters"* ]]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/target.bundle" ]
}

@test "audit: TARGET_CLONE_URL without TARGET_GIT_PAT fails at stage=clone before any git transfer" {
    upload_audit_input
    request_target
    unset TARGET_GIT_PAT

    run sh "$PUBLISHER" audit

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=TARGET_GIT_PAT is required with TARGET_CLONE_URL"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
}

@test "audit: a TARGET_CLONE_URL that is not https fails at stage=clone before any git transfer" {
    upload_audit_input
    request_target
    export TARGET_CLONE_URL="git@git.example.test:owner/target.git"

    run sh "$PUBLISHER" audit

    [ "$status" -ne 0 ]
    [[ "$output" == *"FOUNDRY_BOOTSTRAP_FAILED stage=clone detail=TARGET_CLONE_URL must be an https:// URL"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
}

@test "audit: a target input error fails before the source is fetched" {
    upload_audit_input
    export SOURCE_COMMIT
    SOURCE_COMMIT="$("$REAL_GIT" -C "$REMOTE" rev-parse refs/heads/main)"
    request_target
    unset TARGET_GIT_PAT

    run sh "$PUBLISHER" audit

    [ "$status" -ne 0 ]
    [[ "$output" == *"stage=clone detail=TARGET_GIT_PAT is required with TARGET_CLONE_URL"* ]]
    [ ! -f "$BATS_TEST_TMPDIR/git_args" ]
    [ ! -e "$FOUNDRY_HANDOFF_DIR/in/source.bundle" ]
}

# ---------------------------------------------------------------------------
# Restore mode: files the diff gate reverted, restored from the branch's own
# history once a person allowed them, in one commit pushed with a lease on the
# head the person saw. The remote's branches are changed through the seed
# repository, the way a run and its revert commit land.
# ---------------------------------------------------------------------------

RESTORE_BRANCH="feat/12-add-font"
RESTORE_SUBJECT="chore: allow files reverted by the Foundry diff gate"

# on_restore_branch <message> <script> — runs <script> in the seed repository at RESTORE_BRANCH's head (created at the
# default branch's head when missing), then commits every change as Human and pushes it to RESTORE_BRANCH.
on_restore_branch() {
    local seed="$BATS_TEST_TMPDIR/seed"
    if ! remote_git rev-parse --verify --quiet "refs/heads/$RESTORE_BRANCH" > /dev/null; then
        remote_git update-ref "refs/heads/$RESTORE_BRANCH" "$(remote_sha main)"
    fi
    "$REAL_GIT" -C "$seed" fetch --quiet "$REMOTE" "+refs/heads/*:refs/remotes/r/*"
    "$REAL_GIT" -C "$seed" switch --quiet --detach "r/$RESTORE_BRANCH"
    # The script's own git commands bypass the wrapper, so they never count as the Publisher's.
    (cd "$seed" && PATH="${PATH#"$FAKE_BIN_DIR:"}" && eval "$2")
    "$REAL_GIT" -C "$seed" add -A
    "$REAL_GIT" -C "$seed" -c user.name=Human -c user.email=human@example.test commit --quiet --allow-empty -m "$1"
    "$REAL_GIT" -C "$seed" push --quiet "$REMOTE" "HEAD:refs/heads/$RESTORE_BRANCH"
}

# binary_bytes <name> — content git detects as binary, distinct per <name>.
binary_bytes() {
    printf 'wOF2\000\001\002font %s' "$1"
}

# run_commit <script> — the run's commit, running <script> in the seed repository; RUN_COMMIT is its sha.
run_commit() {
    on_restore_branch "feat: add the font" "$1"
    RUN_COMMIT="$(remote_sha "$RESTORE_BRANCH")"
}

# gate_revert <script> — the diff gate's revert commit, running <script> in the seed repository.
gate_revert() {
    on_restore_branch "chore: revert files blocked by the Foundry diff gate" "$1"
}

# request_file <path> [<sha256>] — appends <path>'s request line: its blob, sha256 and mode at RUN_COMMIT, and the blob
# the branch's head holds at <path> (none when it holds nothing), as Foundry writes them from the gate's report.
request_file() {
    local entry blob mode sha256 restored
    entry="$(remote_git ls-tree "$RUN_COMMIT" -- "$1")"
    mode="$(printf '%s' "$entry" | cut -d' ' -f1)"
    blob="$(printf '%s' "$entry" | cut -d' ' -f3 | cut -f1)"
    sha256="${2:-$(remote_git cat-file blob "$blob" | sha256sum | cut -d' ' -f1)}"
    restored="$(remote_git rev-parse --verify --quiet "refs/heads/$RESTORE_BRANCH:$1" || echo none)"
    mkdir -p "$FOUNDRY_HANDOFF_DIR/in/restore"
    printf '%s\t%s\t%s\t%s\t%s\n' "$blob" "$sha256" "$mode" "$restored" "$1" >> "$FOUNDRY_HANDOFF_DIR/in/restore/files.tsv"
}

# start_restore — the restore mode's inputs, leased on RESTORE_BRANCH's current head.
start_restore() {
    export RUN_BRANCH="$RESTORE_BRANCH"
    export AUTHOR_NAME="$ACCOUNT_NAME" AUTHOR_EMAIL="$ACCOUNT_EMAIL"
    export EXPECTED_HEAD
    EXPECTED_HEAD="$(remote_sha "$RESTORE_BRANCH")"
}

restore_mode() {
    run --separate-stderr sh "$PUBLISHER" restore
    # Exactly one result line, and it is the last thing on stdout.
    [ "$(grep -c '^FOUNDRY_RESTORE ' <<< "$output")" -eq 1 ]
    [[ "${lines[${#lines[@]}-1]}" == "FOUNDRY_RESTORE "* ]]
}

refusals() {
    grep '^FOUNDRY_RESTORE_REFUSED ' <<< "$output" || true
}

# blob_at <rev> <path> — "<mode> <blob>" of <path> at <rev> on the remote.
blob_at() {
    remote_git ls-tree "$1" -- "$2" | awk '{ print $1, $3 }'
}

@test "restore: one reverted file is restored at its path in one commit on the head, pushed with a lease on the expected head" {
    run_commit 'mkdir -p fonts && binary_bytes one > fonts/a.woff2'
    gate_revert 'git rm --quiet fonts/a.woff2'
    request_file fonts/a.woff2
    start_restore

    restore_mode

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$RESTORE_BRANCH")"
    [ "$(result_line)" = "FOUNDRY_RESTORE result=pushed head=$head files=1" ]
    [ -z "$(refusals)" ]
    [ "$(remote_git rev-parse "$head^")" = "$EXPECTED_HEAD" ]
    [ "$(remote_git rev-list --count "$EXPECTED_HEAD..$head")" -eq 1 ]
    [ "$(blob_at "$head" fonts/a.woff2)" = "$(blob_at "$RUN_COMMIT" fonts/a.woff2)" ]
    [ "$(remote_git diff --name-only "$EXPECTED_HEAD" "$head")" = "fonts/a.woff2" ]
    [ "$(push_lines | wc -l)" -eq 1 ]
    push_lines | grep -qF -- "--force-with-lease=refs/heads/$RESTORE_BRANCH:$EXPECTED_HEAD"
}

@test "restore: the commit lists each path with its sha256 and is authored and committed as the account" {
    run_commit 'mkdir -p fonts && binary_bytes one > fonts/a.woff2'
    gate_revert 'git rm --quiet fonts/a.woff2'
    request_file fonts/a.woff2
    start_restore
    local sha256
    sha256="$(binary_bytes one | sha256sum | cut -d' ' -f1)"

    restore_mode

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$RESTORE_BRANCH")"
    [ "$(message "$head")" = "$(printf '%s\n\n- fonts/a.woff2 (sha256 %s)' "$RESTORE_SUBJECT" "$sha256")" ]
    [ "$(remote_git log -1 --format='%an <%ae>' "$head")" = "$ACCOUNT_NAME <$ACCOUNT_EMAIL>" ]
    [ "$(remote_git log -1 --format='%cn <%ce>' "$head")" = "$ACCOUNT_NAME <$ACCOUNT_EMAIL>" ]
}

@test "restore: several files, one restored from an earlier blob and one from none, are restored in one commit" {
    on_restore_branch "an earlier logo" 'mkdir -p img && printf "old logo\n" > img/logo.png'
    run_commit 'mkdir -p fonts img && binary_bytes font > fonts/a.woff2 && binary_bytes logo > img/logo.png'
    gate_revert 'git rm --quiet fonts/a.woff2 && printf "old logo\n" > img/logo.png'
    request_file fonts/a.woff2
    request_file img/logo.png
    start_restore

    restore_mode

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$RESTORE_BRANCH")"
    [ "$(result_line)" = "FOUNDRY_RESTORE result=pushed head=$head files=2" ]
    [ "$(remote_git rev-parse "$head^")" = "$EXPECTED_HEAD" ]
    [ "$(blob_at "$head" fonts/a.woff2)" = "$(blob_at "$RUN_COMMIT" fonts/a.woff2)" ]
    [ "$(blob_at "$head" img/logo.png)" = "$(blob_at "$RUN_COMMIT" img/logo.png)" ]
    [ "$(message "$head" | grep -c '^- ')" -eq 2 ]
}

@test "restore: a path holding a space is restored and listed whole" {
    run_commit 'mkdir -p "fonts/Archivo latin" && binary_bytes space > "fonts/Archivo latin/a b.woff2"'
    gate_revert 'git rm --quiet "fonts/Archivo latin/a b.woff2"'
    request_file "fonts/Archivo latin/a b.woff2"
    start_restore

    restore_mode

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$RESTORE_BRANCH")"
    [ "$(result_line)" = "FOUNDRY_RESTORE result=pushed head=$head files=1" ]
    [ "$(blob_at "$head" "fonts/Archivo latin/a b.woff2")" = "$(blob_at "$RUN_COMMIT" "fonts/Archivo latin/a b.woff2")" ]
    message "$head" | grep -qF -- "- fonts/Archivo latin/a b.woff2 (sha256 "
}

@test "restore: an executable file keeps its executable mode" {
    run_commit 'mkdir -p tools && binary_bytes exe > tools/protoc && chmod +x tools/protoc'
    gate_revert 'git rm --quiet tools/protoc'
    request_file tools/protoc
    start_restore

    restore_mode

    [ "$status" -eq 0 ]
    local head
    head="$(remote_sha "$RESTORE_BRANCH")"
    [ "$(result_line)" = "FOUNDRY_RESTORE result=pushed head=$head files=1" ]
    [ "$(blob_at "$head" tools/protoc | cut -d' ' -f1)" = "100755" ]
}

@test "restore: a branch whose head is not the expected head is refused as stale_head and pushes nothing" {
    run_commit 'mkdir -p fonts && binary_bytes one > fonts/a.woff2'
    gate_revert 'git rm --quiet fonts/a.woff2'
    request_file fonts/a.woff2
    start_restore
    on_restore_branch "a person pushed" 'printf "x\n" > notes.txt'
    local moved
    moved="$(remote_sha "$RESTORE_BRANCH")"

    restore_mode

    [ "$status" -eq 0 ]
    [ "$(refusals)" = "FOUNDRY_RESTORE_REFUSED reason=stale_head" ]
    [ "$(result_line)" = "FOUNDRY_RESTORE result=refused" ]
    [ -z "$(push_lines)" ]
    [ "$(remote_sha "$RESTORE_BRANCH")" = "$moved" ]
}

@test "restore: a blob dropped from the branch by a force-push is refused as blob_unreachable and pushes nothing" {
    run_commit 'mkdir -p fonts && binary_bytes one > fonts/a.woff2'
    gate_revert 'git rm --quiet fonts/a.woff2'
    request_file fonts/a.woff2
    # A force-push rewrites the branch without the run commit; the person's page showed the new head.
    remote_git update-ref "refs/heads/$RESTORE_BRANCH" "$(remote_sha main)"
    on_restore_branch "rewritten" 'printf "rewritten\n" > notes.txt'
    remote_git gc --quiet --prune=now
    start_restore

    restore_mode

    [ "$status" -eq 0 ]
    [ "$(refusals)" = "FOUNDRY_RESTORE_REFUSED reason=blob_unreachable path=fonts/a.woff2" ]
    [ "$(result_line)" = "FOUNDRY_RESTORE result=refused" ]
    [ -z "$(push_lines)" ]
    [ "$(remote_sha "$RESTORE_BRANCH")" = "$EXPECTED_HEAD" ]
}

@test "restore: a file whose content does not match the requested sha256 is refused as blob_unreachable" {
    run_commit 'mkdir -p fonts && binary_bytes one > fonts/a.woff2'
    gate_revert 'git rm --quiet fonts/a.woff2'
    request_file fonts/a.woff2 "$(printf 'other bytes' | sha256sum | cut -d' ' -f1)"
    start_restore

    restore_mode

    [ "$status" -eq 0 ]
    [ "$(refusals)" = "FOUNDRY_RESTORE_REFUSED reason=blob_unreachable path=fonts/a.woff2" ]
    [ "$(result_line)" = "FOUNDRY_RESTORE result=refused" ]
    [ -z "$(push_lines)" ]
}

@test "restore: a path changed on the branch since the revert is refused as path_changed" {
    run_commit 'mkdir -p fonts && binary_bytes one > fonts/a.woff2'
    gate_revert 'git rm --quiet fonts/a.woff2'
    request_file fonts/a.woff2
    on_restore_branch "a person added their own font" 'mkdir -p fonts && binary_bytes theirs > fonts/a.woff2'
    start_restore

    restore_mode

    [ "$status" -eq 0 ]
    [ "$(refusals)" = "FOUNDRY_RESTORE_REFUSED reason=path_changed path=fonts/a.woff2" ]
    [ "$(result_line)" = "FOUNDRY_RESTORE result=refused" ]
    [ -z "$(push_lines)" ]
}

@test "restore: a path deleted on the branch after the gate restored an earlier blob is refused as path_changed" {
    on_restore_branch "an earlier logo" 'mkdir -p img && printf "old logo\n" > img/logo.png'
    run_commit 'binary_bytes logo > img/logo.png'
    gate_revert 'printf "old logo\n" > img/logo.png'
    request_file img/logo.png
    on_restore_branch "a person removed the logo" 'git rm --quiet img/logo.png'
    start_restore

    restore_mode

    [ "$status" -eq 0 ]
    [ "$(refusals)" = "FOUNDRY_RESTORE_REFUSED reason=path_changed path=img/logo.png" ]
    [ "$(result_line)" = "FOUNDRY_RESTORE result=refused" ]
}

@test "restore: a request with one passing and one failing file names only the failing file and pushes nothing" {
    run_commit 'mkdir -p fonts && binary_bytes one > fonts/a.woff2 && binary_bytes two > fonts/b.woff2'
    gate_revert 'git rm --quiet fonts/a.woff2 fonts/b.woff2'
    request_file fonts/a.woff2
    request_file "fonts/b.woff2" "$(printf 'other bytes' | sha256sum | cut -d' ' -f1)"
    start_restore

    restore_mode

    [ "$status" -eq 0 ]
    [ "$(refusals)" = "FOUNDRY_RESTORE_REFUSED reason=blob_unreachable path=fonts/b.woff2" ]
    [ "$(result_line)" = "FOUNDRY_RESTORE result=refused" ]
    [ -z "$(push_lines)" ]
    [ "$(remote_sha "$RESTORE_BRANCH")" = "$EXPECTED_HEAD" ]
}

@test "restore: a branch pushed to after the fetch rejects the lease and is refused as stale_head" {
    run_commit 'mkdir -p fonts && binary_bytes one > fonts/a.woff2'
    gate_revert 'git rm --quiet fonts/a.woff2'
    request_file fonts/a.woff2
    start_restore
    add_remote_branch elsewhere
    cat > "$BATS_TEST_TMPDIR/before_push" <<EOF
#!/bin/sh
"$REAL_GIT" -C "$REMOTE" update-ref "refs/heads/$RESTORE_BRANCH" "$(remote_sha elsewhere)"
EOF
    chmod +x "$BATS_TEST_TMPDIR/before_push"

    restore_mode

    [ "$status" -eq 0 ]
    [ "$(refusals)" = "FOUNDRY_RESTORE_REFUSED reason=stale_head" ]
    [ "$(result_line)" = "FOUNDRY_RESTORE result=refused" ]
    [ "$(push_lines | wc -l)" -eq 1 ]
    [ "$(remote_sha "$RESTORE_BRANCH")" = "$(remote_sha elsewhere)" ]
}

@test "restore: a provider that refuses the push is a transient failure" {
    run_commit 'mkdir -p fonts && binary_bytes one > fonts/a.woff2'
    gate_revert 'git rm --quiet fonts/a.woff2'
    request_file fonts/a.woff2
    start_restore
    cat > "$REMOTE/hooks/pre-receive" <<'HOOK'
#!/bin/sh
echo "GitLab: You are not allowed to push code to protected branches on this project." >&2
exit 1
HOOK
    chmod +x "$REMOTE/hooks/pre-receive"

    restore_mode

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_RESTORE result=failed kind=transient reason=pushing $RESTORE_BRANCH failed: the provider refused the push"* ]]
    [ "$(remote_sha "$RESTORE_BRANCH")" = "$EXPECTED_HEAD" ]
}

@test "restore: a branch missing from the remote is a permanent failure that fetches nothing" {
    start_restore_without_branch() {
        export RUN_BRANCH="$RESTORE_BRANCH" AUTHOR_NAME="$ACCOUNT_NAME" AUTHOR_EMAIL="$ACCOUNT_EMAIL"
        export EXPECTED_HEAD
        EXPECTED_HEAD="$(remote_sha main)"
        mkdir -p "$FOUNDRY_HANDOFF_DIR/in/restore"
        printf '%s\t%s\t100644\tnone\tfonts/a.woff2\n' "$EXPECTED_HEAD" "$(printf x | sha256sum | cut -d' ' -f1)" \
            > "$FOUNDRY_HANDOFF_DIR/in/restore/files.tsv"
    }
    start_restore_without_branch

    restore_mode

    [ "$status" -eq 1 ]
    [ "$(result_line)" = "FOUNDRY_RESTORE result=failed kind=permanent reason=$RESTORE_BRANCH does not exist on the remote" ]
    [ "$(fetch_count)" -eq 0 ]
    [ -z "$(push_lines)" ]
}

@test "restore: an unreachable provider is an unreachable failure that never shows the token" {
    run_commit 'mkdir -p fonts && binary_bytes one > fonts/a.woff2'
    gate_revert 'git rm --quiet fonts/a.woff2'
    request_file fonts/a.woff2
    start_restore
    export FAKE_GIT_UNREACHABLE=1

    restore_mode

    [ "$status" -eq 1 ]
    [[ "$(result_line)" == "FOUNDRY_RESTORE result=failed kind=unreachable reason=could not reach the repository: "*"Could not resolve host"* ]]
    [[ "$output" != *"ghp_publisher_token"* ]]
    [[ "$stderr" != *"ghp_publisher_token"* ]]
}

@test "restore: the token reaches git only through GIT_ASKPASS, with no inherited configuration and hooks off" {
    run_commit 'mkdir -p fonts && binary_bytes one > fonts/a.woff2'
    gate_revert 'git rm --quiet fonts/a.woff2'
    request_file fonts/a.woff2
    start_restore

    restore_mode

    [ "$status" -eq 0 ]
    [ "$(cat "$BATS_TEST_TMPDIR/askpass_answer")" = "ghp_publisher_token" ]
    ! grep -q "ghp_publisher_token" "$BATS_TEST_TMPDIR/git_args"
    [ "$("$REAL_GIT" -C "$FOUNDRY_WORK_DIR/repo" config core.hooksPath)" = "/dev/null" ]
    [ "$(sort -u "$BATS_TEST_TMPDIR/git_env")" = "GIT_CONFIG_NOSYSTEM=1 GIT_CONFIG_GLOBAL=/dev/null" ]
}

@test "restore: a request file without a trailing newline is read whole" {
    run_commit 'mkdir -p fonts && binary_bytes one > fonts/a.woff2'
    gate_revert 'git rm --quiet fonts/a.woff2'
    request_file fonts/a.woff2
    local file="$FOUNDRY_HANDOFF_DIR/in/restore/files.tsv"
    printf '%s' "$(cat "$file")" > "$file.tmp" && mv "$file.tmp" "$file"
    start_restore

    restore_mode

    [ "$status" -eq 0 ]
    [ "$(result_line)" = "FOUNDRY_RESTORE result=pushed head=$(remote_sha "$RESTORE_BRANCH") files=1" ]
}

@test "restore: invalid inputs fail permanently before any git transfer" {
    local blob sha256 case_name
    blob="$(printf '%040d' 1)"
    sha256="$(printf '%064d' 2)"
    for case_name in no-file empty-file bad-blob bad-sha256 bad-mode bad-restored no-path few-fields twice no-head bad-head no-branch no-name no-pat http-url; do
        rm -f "$BATS_TEST_TMPDIR/git_args"
        rm -rf "$FOUNDRY_HANDOFF_DIR/in"
        mkdir -p "$FOUNDRY_HANDOFF_DIR/in/restore"
        local file="$FOUNDRY_HANDOFF_DIR/in/restore/files.tsv"
        printf '%s\t%s\t100644\tnone\tfonts/a.woff2\n' "$blob" "$sha256" > "$file"
        export RUN_BRANCH="$RESTORE_BRANCH" AUTHOR_NAME="$ACCOUNT_NAME" AUTHOR_EMAIL="$ACCOUNT_EMAIL"
        export EXPECTED_HEAD="$blob"
        case "$case_name" in
            no-file) rm "$file" ;;
            empty-file) : > "$file" ;;
            bad-blob) printf 'abc\t%s\t100644\tnone\tfonts/a.woff2\n' "$sha256" > "$file" ;;
            bad-sha256) printf '%s\t%s\t100644\tnone\tfonts/a.woff2\n' "$blob" "$blob" > "$file" ;;
            bad-mode) printf '%s\t%s\t120000\tnone\tfonts/a.woff2\n' "$blob" "$sha256" > "$file" ;;
            bad-restored) printf '%s\t%s\t100644\tnothing\tfonts/a.woff2\n' "$blob" "$sha256" > "$file" ;;
            no-path) printf '%s\t%s\t100644\tnone\t\n' "$blob" "$sha256" > "$file" ;;
            few-fields) printf '%s\t%s\t100644\n' "$blob" "$sha256" > "$file" ;;
            twice) printf '%s\t%s\t100644\tnone\tfonts/a.woff2\n' "$blob" "$sha256" >> "$file" ;;
            no-head) unset EXPECTED_HEAD ;;
            bad-head) export EXPECTED_HEAD="HEAD~1" ;;
            no-branch) unset RUN_BRANCH ;;
            no-name) export AUTHOR_NAME="" ;;
            no-pat) export GIT_PAT="" ;;
            http-url) export CLONE_URL="http://git.example.test/owner/repo" ;;
        esac

        restore_mode

        [ "$status" -eq 1 ] || { echo "case $case_name: status $status" >&2; false; }
        [[ "$(result_line)" == "FOUNDRY_RESTORE result=failed kind=permanent reason=invalid: "* ]] || { echo "case $case_name: $(result_line)" >&2; false; }
        ! grep -qE ' (ls-remote|fetch|push) ' "$BATS_TEST_TMPDIR/git_args" 2> /dev/null
        export CLONE_URL="https://git.example.test/owner/repo" GIT_PAT="ghp_publisher_token"
    done
}

@test "restore: an unknown mode prints a usage line that lists restore" {
    run sh "$PUBLISHER" nonsense

    [ "$status" -eq 64 ]
    [ "$output" = "usage: publisher.sh prepare|publish|probe|proxy-probe|rebase|restore|audit" ]
}
