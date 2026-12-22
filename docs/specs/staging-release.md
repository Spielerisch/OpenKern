# Rehearse a release on local Docker

Build on a workstation or CI runner with Git, Bash, the .NET 10 SDK selected by `global.json`, the EF Core 10 CLI, Python, `shasum`, and Docker. Use a local Docker Engine with Compose v2 or newer. The rehearsal also uses Python 3.12 or newer, OpenSSL, Node.js, and Playwright with its matching Chromium. If Playwright is already installed, set `PLAYWRIGHT_MODULE` to its absolute package directory. Otherwise install it in an isolated tools directory.

```sh
stage_tools=$(mktemp -d)
npm install --prefix "$stage_tools" playwright@1.58.0
"$stage_tools/node_modules/.bin/playwright" install chromium
export PLAYWRIGHT_MODULE="$stage_tools/node_modules/playwright"
```

## Build the two versions

Set `OPENKERN_PREVIOUS` to the approved upgrade baseline and `OPENKERN_CANDIDATE` to the reviewed candidate commit. The local `v0.1.0-rc.1` tag identifies an earlier build. Select a new version and update the release notes before making a new candidate. The builder reads committed files only. Changes in the working tree, including new files, are excluded.

Run the following in Bash from the repository root. Prefer the actual verified previous archive and checksum in `bin/releases/` for the upgrade. Build the baseline only if those files are unavailable. A rebuilt baseline can differ from an installed release.

```sh
set -e
previous=$(git rev-parse --verify --end-of-options "${OPENKERN_PREVIOUS:?Select the baseline}^{commit}")
candidate=$(git rev-parse --verify --end-of-options "${OPENKERN_CANDIDATE:?Select the candidate}^{commit}")
test "$previous" != "$candidate"
if ! test -f "bin/releases/openkern-$previous.tar.gz"; then
    bash scripts/build-release.sh "$previous"
fi
bash scripts/build-release.sh "$candidate"
```

Each build checks out the selected commit in a temporary clone, restores from NuGet.org, runs the release walkthrough and migration test, and runs the full Release suite. The archive contains the published host, idempotent migration SQL, examples, schema, deployment guide, and source commit. Builds with a browser client also include the verified static site under `client/`.

The builder uses SDK continuous integration mode to normalize source paths in compiler and linker outputs. It preserves host PDBs for diagnostics. Map `/_/` to a checkout of the archived commit when debugging. The [package check](../../scripts/verify-release.py) rejects the temporary build directory name and known test dependencies. Review third-party binaries separately for paths embedded by their producers.

Keep the tested archive and SHA-256 file together when promoting it. To rebuild the same commit, pass a different output directory as the second build argument. Rehearse the exact files intended for distribution.

## Run the rehearsal

```sh
python3.13 scripts/rehearse-release.py \
  "bin/releases/openkern-$previous.tar.gz" \
  "bin/releases/openkern-$candidate.tar.gz"
```

The runner verifies both checksums before starting a uniquely named Compose project. It uses generated credentials, a temporary CA, and a loopback HTTPS port. Chromium trusts the rehearsal certificate for that run. The API, PostgreSQL, Keycloak and test receivers communicate inside the project. The installed binaries and client assets come from read-only mounts of the extracted archives. OIDC settings are supplied as a deployment override. The project and its volume are removed on exit.

The temporary Keycloak realm uses the group mappings from the packaged examples. Both `editor` and the bootstrap service can edit issues and count inventory. The `reviewer` client handles issue checks. The `inventory-service` client reconciles stock.

| Step | Evidence required to pass |
| --- | --- |
| Fresh install | The candidate SQL creates an empty database schema. Both shipped definitions activate. The reviewer reads the pending Close and approves it. The stocktake receiver reads the notified revision and reconciles Stock from 12 to 10. |
| Browser | Chromium signs in as `editor` using a password generated for the rehearsal. It opens Inventory from the workspace directory, reloads the workspace URL over HTTPS, then filters and clears Stock on hand. |
| Populated upgrade | The previous host creates a project and captures its receipt and first audit revision. The runner stops that host, takes a pre-upgrade backup, and applies the candidate SQL twice. The migration history matches a fresh install. The candidate replays the original write, verifies its revision, and repeats both workflows and browser sign-in. |
| Recovery | With the candidate stopped, the runner restores the pre-upgrade dump to a separate empty database. The previous binary opens it using the original receipt key. Its migration history, project, revision, and replayed receipt match the pre-upgrade checkpoint. The runner reports elapsed time from restore to verified API readback. |

### Recorded run on 7 December 2026

The clean builds of `43d0ca1` and `96bdf31` passed 149 and 240 Release tests respectively, with zero skips. The latter archive had SHA-256 `b6cffdd58d0adc101fb7d30b8ed9b2adfd922d8061b21ecd49beef85f14e55e4`. Its fresh install and populated upgrade both passed the two workflows and Chromium sign-in. PostgreSQL 18.6 advanced from 13 to 14 migrations. Restoring the small pre-upgrade fixture and verifying it through the previous API took 2.2 seconds on this Docker host.

The build used SDK 10.0.403 and EF CLI 10.0.7 with EF runtime 10.0.14. The generated SQL passed the clean installation and double-application checks. The browser was published without the optional native WASM workload.

## If an installation upgrade fails

Keep incoming traffic and webhook delivery paused. Retain the failed database for diagnosis. Restore the pre-upgrade backup to a separate database, redeploy the previous artifacts with their original OIDC settings, receipt key, Data Protection key ring and destination configuration, and verify a known record, its revision, and a keyed replay. Before reopening reads, writes or delivery, reconcile any accepted writes, revocations, erasures and downstream effects that happened after the backup. The rehearsal uses disposable receivers and synthetic data. Off-site backup availability and recovery time at production volume require a timed drill on the intended installation. [Recovery procedure](database-restore-drill.md#applying-this-drill-to-an-installation) · [Effects across recovery timelines](point-in-time-recovery.md)
