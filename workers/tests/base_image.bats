#!/usr/bin/env bats
# Image test: the worker base image carries python3 for multi-line edits and conflict resolution, pip and
# venv for repositories' own Checks Scripts, and
# ruby and the Aspire CLI for repositories' own checks, all runnable by node.
#
# Run against a built image: WORKER_IMAGE=foundry-worker:ci bats workers/tests/base_image.bats

setup() {
    if [ -z "${WORKER_IMAGE:-}" ]; then
        echo "WORKER_IMAGE must name the built worker image" >&2
        return 1
    fi
}

in_image() {
    docker run --rm --user node --entrypoint bash "$WORKER_IMAGE" -c "$1"
}

in_worker_shape() {
    docker run --rm --user node --read-only -v /tmp --entrypoint bash "$WORKER_IMAGE" -c "$1"
}

@test "python3 runs in the worker image" {
    run in_image 'python3 --version'
    [ "$status" -eq 0 ]
}

@test "a python3 script rewrites a file in a read-only worker root" {
    run in_worker_shape 'printf "alpha 1\n" > /tmp/in.txt &&
        printf "import re\np = \"/tmp/in.txt\"\ns = open(p).read()\nopen(p, \"w\").write(re.sub(r\"[0-9]+\", \"two\", s))\n" > /tmp/edit.py &&
        python3 /tmp/edit.py &&
        [ "$(cat /tmp/in.txt)" = "alpha two" ]'
    [ "$status" -eq 0 ]
}

@test "python3 creates a venv and runs pip as node in a read-only worker root" {
    run in_worker_shape 'python3 -m venv /tmp/venv && /tmp/venv/bin/pip --version && python3 -m pip --version'
    [ "$status" -eq 0 ]
}

@test "ruby runs as node in a read-only worker root" {
    run in_worker_shape 'ruby --version'
    [ "$status" -eq 0 ]
}

@test "aspire runs as node in a read-only worker root" {
    run docker run --rm --user node --read-only -v /tmp -v /home/node --entrypoint aspire "$WORKER_IMAGE" --version
    [ "$status" -eq 0 ]
    [[ "$output" == "$(jq -er '.tools["aspire.cli"].version' "$BATS_TEST_DIRNAME/../.config/dotnet-tools.json")"* ]]
}
