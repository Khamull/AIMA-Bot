using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal static class DashboardHost
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static async Task RunAsync()
    {
        var dashboardPassword = Environment.GetEnvironmentVariable("AIMA_DASHBOARD_PASSWORD");
        var vaultPassphrase = Environment.GetEnvironmentVariable("AIMA_VAULT_PASSPHRASE");
        if (string.IsNullOrWhiteSpace(dashboardPassword) || dashboardPassword.Length < 16)
            throw new InvalidOperationException("Set AIMA_DASHBOARD_PASSWORD to a value with at least 16 characters.");
        if (string.IsNullOrWhiteSpace(vaultPassphrase) || vaultPassphrase.Length < 12)
            throw new InvalidOperationException("Set AIMA_VAULT_PASSPHRASE to a value with at least 12 characters.");

        var configStore = await ConfigStore.CreateAsync(vaultPassphrase);
        var operations = new DashboardOperations(configStore);
        await operations.LoadLogsAsync();

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://0.0.0.0:8080");
        builder.Services.AddSingleton(configStore);
        builder.Services.AddSingleton(operations);
        builder.Services.AddHostedService<MonitorWorker>();
        var app = builder.Build();

        app.Use(async (context, next) =>
        {
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Cache-Control"] = "no-store";
            if (context.Request.Path == "/health")
            {
                await context.Response.WriteAsync("ok");
                return;
            }

            if (!IsAuthorized(context.Request.Headers.Authorization, dashboardPassword))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = "Basic realm=\"AIMA Monitor\", charset=\"UTF-8\"";
                return;
            }

            await next();
        });

        app.MapGet("/", () => Results.Content(DashboardHtml, "text/html; charset=utf-8"));
        app.MapGet("/api/config", (ConfigStore store) => Results.Json(store.GetPublicSettings(), JsonOptions));
        app.MapPost("/api/config", async (DashboardConfigInput input, ConfigStore store) =>
        {
            try
            {
                await store.SaveAsync(input);
                return Results.Ok(new { message = "Configuration saved encrypted." });
            }
            catch (InvalidOperationException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });
        app.MapGet("/api/status", async (ConfigStore store, DashboardOperations service) =>
        {
            if (store.Current is null)
                return Results.Ok(new
                {
                    configured = false,
                    message = "Complete the configuration form to start monitoring.",
                    lastAttemptedCheckAtUtc = service.LastCheckAttemptAtUtc,
                    nextScheduledCheckAtUtc = service.NextScheduledCheckAtUtc
                });

            var state = await Program.LoadSavedStateAsync(store.Current.StateFile);
            return Results.Ok(new
            {
                configured = true,
                checkedAtUtc = state?.CheckedAtUtc,
                lastAttemptedCheckAtUtc = service.LastCheckAttemptAtUtc,
                nextScheduledCheckAtUtc = service.NextScheduledCheckAtUtc,
                processStage = state?.ProcessStage,
                processStatus = state?.ProcessStatus,
                processSummary = state?.ProcessSummary,
                processDetails = state?.ProcessDetails ?? [],
                addressChangedFromPrevious = state?.AddressChangedFromPrevious
            });
        });
        app.MapGet("/api/logs", (DashboardOperations service) => Results.Json(service.GetLogs(), JsonOptions));
        app.MapPost("/api/check", async (DashboardOperations service) =>
        {
            var result = await service.CheckAsync("On-demand");
            return result.Success ? Results.Ok(result) : Results.BadRequest(result);
        });
        app.MapPost("/api/test-telegram", async (DashboardOperations service) =>
        {
            var result = await service.TestTelegramAsync();
            return result.Success ? Results.Ok(result) : Results.BadRequest(result);
        });
        app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
        await app.RunAsync();
    }

    private static bool IsAuthorized(string? authorization, string expectedPassword)
    {
        if (authorization is null || !authorization.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            var credentials = Encoding.UTF8.GetString(Convert.FromBase64String(authorization[6..]));
            var separator = credentials.IndexOf(':');
            if (separator < 0 || !string.Equals(credentials[..separator], "admin", StringComparison.Ordinal))
                return false;

            var provided = SHA256.HashData(Encoding.UTF8.GetBytes(credentials[(separator + 1)..]));
            var expected = SHA256.HashData(Encoding.UTF8.GetBytes(expectedPassword));
            return CryptographicOperations.FixedTimeEquals(provided, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private const string DashboardHtml = """
        <!doctype html>
        <html lang="en">
        <head>
          <meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
          <title>AIMA Monitor</title>
          <style>
            :root{font:16px system-ui,sans-serif;color:#142033;background:#f2f5f8}body{max-width:980px;margin:32px auto;padding:0 18px}
            h1{margin-bottom:4px}p.muted{color:#5d6877;margin-top:0}.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(280px,1fr));gap:16px}
            section{background:white;border:1px solid #dce3ea;border-radius:12px;padding:20px;margin:16px 0;box-shadow:0 2px 8px #18344a0b}
            label{display:block;font-weight:600;margin:12px 0 5px}input{box-sizing:border-box;width:100%;padding:10px;border:1px solid #bac6d2;border-radius:7px}
            button{border:0;border-radius:7px;padding:11px 15px;background:#145a82;color:white;font-weight:650;cursor:pointer;margin:8px 8px 0 0}
            button.secondary{background:#46596a}pre{white-space:pre-wrap;overflow-wrap:anywhere;background:#f5f7f9;padding:12px;border-radius:8px;max-height:360px;overflow:auto}
            .notice{font-size:.92rem;color:#596675}.status{font-size:1.04rem}.actions{display:flex;flex-wrap:wrap}
          </style>
        </head>
        <body>
          <h1>AIMA Monitor</h1><p class="muted">AIMA process status, residence address comparison, and Telegram delivery.</p>
          <section><h2>Current status</h2><div id="status" class="status">Loading…</div><div class="actions">
            <button id="check">Check AIMA now</button><button id="telegram" class="secondary">Test Telegram delivery</button></div></section>
          <section><h2>Configuration</h2><p class="notice">Password and bot token fields stay blank unless you want to replace them. Values are encrypted before saving.</p>
            <form id="settings"><div class="grid">
              <div><label for="email">AIMA email</label><input id="email" autocomplete="username" required>
              <label for="title">Residence title</label><input id="title" required>
              <label for="password">AIMA password</label><input id="password" type="password" autocomplete="new-password" placeholder="Leave blank to keep current">
              <label for="loginUrl">AIMA portal URL</label><input id="loginUrl" type="url" required></div>
              <div><label for="token">Telegram bot token</label><input id="token" type="password" autocomplete="new-password" placeholder="Leave blank to keep current">
              <label for="chatId">Telegram chat ID</label><input id="chatId" required>
              <label for="interval">Check interval in minutes</label><input id="interval" type="number" min="5" max="1440" required>
              <p class="notice">AIMA_CHECK_INTERVAL_MINUTES in Docker overrides this saved value.</p>
              <p class="notice">The dashboard account name is <strong>admin</strong>. Its password is configured in Portainer.</p></div>
            </div><button type="submit">Save configuration</button></form></section>
          <section><h2>Recent request log</h2><pre id="logs">No requests yet.</pre></section>
          <script>
            const byId=id=>document.getElementById(id);const api=async(path,method='GET',body)=>{const response=await fetch(path,{method,headers:body?{'Content-Type':'application/json'}:{},body:body?JSON.stringify(body):undefined});const data=await response.json();if(!response.ok)throw new Error(data.error||data.message||'Request failed');return data};
            async function refresh(){try{const [config,status,logs]=await Promise.all([api('/api/config'),api('/api/status'),api('/api/logs')]);
              if(config.configured){byId('email').value=config.email;byId('title').value=config.residenceTitle;byId('loginUrl').value=config.loginUrl;byId('chatId').value=config.telegramChatId;byId('interval').value=config.checkIntervalMinutes;}
              const formatTime=value=>value?new Date(value).toLocaleString():'Not available';
              byId('status').textContent=!status.configured?'Configuration required.':`${status.processStage||'Waiting for first check'} — ${status.processStatus||''}\n${status.processSummary||''}\nAddress: ${status.addressChangedFromPrevious===null?'baseline saved':status.addressChangedFromPrevious?'changed on the last check':'unchanged on the last check'}\nLast verification attempt: ${formatTime(status.lastAttemptedCheckAtUtc)}\nLast successful portal read: ${formatTime(status.checkedAtUtc)}\nNext scheduled verification: ${formatTime(status.nextScheduledCheckAtUtc)}`;
              byId('logs').textContent=logs.length?logs.map(item=>`${new Date(item.atUtc).toLocaleString()}  ${item.message}`).join('\n'):'No requests yet.';
            }catch(error){byId('status').textContent=error.message;}}
            byId('settings').addEventListener('submit',async event=>{event.preventDefault();try{await api('/api/config','POST',{email:byId('email').value,residenceTitle:byId('title').value,password:byId('password').value,loginUrl:byId('loginUrl').value,telegramToken:byId('token').value,telegramChatId:byId('chatId').value,checkIntervalMinutes:Number(byId('interval').value)});byId('password').value='';byId('token').value='';await refresh();alert('Configuration saved.');}catch(error){alert(error.message);}});
            byId('check').addEventListener('click',async()=>{try{await api('/api/check','POST',{});await refresh();}catch(error){alert(error.message);await refresh();}});
            byId('telegram').addEventListener('click',async()=>{try{await api('/api/test-telegram','POST',{});await refresh();alert('Telegram test message sent.');}catch(error){alert(error.message);await refresh();}});
            refresh();setInterval(refresh,30000);
          </script>
        </body></html>
        """;
}

internal sealed record DashboardConfigInput(
    string Email,
    string ResidenceTitle,
    string Password,
    string LoginUrl,
    string TelegramToken,
    string TelegramChatId,
    int CheckIntervalMinutes);

internal sealed record DashboardConfigView(
    bool Configured,
    string Email,
    string ResidenceTitle,
    string LoginUrl,
    string TelegramChatId,
    int CheckIntervalMinutes);

internal sealed record DashboardLog(DateTimeOffset AtUtc, string Message);
internal sealed record DashboardOperationResult(bool Success, string Message);

internal sealed class ConfigStore
{
    private readonly string _vaultPath;
    private readonly string _passphrase;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private AppConfig? _current;

    private ConfigStore(string vaultPath, string passphrase, AppConfig? current)
    {
        _vaultPath = vaultPath;
        _passphrase = passphrase;
        _current = current;
    }

    public AppConfig? Current => Volatile.Read(ref _current);

    public static async Task<ConfigStore> CreateAsync(string passphrase)
    {
        var defaultPath = string.Equals(Environment.GetEnvironmentVariable("AIMA_DOCKER_MODE"), "true", StringComparison.OrdinalIgnoreCase)
            ? "/data/config.enc"
            : Path.Combine(AppContext.BaseDirectory, "config.enc");
        var vaultPath = Path.GetFullPath(Environment.GetEnvironmentVariable("AIMA_CONFIG_VAULT") ?? defaultPath);
        Directory.CreateDirectory(Path.GetDirectoryName(vaultPath)!);
        AppConfig? config = null;
        if (File.Exists(vaultPath))
            config = ConfigVault.Decrypt(await File.ReadAllBytesAsync(vaultPath), passphrase);
        else if (!string.Equals(Environment.GetEnvironmentVariable("AIMA_DOCKER_MODE"), "true", StringComparison.OrdinalIgnoreCase) &&
                 File.Exists(Path.Combine(AppContext.BaseDirectory, "appsettings.json")))
            config = AppConfig.LoadFromEnvironment();

        return new ConfigStore(vaultPath, passphrase, config);
    }

    public DashboardConfigView GetPublicSettings()
    {
        var config = Current;
        return config is null
            ? new DashboardConfigView(false, "", "", "https://portal-renovacoes.aima.gov.pt/ords/r/aima/aima-pr/login", "", new AppConfig().GetEffectiveCheckIntervalMinutes())
            : new DashboardConfigView(true, config.Email, config.ResidenceTitle, config.LoginUrl, config.TelegramChatId, config.GetEffectiveCheckIntervalMinutes());
    }

    public async Task SaveAsync(DashboardConfigInput input)
    {
        await _gate.WaitAsync();
        try
        {
            var previous = Current;
            var password = string.IsNullOrWhiteSpace(input.Password) ? previous?.Password : input.Password;
            var token = string.IsNullOrWhiteSpace(input.TelegramToken) ? previous?.TelegramToken : input.TelegramToken;
            if (string.IsNullOrWhiteSpace(input.Email) || string.IsNullOrWhiteSpace(input.ResidenceTitle) ||
                string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(input.TelegramChatId))
                throw new InvalidOperationException("Email, residence title, AIMA password, Telegram token, and chat ID are required.");
            if (!Uri.TryCreate(input.LoginUrl, UriKind.Absolute, out var loginUri) || loginUri.Scheme != Uri.UriSchemeHttps)
                throw new InvalidOperationException("The portal URL must be a valid HTTPS URL.");

            var config = new AppConfig
            {
                LoginUrl = input.LoginUrl.Trim(),
                Email = input.Email.Trim(),
                ResidenceTitle = input.ResidenceTitle.Trim(),
                Password = password,
                TelegramToken = token,
                TelegramChatId = input.TelegramChatId.Trim(),
                StateFile = previous?.StateFile ?? (string.Equals(Environment.GetEnvironmentVariable("AIMA_DOCKER_MODE"), "true", StringComparison.OrdinalIgnoreCase)
                    ? "/data/state.json"
                    : Path.Combine(AppContext.BaseDirectory, "state.json")),
                CheckIntervalMinutes = Math.Clamp(input.CheckIntervalMinutes, 5, 1440)
            };

            var temporaryPath = _vaultPath + ".tmp";
            await File.WriteAllBytesAsync(temporaryPath, ConfigVault.Encrypt(config, _passphrase));
            File.Move(temporaryPath, _vaultPath, overwrite: true);
            Volatile.Write(ref _current, config);
        }
        finally
        {
            _gate.Release();
        }
    }
}

internal sealed class DashboardOperations
{
    private static readonly JsonSerializerOptions LogJsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly ConfigStore _configStore;
    private readonly SemaphoreSlim _checkGate = new(1, 1);
    private readonly ConcurrentQueue<DashboardLog> _logs = new();
    private readonly string _logPath;
    private readonly SemaphoreSlim _logGate = new(1, 1);
    private long _lastCheckAttemptUtcTicks;
    private long _nextScheduledCheckUtcTicks;

    public DashboardOperations(ConfigStore configStore)
    {
        _configStore = configStore;
        _logPath = Environment.GetEnvironmentVariable("AIMA_LOG_FILE") ??
                   (string.Equals(Environment.GetEnvironmentVariable("AIMA_DOCKER_MODE"), "true", StringComparison.OrdinalIgnoreCase)
                       ? "/data/dashboard-log.json"
                       : Path.Combine(AppContext.BaseDirectory, "dashboard-log.json"));
    }

    public DateTimeOffset? LastCheckAttemptAtUtc => ReadTimestamp(ref _lastCheckAttemptUtcTicks);
    public DateTimeOffset? NextScheduledCheckAtUtc => ReadTimestamp(ref _nextScheduledCheckUtcTicks);
    public DashboardLog[] GetLogs() => _logs.ToArray().Reverse().ToArray();

    public async Task LoadLogsAsync()
    {
        if (!File.Exists(_logPath))
            return;
        try
        {
            var entries = JsonSerializer.Deserialize<DashboardLog[]>(await File.ReadAllTextAsync(_logPath)) ?? [];
            var validEntries = entries.Where(entry => entry is not null).ToArray();
            foreach (var entry in validEntries.TakeLast(25))
                _logs.Enqueue(entry);
            var lastCheck = validEntries.LastOrDefault(entry =>
                entry.Message?.Contains("AIMA check started", StringComparison.OrdinalIgnoreCase) == true ||
                entry.Message?.Contains("check succeeded", StringComparison.OrdinalIgnoreCase) == true ||
                entry.Message?.Contains("check failed", StringComparison.OrdinalIgnoreCase) == true);
            if (lastCheck is not null)
                Interlocked.Exchange(ref _lastCheckAttemptUtcTicks, lastCheck.AtUtc.UtcDateTime.Ticks);
        }
        catch (JsonException)
        {
            await AddLogAsync("Saved dashboard log could not be read; starting a new log.");
        }
    }

    public async Task<DashboardOperationResult> CheckAsync(string source)
    {
        await _checkGate.WaitAsync();
        try
        {
            var config = _configStore.Current;
            if (config is null)
                return new DashboardOperationResult(false, "Save the AIMA and Telegram configuration first.");

            var attemptedAt = DateTimeOffset.UtcNow;
            Interlocked.Exchange(ref _lastCheckAttemptUtcTicks, attemptedAt.UtcDateTime.Ticks);
            await AddLogAsync($"{source} AIMA check started.");
            try
            {
                var snapshot = await Program.ReadPortalSnapshotAsync(config);
                using var client = new HttpClient();
                await Program.ProcessSnapshotAsync(config, client, snapshot);
                var state = await Program.LoadSavedStateAsync(config.StateFile);
                var address = state?.AddressChangedFromPrevious switch
                {
                    true => "address changed",
                    false => "address unchanged",
                    _ => "address baseline saved"
                };
                var message = $"{source} check succeeded: {snapshot.ProcessStage} — {snapshot.ProcessStatus}; {address}.";
                await AddLogAsync(message);
                return new DashboardOperationResult(true, message);
            }
            catch (Exception exception)
            {
                var message = $"{source} check failed ({exception.GetType().Name}). See container logs for details.";
                await AddLogAsync(message);
                Console.Error.WriteLine(message);
                return new DashboardOperationResult(false, message);
            }
        }
        finally
        {
            _checkGate.Release();
        }
    }

    public async Task<DashboardOperationResult> TestTelegramAsync()
    {
        var config = _configStore.Current;
        if (config is null)
            return new DashboardOperationResult(false, "Save the Telegram configuration first.");
        try
        {
            using var client = new HttpClient();
            await Program.SendTelegramMessageAsync(config, client,
                $"AIMA Monitor test\nTelegram token and chat ID are working.\nChecked at: {DateTimeOffset.Now:yyyy-MM-dd HH:mm zzz}");
            const string message = "Telegram test message sent successfully.";
            await AddLogAsync(message);
            return new DashboardOperationResult(true, message);
        }
        catch (Exception exception)
        {
            var message = $"Telegram test failed ({exception.GetType().Name}). Check the token and chat ID; see container logs for details.";
            await AddLogAsync(message);
            Console.Error.WriteLine(message);
            return new DashboardOperationResult(false, message);
        }
    }

    public async Task ScheduledLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var config = _configStore.Current;
            if (config is not null)
                await CheckAsync("Scheduled");
            var minutes = _configStore.Current?.GetEffectiveCheckIntervalMinutes() ?? 1;
            Interlocked.Exchange(ref _nextScheduledCheckUtcTicks, DateTimeOffset.UtcNow.AddMinutes(minutes).UtcDateTime.Ticks);
            await Task.Delay(TimeSpan.FromMinutes(minutes), cancellationToken);
        }
    }

    private static DateTimeOffset? ReadTimestamp(ref long timestampTicks)
    {
        var ticks = Interlocked.Read(ref timestampTicks);
        return ticks == 0 ? null : new DateTimeOffset(ticks, TimeSpan.Zero);
    }

    private async Task AddLogAsync(string message)
    {
        await _logGate.WaitAsync();
        try
        {
            _logs.Enqueue(new DashboardLog(DateTimeOffset.UtcNow, message));
            while (_logs.Count > 25)
                _logs.TryDequeue(out _);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_logPath))!);
            var temporaryPath = _logPath + ".tmp";
            await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(_logs.ToArray(), LogJsonOptions));
            File.Move(temporaryPath, _logPath, overwrite: true);
        }
        finally
        {
            _logGate.Release();
        }
    }
}

internal sealed class MonitorWorker(DashboardOperations operations) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => operations.ScheduledLoopAsync(stoppingToken);
}
