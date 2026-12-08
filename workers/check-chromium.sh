#!/bin/bash
# Image build check: $CHROME_BIN must format Icelandic and resolve system-ui stacks to Roboto.
# Exits non-zero, naming the failed check, when any of the three checks fails.
set -euo pipefail

readonly EXPECTED_LOCALES='["is-IS"]'
readonly EXPECTED_NUMBER='1.234.567,5'

if [[ -z "${CHROME_BIN:-}" || ! -x "$CHROME_BIN" ]]; then
    echo "check-chromium: CHROME_BIN is unset or not executable" >&2
    exit 1
fi

work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

cat >"$work/check.html" <<'HTML'
<!doctype html>
<meta charset="utf-8">
<body>
<script>
const ctx = document.createElement('canvas').getContext('2d');
const width = (font) => { ctx.font = font; return ctx.measureText('Hamburgefonstiv 1234567890 Ágætis').width; };
const result = {
  locales: Intl.NumberFormat.supportedLocalesOf(['is-IS']),
  number: new Intl.NumberFormat('is-IS', { minimumFractionDigits: 1 }).format(1234567.5),
  stackWidth: width("20px system-ui, -apple-system, 'Segoe UI', Roboto, sans-serif"),
  robotoWidth: width('20px Roboto'),
};
document.body.textContent = 'FOUNDRY_CHECK ' + JSON.stringify(result);
</script>
HTML

dom="$("$CHROME_BIN" --headless --no-sandbox --disable-gpu --dump-dom "file://$work/check.html")"
line="$(grep -o 'FOUNDRY_CHECK .*' <<<"$dom" | head -n1 || true)"
if [[ -z "$line" ]]; then
    echo "check-chromium: the page produced no result" >&2
    exit 1
fi
json="${line#FOUNDRY_CHECK }"
json="${json%%<*}"

locales="$(jq -c '.locales' <<<"$json")"
number="$(jq -r '.number' <<<"$json")"
stack_width="$(jq -r '.stackWidth' <<<"$json")"
roboto_width="$(jq -r '.robotoWidth' <<<"$json")"

failed=0
echo "check-chromium: supportedLocalesOf(['is-IS']) = $locales"
echo "check-chromium: is-IS format of 1234567.5 = $number"
echo "check-chromium: width system-ui stack = $stack_width, Roboto = $roboto_width"

if [[ "$locales" != "$EXPECTED_LOCALES" ]]; then
    echo "check-chromium: FAIL is-IS locale data is missing (expected $EXPECTED_LOCALES)" >&2
    failed=1
fi
if [[ "$number" != "$EXPECTED_NUMBER" ]]; then
    echo "check-chromium: FAIL is-IS number format is '$number' (expected '$EXPECTED_NUMBER')" >&2
    failed=1
fi
if [[ "$stack_width" != "$roboto_width" ]]; then
    echo "check-chromium: FAIL system-ui stack does not resolve to Roboto ($stack_width vs $roboto_width)" >&2
    failed=1
fi

exit "$failed"
