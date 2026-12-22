# AIMA Renewal Monitor

This repository contains a local console monitor for AIMA renewal status and residence address changes. Telegram notifications include the current process status and whether the address changed.

## Disclaimer

This project was created for the author's personal use and is free to use. It currently accesses the [AIMA Renewal Portal](https://portal-renovacoes.aima.gov.pt/ords/r/aima/aima-pr/login) and requires an active Telegram bot to deliver notifications. Use is at your own risk. The software is provided without warranties or guarantees of availability, accuracy, suitability, or continued compatibility. The author accepts no liability for its use. The project is unofficial and is not affiliated with AIMA or Telegram.

This project is distributed under the MIT License. See [LICENSE](LICENSE).

## Run locally

Create `AIMA-Bot/appsettings.json` from your local configuration and provide the AIMA login details and Telegram bot settings there. This file is intentionally ignored by Git and Docker. Run:

```powershell
dotnet run --project .\AIMA-Bot\AIMA-Bot.csproj
```

## Run with Docker

Build and start the monitor interactively:

```sh
docker compose run --build --rm aima-monitor
```

On the first run, enter the AIMA email, residence title, AIMA password, Telegram bot token, and Telegram chat ID. Then create a vault passphrase with at least 12 characters. Secret inputs are not echoed. Configuration is encrypted with AES-256-GCM and stored at `/data/config.enc` in the `aima-data` volume. The monitor state is stored in that volume too.

On later starts, enter the vault passphrase. The passphrase is never stored. Keep it safe: losing it means the encrypted configuration cannot be recovered. The Docker volume must persist between runs.

The monitor runs in the foreground. Stop it with `Ctrl+C`; enter the vault passphrase again on the next start.

To change the 30-minute interval or perform one check and exit, pass an environment variable:

```sh
docker compose run --build --rm -e AIMA_CHECK_INTERVAL_MINUTES=15 aima-monitor
docker compose run --rm -e AIMA_RUN_ONCE=true aima-monitor
```

## Security

Local `appsettings` files, encrypted vaults, state files, screenshots, build output, and environment files are excluded from Git. The Docker build context also excludes local settings. The encrypted vault protects credentials at rest in the Docker volume; the running process necessarily holds decrypted settings in memory.

## Telegram setup

1. Create a Telegram bot with [BotFather](https://t.me/BotFather), then open the new bot and send `/start`.
2. Obtain the private chat ID with the existing local command:

   ```powershell
   dotnet run --project .\AIMA-Bot\AIMA-Bot.csproj -- --get-telegram-chat-id
   ```

3. Use `--test-telegram` to send a current status preview.

## Other commands

```sh
dotnet run --project ./AIMA-Bot/AIMA-Bot.csproj -- --probe-portal
dotnet run --project ./AIMA-Bot/AIMA-Bot.csproj -- --test-telegram
dotnet run --project ./AIMA-Bot/AIMA-Bot.csproj -- --capture-layout
```

The first successful check records a baseline without notifying. Later checks report the process status and address comparison. State stores hashes rather than the address itself.
