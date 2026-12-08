#!/usr/bin/env bats
# Tests for check-chromium.sh. CHROME_BIN is a stub printing the DOM a real browser would dump.

SCRIPT="$(cd "$(dirname "$BATS_TEST_FILENAME")/.." && pwd)/check-chromium.sh"

# stub_browser <json>: a CHROME_BIN whose dumped DOM carries <json> as the check result.
stub_browser() {
    printf '#!/bin/bash\nprintf "<html><body>FOUNDRY_CHECK %%s</body></html>\\n" %q\n' "$1" >"$BATS_TEST_TMPDIR/chromium"
    chmod +x "$BATS_TEST_TMPDIR/chromium"
    export CHROME_BIN="$BATS_TEST_TMPDIR/chromium"
}

@test "passes when locale data, number format and Roboto width are right" {
    stub_browser '{"locales":["is-IS"],"number":"1.234.567,5","stackWidth":316.8,"robotoWidth":316.8}'

    run "$SCRIPT"

    [ "$status" -eq 0 ]
    [[ "$output" == *"width system-ui stack = 316.8, Roboto = 316.8"* ]]
}

@test "fails when the browser has no is-IS locale" {
    stub_browser '{"locales":[],"number":"1.234.567,5","stackWidth":316.8,"robotoWidth":316.8}'

    run "$SCRIPT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"is-IS locale data is missing"* ]]
}

@test "fails when numbers are formatted in English" {
    stub_browser '{"locales":["is-IS"],"number":"1,234,567.5","stackWidth":316.8,"robotoWidth":316.8}'

    run "$SCRIPT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"number format is '1,234,567.5'"* ]]
}

@test "fails when the system-ui stack is wider than Roboto" {
    stub_browser '{"locales":["is-IS"],"number":"1.234.567,5","stackWidth":358.3,"robotoWidth":316.8}'

    run "$SCRIPT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"does not resolve to Roboto (358.3 vs 316.8)"* ]]
}

@test "fails when the page produces no result" {
    printf '#!/bin/bash\necho "<html></html>"\n' >"$BATS_TEST_TMPDIR/chromium"
    chmod +x "$BATS_TEST_TMPDIR/chromium"
    export CHROME_BIN="$BATS_TEST_TMPDIR/chromium"

    run "$SCRIPT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"produced no result"* ]]
}

@test "fails when CHROME_BIN is unset" {
    unset CHROME_BIN

    run "$SCRIPT"

    [ "$status" -ne 0 ]
    [[ "$output" == *"CHROME_BIN is unset"* ]]
}
