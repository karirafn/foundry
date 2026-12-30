# Frontend layout specs

Frontend layout specs (*.layout.spec.ts) run in headless Chromium, not jsdom.
Locally run `npx playwright install chromium` once first; inside a worker the
image's Chromium is used through CHROME_BIN. A layout spec not named
*.layout.spec.ts runs in jsdom, where every box measures 0.
test-layout loads src/testing/layout-font.css, which pins --fd-font-family and
--fd-font-mono to the bundled 'FdLayoutTest' font, so text widths are the same
in the worker image's Chromium and in CI's Playwright Chromium.
