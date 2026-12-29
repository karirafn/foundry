---
reaches: non-functional
---

# Foundry Backs Up Its Own Database, with the Keys That Decrypt It

## Context

All of Foundry's state is one SQLite file, and an upgrade migrates it in place at startup. A bad migration or a damaged file loses every account, setting and run. Migrations often drop columns, so running them backwards does not bring data back. Stored secrets are encrypted with the Data Protection key ring, which lives in files outside the database ([ADR 0089](0089-pin-data-protection-application-name.md)), so a copy of the database alone cannot restore them. The host is often switched off overnight.

## Decision

Foundry writes its own backups: one per UTC date while it runs, and one before applying migrations to an existing database. It keeps the 7 newest daily and 3 newest pre-migration backups.

- **Snapshot**: `VACUUM INTO` on a separate read-only connection, so writers are not blocked. The copy is switched to WAL, because `VACUUM INTO` does not keep the journal mode and Foundry's readers and writer run concurrently.
- **Complete or absent**: a backup is built under a `.partial` name, checked with `PRAGMA quick_check`, and renamed last.
- **Keys included**: each backup holds the Data Protection key ring, copied after the database. A backup is therefore as sensitive as the live install and is readable by its owner only. The access key is left out, because Foundry generates a new one ([ADR 0147](0147-the-operator-signs-in-with-a-host-generated-access-key.md)).
- **An upgrade waits for its backup**: when the pre-migration backup fails, startup stops before migrating. `Backup:SkipBeforeMigration` is the operator's override.
- **Location**: beside the database unless `Backup:Directory` names another directory. Both keys are read before the database is migrated, so they are bootstrap configuration ([ADR 0080](0080-all-worker-settings-in-global-settings.md)). A configured directory that is missing is an error and is never created, so an unmounted drive is noticed.

## Considered Options

- **`SqliteConnection.BackupDatabase`**: rejected, because it blocks writers for the whole copy.
- **Leave backups to the operator's own tools**: rejected, because a plain file copy of a live WAL database can be corrupt, and no outside tool knows when a migration is about to run.
- **Back up without the keys**: rejected, because a restore would lose every stored secret, and the operator would learn that only when restoring.
- **Migrate even when the backup failed**: rejected, because the upgrade is the moment the backup exists for.

## Consequences

- The default location is on the same disk as the database, so it does not cover losing that disk. The dashboard says so until the operator points `Backup:Directory` at another volume or accepts it with `Backup:AllowSameDisk`. It also shows a failed daily backup.
- Moving the key ring to a repository other than the file system requires extending the backup, or backups hold no keys.
- Backup disk use is about ten times the size of the database.

## Revisions
- 2026-12-29 — The dashboard shows a failed daily backup and backups on the database's own volume (#1898).
