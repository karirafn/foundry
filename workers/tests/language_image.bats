#!/usr/bin/env bats
# Image test: the worker image carries the Language Rules and Language Skills under
# /opt/foundry/languages (ADR 0135), read-only to node, and the shared plugin registers the loader hook.
#
# Run against a built image: WORKER_IMAGE=foundry-worker:ci bats workers/tests/language_image.bats

setup() {
    if [ -z "${WORKER_IMAGE:-}" ]; then
        echo "WORKER_IMAGE must name the built worker image" >&2
        return 1
    fi
}

in_image() {
    docker run --rm --user node --entrypoint bash "$WORKER_IMAGE" -c "$1"
}

@test "the csharp language folder holds its plugin manifest, rule and skill" {
    run in_image 'cd /opt/foundry/languages/csharp &&
        jq -e .name .claude-plugin/plugin.json > /dev/null &&
        test -f rules/csharp-unions.md &&
        test -f skills/csharp-unions/SKILL.md'
    [ "$status" -eq 0 ]
}

@test "the languages folder is read-only to node" {
    run in_image 'touch /opt/foundry/languages/csharp/rules/x.md'
    [ "$status" -ne 0 ]
}

@test "the shared plugin registers the language rule loader and carries its script" {
    run in_image 'jq -e "[.. | .command? // empty | select(contains(\"load-language-rules.sh\"))] | length == 2" \
            /opt/foundry/roles/shared/hooks/hooks.json > /dev/null &&
        bash -n /opt/foundry/roles/shared/hooks/load-language-rules.sh &&
        command -v flock > /dev/null && command -v timeout > /dev/null'
    [ "$status" -eq 0 ]
}
