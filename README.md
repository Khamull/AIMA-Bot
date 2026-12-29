# AIMA Renewal Monitor

This project monitors AIMA renewal process status and residence address changes and sends Telegram notifications.

## Disclaimer

This project was created for the author's personal use and is free to use. It currently accesses the [AIMA Renewal Portal](https://portal-renovacoes.aima.gov.pt/ords/r/aima/aima-pr/login) and requires an active Telegram bot to deliver notifications. Use is at your own risk. The software is provided without warranties or guarantees of availability, accuracy, suitability, or continued compatibility. The author accepts no liability for its use. The project is unofficial and is not affiliated with AIMA or Telegram.

This project is distributed under the MIT License. See [LICENSE](LICENSE).

## Requirements

- .NET 10 SDK for local builds and runs
- Docker Compose or Portainer for container deployment
- Playwright .NET 1.65.2; the Docker image includes its matching browser binaries

## Run locally

The console monitor reads `AIMA-Bot/appsettings.json`. That file is intentionally ignored by Git and Docker. Run the existing monitor with:

```powershell
dotnet run --project .\AIMA-Bot\AIMA-Bot.csproj
```

The optional web dashboard can be started after setting `AIMA_DASHBOARD_PASSWORD` and `AIMA_VAULT_PASSPHRASE` in your local environment:

```powershell
dotnet run --project .\AIMA-Bot\AIMA-Bot.csproj -- --web
```

The web dashboard listens on port `8080`. `AIMA_WEB_MODE=true` can be used instead of the `--web` argument.

## Deploy with Portainer

Create a Portainer Stack using **Repository** as the deployment method:

1. Repository URL: `https://github.com/Khamull/AIMA-Bot.git`
2. Repository reference: `refs/heads/main`
3. Compose path: `docker-compose.yml`
4. Add the environment variables below in Portainer before deploying.

| Variable | Required value |
| --- | --- |
| `AIMA_DASHBOARD_PASSWORD` | A strong dashboard password with at least 16 characters |
| `AIMA_VAULT_PASSPHRASE` | A separate strong passphrase with at least 12 characters |
| `AIMA_DATA_DIR` | Optional absolute Docker host directory for a bind mount, such as `/opt/docker/aima`; leave unset to use the declared `aima-data` named volume |
| `AIMA_WEB_PORT` | Optional host port; defaults to `8080` |
| `AIMA_WEB_BIND` | Optional host interface; defaults to `0.0.0.0` |
| `AIMA_CHECK_INTERVAL_MINUTES` | Optional check interval in minutes (5–1440); when set, this overrides the interval saved in the dashboard |

GitHub Actions builds and publishes the container image to the public GHCR package `ghcr.io/khamull/aima-bot` after changes reach `main`. The Compose file uses the `main` tag and `pull_policy: always`, so Portainer pulls the current image when the Stack is deployed or updated instead of building it from source. The Stack still reads this repository for `docker-compose.yml`; no AIMA or Telegram credentials are needed in the GitHub workflow. After deployment, open `http://<proxmox-host>:8080`; the dashboard username is `admin`, and its password is `AIMA_DASHBOARD_PASSWORD`.

The Compose service uses this image configuration:

```yaml
services:
  aima-monitor:
    image: ghcr.io/khamull/aima-bot:main
    pull_policy: always
```

To update an existing Portainer Stack after a new image has been published, open the Stack and use **Update the stack** with **Re-pull image and redeploy** enabled. Keep the Stack's Git repository and Compose path set to this repository and `docker-compose.yml`. `AIMA_CHECK_INTERVAL_MINUTES` is measured in minutes: for example, `720` means 12 hours. If it is unset or blank, the interval configured in the dashboard is used.

Each image also receives a commit SHA tag. Git tags in the form `v1.2.3` publish version tags (`1.2.3`, `1.2`, `1`, and `latest`). To roll back, change the Compose image tag to a known commit SHA or release version and redeploy. The Compose `pull_policy: always` setting makes each deployment check GHCR for the configured tag.

On first use, the dashboard asks for the AIMA email, residence title, password, Telegram bot token, and chat ID. It saves these settings encrypted with AES-256-GCM in `/data/config.enc`. The `aima-data` volume also keeps the monitor state and recent request log across restarts. Set both password environment variables in Portainer so the dashboard can unlock the encrypted settings automatically when the container restarts.

The dashboard checks AIMA automatically using the configured interval, shows the last verification attempt, last successful portal read, next scheduled verification, current process status, and address comparison. It keeps the latest 25 dashboard request results. **Check AIMA now** performs a portal check and follows the monitor's existing notification behavior. **Test Telegram delivery** sends a standalone test message without contacting AIMA or changing the saved baseline.

The configuration form can update the AIMA details, portal URL, Telegram chat ID, and check interval. Leave the password or bot token field blank to keep its current value. Replacing either secret encrypts the updated configuration before writing it to the volume.

The dashboard uses HTTP Basic authentication. Keep it on a trusted private network or put it behind a TLS reverse proxy before accessing it over an untrusted network. Do not expose port `8080` directly to the public internet.

## Docker Compose outside Portainer

Set `AIMA_DASHBOARD_PASSWORD` and `AIMA_VAULT_PASSPHRASE` in the deployment environment, then run:

```sh
docker compose pull
docker compose up -d
```

The web dashboard is enabled by the Compose file. The console monitor remains available with `dotnet run` or by running the container with `AIMA_WEB_MODE` unset.

## Telegram setup

1. Create a Telegram bot with [BotFather](https://t.me/BotFather), then open the bot and send `/start`.
2. Find the private chat ID with the local command:

   ```powershell
   dotnet run --project .\AIMA-Bot\AIMA-Bot.csproj -- --get-telegram-chat-id
   ```

3. Enter the token and chat ID in the dashboard or local `appsettings.json`.

## Other local commands

```sh
dotnet run --project ./AIMA-Bot/AIMA-Bot.csproj -- --probe-portal
dotnet run --project ./AIMA-Bot/AIMA-Bot.csproj -- --test-telegram
dotnet run --project ./AIMA-Bot/AIMA-Bot.csproj -- --capture-layout
```

The first successful check records a baseline without notifying. Later checks report process status and address changes. The state file stores hashes rather than the address itself.

## Security

Local `appsettings` files, encrypted vaults, state files, dashboard logs, screenshots, build output, and environment files are excluded from Git. The Docker build context also excludes local settings. The encrypted vault protects credentials at rest in the Docker volume; the running process necessarily holds decrypted settings in memory.
