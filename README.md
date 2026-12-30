# Foundry

A containerized service that monitors repositories across multiple providers (GitHub, GitLab) for issues tagged with a trigger label, then dispatches sandboxed Claude Code Docker containers to implement them.

## Prerequisites

- Docker Desktop (running)
- .NET 10 SDK
- Node.js 22 LTS (use [fnm](https://github.com/Schniz/fnm) — `.node-version` pins the version)

## One-time setup

All operator configuration — provider accounts and their tokens, monitored repositories, the Claude credential (API key or OAuth login), and every worker setting — is entered in the dashboard's **Settings** pages and stored in the database. There are no configuration keys or user secrets to set (the exceptions are four bootstrap keys: the migration-only `DataProtection:LegacyApplicationName`, see [Moving an install](#moving-an-install), and `Backup:Directory`, `Backup:SkipBeforeMigration` and `Backup:AllowSameDisk`, see [Backup and restore](#backup-and-restore)); the database is the only source for worker settings ([ADR 0080](docs/adr/0080-all-worker-settings-in-global-settings.md)).

### GitHub fine-grained token permissions

Fine-grained personal access tokens are preferred over classic PATs — they offer a smaller scope and more precise permission control.

Generate a fine-grained token at **Settings > Developer settings > Personal access tokens > Fine-grained tokens** and grant the following repository permissions:

| Permission | Access |
|---|---|
| Contents | Read and write |
| Issues | Read and write |
| Pull requests | Read and write |
| Administration | Read and write (Foundry writes the default-branch rules eligibility requires) |
| Webhooks | Read and write (Foundry registers each repository's webhook) |
| Commit statuses | Read |
| Actions | Read |
| Metadata | Read |
| Workflows | Read and write |

This is the **account token**, the only token an account holds ([ADR 0115](docs/adr/0115-one-account-token-verified-against-every-permission-foundry-uses.md)). On GitLab the token's user needs the **Maintainer** role on each project. Foundry checks each permission on every repository before it starts work; the account form and setup wizard list the same requirements. No worker container receives the token ([ADR 0100](docs/adr/0100-workers-hold-no-provider-credential-and-foundry-publishes.md)): only Foundry's server code and the Publisher use it.

### Worker environment

Worker container resource limits (memory, CPU, PIDs) are managed on the **Worker environment** settings page in the dashboard, stored in the database, and read fresh on each dispatch. Workers take no configuration from the operator's host: Foundry does not bind-mount host files or directories into worker containers and does not import hooks from a host Claude Code `settings.json`.

The `Workers` configuration section (limits, model, deny rules) is no longer read; re-enter any values you had there in the dashboard (there is no automatic import, per ADR 0080).

### Worker settings

Foundry generates a `settings.json` for each worker container at dispatch time and injects it via the `CLAUDE_SETTINGS_JSON` environment variable.
The entrypoint writes it to `/home/node/.claude/settings.json` before Claude Code starts.

**Base deny list** — always enforced, not configurable:

- `Bash(git push --force:*)`
- `Bash(git push * main)`
- `Bash(git push * master)`
- `Bash(npm publish:*)`
- `Bash(npx -y:*)`
- `Bash(git branch -D:*)`
- `Bash(git branch -d:*)`
- `Bash(git push --delete:*)`
- `Bash(git push * HEAD:*)`
- `Bash(git push * :*)`
- `Bash(git merge:*)` and `Bash(git pull:*)` — a worker catches its branch up with the default branch only by `git rebase origin/HEAD` (ADR 0101)

The additional deny rules are managed on the Claude Code settings page in the dashboard and stored in Global Settings. The model is set per Worker Role in Settings → Worker roles, chosen from Default (the account default), the Claude Code aliases and the models the Anthropic Models API lists for the workers' credential.

> **Security model note:** worker prompts ship in the worker image with each Worker Role (`workers/roles/<role>/`, shown in Settings → Worker roles, where only the model can be changed), so a prompt change is a reviewed pull request that takes effect at the next restart. Anyone who can merge to the repository is trusted — they can weaken or override guidance in a role prompt. The non-configurable safety preamble (prepended automatically) provides a baseline, but it is instructional guidance, not a cryptographic enforcement mechanism. Do not rely on it alone to contain an adversarial operator.

## Running

```bash
dotnet run --project src/Foundry.AppHost
```

This command:

- Starts the WebApi with auto-migration applied on startup
- Starts the Angular dashboard

The worker image tag and build toggle live in **Global Settings** (database), configured via the Worker Image settings page.
With building enabled (the default), the WebApi builds the worker Docker image at startup; the first run is slower due to the Docker image build, and subsequent runs use the Docker layer cache.
With building disabled, Foundry inspects the configured tag on the Docker host at startup — if the image exists, the build state becomes `Idle`; if it is absent, the state becomes `Failed` and dispatch is blocked until the image is made available and the operator retries.

### Signing in

Every API endpoint and hub requires an operator session; only signing in, the health endpoints and the ingress ports (webhooks and the Package Source Proxy, which check their own callers) answer without one ([ADR 0147](docs/adr/0147-the-operator-signs-in-with-a-host-generated-access-key.md)). On first start Foundry generates an access key and writes it to `data/access-key` in the WebApi folder — `src/Foundry.WebApi/data/access-key` under the AppHost — and logs that file's full path at startup. The key itself is never logged.

Open the dashboard: it shows the sign-in page. Paste the contents of the key file into **Access key** and choose **Sign in**. The browser keeps the session for 30 days, renewed while you use it; each new browser signs in once. On a fresh install you sign in first, then the setup wizard starts. Replacing or deleting the key file and restarting Foundry signs every browser out.

### Dashboard address

The WebApi's main port answers only requests addressed to the dashboard's own hosts and origins, so a web page open in your browser cannot call Foundry. A request whose `Host` is not `localhost`, `127.0.0.1`, `[::1]` or the host of an allowed origin gets 400; a request whose `Origin` header is neither its own address nor an allowed origin gets 403, and so does `Origin: null`. Requests without an `Origin` header (curl, scripts) are served. The webhook and package source proxy ports are not affected.

The allowed origins are `http://localhost:4200` and `http://127.0.0.1:4200`, where `dotnet run --project src/Foundry.AppHost` serves the dashboard. Only when you open the dashboard under another address — another port, a host name, or a LAN address — list that origin under `Access:AllowedOrigins` on the WebApi, as `scheme://host[:port]` without a path:

```bash
dotnet user-secrets --project src/Foundry.WebApi set "Access:AllowedOrigins:0" "https://foundry.lan:8443"
# or, in the shell that starts the AppHost:
export Access__AllowedOrigins__0=https://foundry.lan:8443
```

An entry that is not such an origin fails startup with a message naming the key and the entry.

## Webhooks

GitHub and GitLab webhooks make Foundry react within seconds and let repositories with a healthy webhook drop to a slower **backstop** poll (15 minutes by default). Webhook deliveries only *nudge* the existing poll passes — they never change state directly (ADR 0085). Webhook ingress is required and verified (ADR 0116).

1. **The webhook port.** The WebApi always binds a second, plain-HTTP endpoint on port **5099** that serves **only** `/webhooks/*` — every other path returns 404 there, and `/webhooks/*` returns 404 on the main port. Set `Webhooks:Port` in the AppHost configuration only to use another port, for example with user secrets:

   ```bash
   dotnet user-secrets --project src/Foundry.AppHost set "Webhooks:Port" "6099"
   ```

   An occupied port fails startup. **Settings → Dispatch → Webhooks** shows the port Foundry listens on.

2. **Expose that port publicly** through a tunnel or reverse proxy that terminates TLS, and forward only that port. Never expose the main port: it serves the dashboard's API, and the access key is then all that stands between the internet and your accounts and workers. For example:

   ```bash
   # Cloudflare Tunnel
   cloudflared tunnel --url http://localhost:5099
   # ngrok
   ngrok http 5099
   # Tailscale Funnel
   tailscale funnel --bg 5099
   ```

   With a reverse proxy (Caddy, nginx, Traefik), route `https://hooks.example.com/webhooks/*` to `http://<foundry-host>:5099`. A quick tunnel gets a new address each time it starts; for a lasting setup use a named tunnel or a fixed domain.

3. **Set the public base URL** in the setup wizard or in **Settings → Dispatch → Webhooks**: the public `https` URL the tunnel or proxy serves, without `/webhooks` (e.g. `https://hooks.example.com`). The URL is required and can be changed but not cleared. `localhost` and loopback, link-local or unspecified IP addresses are rejected; private addresses and any other host name are accepted. **Saving a changed URL verifies it**: Foundry sends a one-time code to `<URL>/webhooks/probe/<code>` and saves only when that request arrives back at this Foundry, within 10 seconds. Otherwise nothing is saved and the page names the cause (the host did not resolve, the certificate was rejected, no answer in time, another server answered, or an unexpected HTTP status). A LAN reverse proxy behind a router without NAT loopback can time out although GitHub could deliver; split DNS or a hosts entry on the Foundry host resolves it. Saving only the backstop interval makes no check.

4. **Register the webhook per repository.** Foundry registers the webhook itself with the account token: when the repository is added, when the public base URL changes (every repository's hook is re-pointed), once whenever a hook turns **Silent**, and from the scheduled poll whenever a repository's hook was never registered or was registered with other settings — a different event list or public base URL — than Foundry sends now. So Foundry brings every hook's event list up to date on start, and a repository whose token could not register its hook (an unreadable or rotated token, or one that lacked the permission) is registered on a later poll. After a failed registration the poll waits an hour before trying again, and skips a repository whose token is denied. It creates the hook — or, when the repository already has a hook whose URL ends with its `/webhooks/github/<hookId>` or `/webhooks/gitlab/<hookId>` path at any base URL (one at an old public base URL, or one you added by hand), updates that hook in place and deletes any duplicates — with the payload URL, the secret, JSON content type and exactly the events below, and the status becomes *Waiting for first delivery*. Foundry sends a test delivery after registering; the status turns Active when it arrives. The repository's Webhook panel also has a **Register webhook** button that runs the same create-or-update. When the account token is unreadable, or lacks the Webhooks permission (GitHub answers 403/404 on `/hooks`, GitLab 403 below Maintainer), nothing changes and you register the hook manually as below; polling is never blocked.

   Foundry adopts any hook carrying the repository's hook id and removes duplicates, so a hook left at an old URL is re-pointed rather than duplicated; hooks of another Foundry install carry a different hook id and are left alone. Removing a repository from Foundry deletes its hooks with the account token; if that fails (no readable token, missing permission, provider unreachable) the repository is still removed and the stray hook only receives 404s.

   Whether GitHub additionally requires repository admin rights beyond the fine-grained **Webhooks** permission has not been verified with a real token; the GitHub REST documentation lists only *Webhooks* (write) for these endpoints. If it does, registration reports insufficient permission and the manual steps below remain the fallback.

   To register manually, open the repository in **Settings → Repositories**. The Webhook panel shows the payload URL (`<public base URL>/webhooks/github/<hookId>`), the content type (`application/json`), the secret (revealed on demand) and the exact events to select. Add the webhook in the repository's GitHub settings, then click **I've added the webhook**. The status shows *Waiting for first delivery* until GitHub's `ping` (or any event) arrives — redeliver the `ping` from the webhook's *Recent Deliveries* tab if needed.

   For a **GitLab** repository the payload URL is `<public base URL>/webhooks/gitlab/<hookId>`. Paste the revealed secret as the hook's **Secret token** and tick the listed triggers (Issues/Work item events, Comments, Merge request events, Pipeline events, Push events, plus the confidential variants if you track confidential issues). GitLab has no `ping`, so after clicking **I've added the webhook** use the hook's **Test** action (for example *Issues events*) to send the first delivery. GitLab has no event for issue links or protected branches; while the hook is active those changes are picked up by the backstop poll.

A repository polls at the backstop interval only while its webhook is **Active**. While it is active, a push to the branch of an issue awaiting input runs its awaiting-input check at once. Foundry brings every hook's event list up to date on start. If a scheduled poll finds a change that no delivery announced, the status becomes **Silent** and normal polling resumes until the next delivery.

## Moving an install

Stored secrets (account tokens, webhook secrets, the Claude API key) are encrypted with ASP.NET Core Data Protection under the fixed application name `Foundry`, so they survive moving the install to another folder or operating system. To move an install, copy all of these to the same relative places in the new checkout:

- the database directory `data/` at the repository root (the AppHost default, `../../data` relative to `src/Foundry.AppHost`);
- the key ring `src/Foundry.WebApi/data/dp-keys` (relative to the WebApi working directory, which is `src/Foundry.WebApi` under the AppHost);
- the access key `src/Foundry.WebApi/data/access-key` (under the WebApi content root, which is `src/Foundry.WebApi` under the AppHost). Without it the new install generates a new key, which signs every browser out.

An in-place upgrade needs nothing further.

If the old install ran a version from before the application name was pinned, from a different path than the new one, its values are still bound to the old content root. Set `DataProtection:LegacyApplicationName` to the old WebApi content root, *including* its trailing separator (for example `C:\dev\foundry\src\Foundry.WebApi\`), for one start. At startup Foundry re-encrypts every value that only decrypts under that name, in a single transaction; afterwards remove the key.

The AppHost does not forward this key, so set it on the WebApi directly, with either:

- an environment variable in the shell that starts the AppHost (child processes inherit it): `DataProtection__LegacyApplicationName`;
- WebApi user secrets (loaded in the Development environment): `dotnet user-secrets --project src/Foundry.WebApi set "DataProtection:LegacyApplicationName" "C:\dev\foundry\src\Foundry.WebApi\"`.

A value that decrypts under neither name is left unchanged and logged as a warning naming its table, column and row id (`... decrypts under neither the current nor the legacy Data Protection discriminator and was left unchanged`). Re-enter those values in the dashboard.

## Backup and restore

Foundry backs up its own database ([ADR 0149](docs/adr/0149-foundry-backs-up-its-own-database-with-the-keys-that-decrypt-it.md)):

- **Daily**: once per UTC date. Foundry checks at startup and every hour, so a host that was switched off catches up as soon as it starts. A failed daily backup is logged as an error and tried again on the next check; until a backup succeeds, the dashboard shows a banner: "The last database backup failed."
- **Before a migration**: when an upgrade is about to migrate an existing database, Foundry writes a `pre-migration` backup first. If that backup fails, Foundry stops before migrating and the message names the cause; nothing has changed, and the previous build still starts.

Each backup is a directory named `<yyyyMMddTHHmmssZ>-daily` or `<yyyyMMddTHHmmssZ>-pre-migration` (UTC). It holds `foundry.db`, a consistent copy taken while Foundry keeps writing, and `dp-keys/`, the Data Protection keys that decrypt its stored secrets. It does not hold the access key; a restored install generates a new one. A backup is written under a `.partial` name and renamed only once it is complete and checked, so a directory without that suffix is always complete. Foundry keeps the 7 newest daily and the 3 newest pre-migration backups and deletes older ones; it never touches other names in the directory. A backup needs free space for the database and its `-wal` file plus 1 GiB, and fails before writing anything otherwise.

By default backups go to `backups/` beside the database, which is `data/backups` at the repository root under the AppHost.

**Another disk.** The default location is on the same disk as the database, so it does not protect you if that disk is lost. Set `Backup:Directory` to an existing directory on another disk, as a full path. Use a separate directory per install. Set it on the WebApi with either:

```bash
dotnet user-secrets --project src/Foundry.WebApi set "Backup:Directory" "/mnt/backup/foundry"
# or, in the shell that starts the AppHost:
export Backup__Directory=/mnt/backup/foundry
```

A value that is not a full path fails startup. Foundry never creates a configured directory, so a drive that is not mounted makes the backup fail instead of filling another disk.

While backups are on the same disk as the database, the dashboard shows a banner that says so. Foundry compares volumes by mount point (Linux and macOS) or drive (Windows), so two partitions of one physical disk count as two disks and show no banner; check that yourself. On a host with only one disk, set `Backup:AllowSameDisk` to `true` (`Backup__AllowSameDisk=true`) to accept it and hide the banner. A value other than `true` or `false` fails startup.

**Skipping the backup before a migration.** If the pre-migration backup cannot be written and you accept upgrading without one, set `Backup:SkipBeforeMigration` to `true` (`Backup__SkipBeforeMigration=true`) for that start. Foundry then migrates and logs a warning. Remove the key afterwards.

**Secrecy.** A backup contains your account tokens and the keys that decrypt them. Store it as carefully as the tokens themselves. On Linux and macOS each backup directory is created readable by its owner only.

**Restore:**

1. Stop Foundry.
2. Move `foundry.db`, `foundry.db-wal` and `foundry.db-shm` out of `data/`. Move all three: a leftover `-wal` file from the old database can corrupt the restored one.
3. Copy the backup's `foundry.db` into `data/`.
4. Copy the backup's `dp-keys/*.xml` into `src/Foundry.WebApi/data/dp-keys`, keeping the files already there.
5. Start Foundry. To undo an upgrade, restore the `pre-migration` backup and start the build you ran before it.

`tests/Foundry.IntegrationTests/Startup/BackupRestoreTests.cs` follows these steps on every test run.

**After a restore**, Foundry has forgotten everything since the backup. It reads issues and pull requests from the provider again, and can repeat work or comments it had already finished. Dispatch resumes as the restored settings say. Do not start a second Foundry on a restored copy while the live one runs: both would act on the same repositories.

## Development

```bash
# Build
dotnet build

# Test
dotnet test

# Run single test
dotnet test --project tests/Foundry.UnitTests --filter-class "*ExampleTests"

# Frontend
cd src/foundry-web
npm install
npx ng serve
```

See [docs/architecture.md](docs/architecture.md) for full architecture documentation.
