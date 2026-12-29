# FoundryWeb

This project was generated using [Angular CLI](https://github.com/angular/angular-cli) version 21.2.12.

## Development server

To start a local development server, run:

```bash
ng serve
```

Once the server is running, open your browser and navigate to `http://localhost:4200/`. The application will automatically reload whenever you modify any of the source files.

## Mock mode and screenshots

Mock mode serves the dashboard with no backend: every `/api` request is answered from typed fixtures in
`src/app/core/mock/`, and the SignalR hubs connect at once and stay quiet. Use it to render pages for screenshots,
for example inside a worker container.

```bash
npx ng serve --configuration mock
```

The `mock` configuration swaps `src/app/core/mock/mock-providers.ts` for `mock-providers.mock.ts`, so production and
development builds carry no fixture code. It serves no proxy.

Pick the fixture set with the `mock` query parameter on the first URL. The choice holds until the page reloads.

| URL | Shows |
|-----|-------|
| `http://127.0.0.1:4200/` (or `?mock=populated`) | Board with rows in Needs you, Started and Queue |
| `http://127.0.0.1:4200/issues` | History with resolved issues |
| `http://127.0.0.1:4200/issues/mock-issue-1` | Issue page with its action buttons (Retry triage, Skip triage) |
| `http://127.0.0.1:4200/issues/mock-issue-2` | Issue awaiting an answer, with its posted question and comment link |
| `http://127.0.0.1:4200/issues/mock-issue-4` | Pull request ready for review, with run count, cost and token totals |
| `http://127.0.0.1:4200/settings/repositories` | Repositories settings with the fixture repository |
| `http://127.0.0.1:4200/suggestions` | Three open suggestions; the header badge shows 3 |
| `http://127.0.0.1:4200/statistics` | Statistics with merged and closed outcomes |
| `http://127.0.0.1:4200/?mock=empty` | Empty Board, History, Suggestions and Statistics |
| `http://127.0.0.1:4200/?mock=loading` | Issue requests never answer, so pages stay on their loading skeleton |
| `http://127.0.0.1:4200/?mock=error` | Issue requests answer with a 500, so pages show their load error |

An `/api` request with no fixture answers 404 and logs a `[mock] No fixture for …` warning naming the URL.

To take desktop and phone screenshots with Playwright, save this as `/tmp/shoot.js` while the server runs, then run
`node /tmp/shoot.js`. Inside a worker, `playwright-core` lives at `/opt/claude-code/node_modules/playwright-core` and
`CHROME_BIN` points at the image's Chromium; locally, use `require('playwright')` after `npx playwright install chromium`
and drop `executablePath`.

```js
const { chromium } = require('/opt/claude-code/node_modules/playwright-core');

(async () => {
  const browser = await chromium.launch({ executablePath: process.env.CHROME_BIN });
  const viewports = { desktop: { width: 1440, height: 900 }, phone: { width: 390, height: 844 } };
  const pages = { board: '/', issue: '/issues/mock-issue-1' };
  for (const [device, viewport] of Object.entries(viewports)) {
    for (const [name, path] of Object.entries(pages)) {
      const page = await browser.newPage({ viewport });
      await page.goto(`http://127.0.0.1:4200${path}`);
      await page.waitForSelector(name === 'board' ? '.board-row' : 'fd-pane-actions button');
      await page.screenshot({ path: `/tmp/${device}-${name}.png` });
      await page.close();
    }
  }
  await browser.close();
})();
```

## Code scaffolding

Angular CLI includes powerful code scaffolding tools. To generate a new component, run:

```bash
ng generate component component-name
```

For a complete list of available schematics (such as `components`, `directives`, or `pipes`), run:

```bash
ng generate --help
```

## Building

To build the project run:

```bash
ng build
```

This will compile your project and store the build artifacts in the `dist/` directory. By default, the production build optimizes your application for performance and speed.

## Running unit tests

To execute unit tests with the [Vitest](https://vitest.dev/) test runner, use the following command:

```bash
ng test
```

## Running end-to-end tests

For end-to-end (e2e) testing, run:

```bash
ng e2e
```

Angular CLI does not come with an end-to-end testing framework by default. You can choose one that suits your needs.

## Additional Resources

For more information on using the Angular CLI, including detailed command references, visit the [Angular CLI Overview and Command Reference](https://angular.dev/tools/cli) page.
