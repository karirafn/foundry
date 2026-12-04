---
reaches: external-contract
---

# Screenshots Reach a Pull Request Through the Providers' Upload Endpoints, Sent by the Publisher

## Context

A pull request description can show images only from a URL the provider serves. Workers hold no provider token ([ADR 0100](0100-workers-hold-no-provider-credential-and-foundry-publishes.md)), and the Diff gate reverts every binary file a run commits.
GitHub has no documented REST endpoint for comment attachments; its CLI's generally available `--attach` flag sends `POST https://uploads.github.com/user-attachments/assets` (raw body; query `name`, `content_type`, `repository_id`) and reads `url` from the response.
GitLab documents `POST /projects/:id/uploads` (multipart `file`), which needs the fine-grained project permission `create_markdown_upload`.
A spike on 2026-12-04 sent a 1×1 PNG with Foundry's own fine-grained account tokens: GitHub returned 201 with the current permission set; GitLab returned 403 `insufficient_granular_scope` without `create_markdown_upload` and 201 with it.

## Decision

The Publisher uploads the screenshots a run lists, in Publish mode and only after a `published` result. It reads each listed file as data, under the allowlisted name, regular-file, PNG-signature and 10 MiB rules, and reports one `FOUNDRY_SCREENSHOT` line per file. Foundry's code composes the pull request body from those results.
GitLab account tokens must hold `create_markdown_upload` ([ADR 0115](0115-one-account-token-verified-against-every-permission-foundry-uses.md)); GitHub needs no new permission. A failed upload becomes a warning line in the body and never fails the run.

## Considered Options

- **Foundry's server code uploads**: rejected, nothing reads bytes out of the Hand-off volume today.
- **Commit the images to a ref and link blobs**: rejected, it leaves binaries in the repository and reverses the Diff gate's intent.
- **Optional GitLab permission**: rejected, a missing permission would silently produce screenshot-less pull requests.

## Consequences

- GitHub support rests on an endpoint outside the REST reference; GitHub Enterprise Server has none and is skipped with a warning.
- The Publisher holds the token while reading more of the volume than before, so the file rules above are part of the invariant.
