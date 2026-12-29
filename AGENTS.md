# Agent guide

## Project purpose

This repository contains a personal AIMA renewal monitor. It reads process status and compares the residence address between checks, then sends Telegram notifications. The project is unofficial and has no guarantee of availability or accuracy. See `README.md` for user-facing instructions and the license.

## Repository layout

- `AIMA-Bot/` is the .NET 10 console monitor and optional web dashboard. `Program.cs` contains the Playwright portal flow and notification logic. `DashboardHost.cs` contains the dashboard, configuration store, request actions, and scheduled worker.
- `Common/` contains `AppConfig`, the AES-GCM configuration vault, and saved monitor state models.
- `AIMAAPI/` is a legacy auxiliary API in the solution. The Docker image and Portainer Compose run `AIMA-Bot`, not this API.
- `Dockerfile` builds the monitor and dashboard on the Playwright .NET image.
- `docker-compose.yml` is the Portainer deployment definition.
- `README.md` is the source of truth for deployment and user instructions.

## Runtime modes

The console mode remains the default:

```powershell
dotnet run --project .\AIMA-Bot\AIMA-Bot.csproj
```

The dashboard is optional and can be enabled with either `--web` or `AIMA_WEB_MODE=true`:

```powershell
dotnet run --project .\AIMA-Bot\AIMA-Bot.csproj -- --web
```

The dashboard listens on port `8080`. It requires `AIMA_DASHBOARD_PASSWORD` (at least 16 characters) and `AIMA_VAULT_PASSPHRASE` (at least 12 characters). The dashboard uses HTTP Basic authentication with username `admin`. Keep it on a trusted network or put it behind HTTPS; do not expose port `8080` directly to the public internet.

The dashboard supports initial configuration and updates, current status, last attempted and last successful check times, the next scheduled check time, the last 25 request log entries, an on-demand AIMA check, and a standalone Telegram delivery test. Blank AIMA password and Telegram token fields in the settings form mean keep the currently saved value.

## Configuration and saved data

- Local console runs read `AIMA-Bot/appsettings.json`. That file is intentionally ignored by Git and Docker; preserve it and never print, commit, or upload it.
- The dashboard stores settings in an AES-256-GCM encrypted vault. `AIMA_VAULT_PASSPHRASE` is provided by the deployment environment and is not stored in the repository.
- The Portainer Compose maps `${AIMA_DATA_DIR:-aima-data}` to `/data`. Configure `AIMA_DATA_DIR` in Portainer if a bind mount is desired; do not hardcode a host-specific path in the public Compose file.
- `/data/config.enc`, `/data/state.json`, and `/data/dashboard-log.json` should persist in the mounted data directory.
- The state stores hashes for process status and residence address, plus the latest process summary and the latest address comparison. It does not store the address text. The first successful check establishes a baseline without notifying. Subsequent checks follow the existing Telegram notification behavior, including no-change summaries.
- Preserve existing state and vault files. Replacing or deleting the vault or changing its passphrase can make the saved configuration unavailable.

## Portainer and Docker

The public repository is `https://github.com/Khamull/AIMA-Bot.git`, branch `main`. Portainer reads `docker-compose.yml` from this repository, and the Compose service pulls the public image `ghcr.io/khamull/aima-bot:main` from GHCR with `pull_policy: always`. GitHub Actions publishes the image after changes reach `main`. Keep the image name and workflow target aligned. Do not restore a Compose `build` section unless the deployment approach is intentionally changed.

Portainer environment variables:

- Required: `AIMA_DASHBOARD_PASSWORD`, `AIMA_VAULT_PASSPHRASE`.
- Optional: `AIMA_DATA_DIR`, `AIMA_WEB_BIND`, `AIMA_WEB_PORT`, `AIMA_CHECK_INTERVAL_MINUTES` (5–1440 minutes; overrides the dashboard interval when set).

The Dockerfile pins the Playwright image to the same version as the `Microsoft.Playwright` NuGet package. Keep these versions synchronized so Playwright can locate its browser binaries. The image tag is based on the .NET 10 SDK.

## Build and verification

Build the complete solution with:

```powershell
dotnet build .\AIMA-Bot.sln --configuration Release
```

Do not claim that a Docker image was built or deployed unless Docker is available and the actual image build succeeds. Some agent environments do not include Docker. There is no test project; do not add or run tests unless the user asks for tests or verification.

## Git and secret handling

- Before edits, inspect `git status`, branch, and remote. Preserve user changes.
- For every task that changes this repository, create a fresh topic branch from the latest `origin/main` before editing. Example: `git fetch origin main` followed by `git switch --create <type>/<short-task-name> origin/main`.
- Never edit, commit, or push task changes directly on `main`. Commit and push only the topic branch. Use a pull request to bring changes into `main`; leave it unmerged unless the user asks to merge it.
- Do not reuse a branch from another task unless the user explicitly asks. If local changes exist before branching, preserve them and make sure they remain on the task branch without resetting or discarding work.
- The repository is public. Scan candidate changes for secrets and personal data before committing or pushing.
- `.gitignore` and `.dockerignore` exclude appsettings, encrypted vaults, state, logs, screenshots, environment files, and build output. Never override those exclusions to add local data.
- Never include AIMA credentials, Telegram bot tokens/chat IDs, dashboard passwords, vault passphrases, or contents of local configuration files in tool output, commits, issues, or documentation.
- When pushing from this Windows workspace, Git Credential Manager may authenticate. Do not display or copy its token. GitHub blocks commits exposing the private account email; use the account's GitHub `noreply` commit email when creating commits.

## Language

Use English for code, code comments, UI text, technical documentation, and README content. Respond to the user in Portuguese when they write in Portuguese.
