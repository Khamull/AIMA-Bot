using System.Security.Cryptography;
using System.Text.Json;

public record AppConfig
{
    public string LoginUrl { get; init; } = "https://portal-renovacoes.aima.gov.pt/ords/r/aima/aima-pr/login";
    public string Email { get; init; } = "";
    public string ResidenceTitle { get; init; } = "";
    public string Password { get; init; } = "";
    public string TelegramToken { get; init; } = "";
    public string TelegramChatId { get; init; } = "";
    public string StateFile { get; init; } = Path.Combine(AppContext.BaseDirectory, "state.json");
    public int CheckIntervalMinutes { get; init; } = 30;
    public bool RunOnce { get; init; }

    public int GetEffectiveCheckIntervalMinutes()
    {
        return int.TryParse(Environment.GetEnvironmentVariable("AIMA_CHECK_INTERVAL_MINUTES"), out var interval)
            ? Math.Clamp(interval, 5, 1440)
            : Math.Clamp(CheckIntervalMinutes, 5, 1440);
    }

    public static AppConfig LoadFromEnvironment()
    {
        var configPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        var configured = File.Exists(configPath)
            ? JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(configPath), new JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true
            }) ?? new AppConfig()
            : new AppConfig();
        var stateFile = GetOptional("AIMA_STATE_FILE") ?? configured.StateFile;
        if (!Path.IsPathRooted(stateFile))
            stateFile = Path.Combine(AppContext.BaseDirectory, stateFile);

        return new AppConfig
        {
            LoginUrl = GetOptional("AIMA_LOGIN_URL") ?? configured.LoginUrl,
            Email = GetRequired("AIMA_EMAIL", configured.Email),
            ResidenceTitle = GetRequired("AIMA_RESIDENCE_TITLE", configured.ResidenceTitle),
            Password = GetRequired("AIMA_PASSWORD", configured.Password),
            TelegramToken = GetRequired("AIMA_TELEGRAM_TOKEN", configured.TelegramToken),
            TelegramChatId = GetRequired("AIMA_TELEGRAM_CHAT_ID", configured.TelegramChatId),
            StateFile = stateFile,
            CheckIntervalMinutes = int.TryParse(Environment.GetEnvironmentVariable("AIMA_CHECK_INTERVAL_MINUTES"), out var interval)
                ? Math.Clamp(interval, 5, 1440)
                : configured.CheckIntervalMinutes,
            RunOnce = string.Equals(Environment.GetEnvironmentVariable("AIMA_RUN_ONCE"), "true", StringComparison.OrdinalIgnoreCase)
        };
    }

    private static string GetRequired(string name, string configuredValue)
    {
        var value = GetOptional(name) ?? configuredValue;
        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException($"Configuration value {name} is missing from appsettings.json and the environment.");

        return value;
    }

    private static string? GetOptional(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    public static async Task<AppConfig> LoadDockerAsync(CancellationToken cancellationToken = default)
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            throw new InvalidOperationException("Docker first run requires an interactive terminal. Start it with docker run -it or docker compose run.");

        var path = Environment.GetEnvironmentVariable("AIMA_CONFIG_VAULT") ?? "/data/config.enc";
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path))
        {
            Console.Write("Vault passphrase: ");
            var passphrase = ReadSecret();
            try
            {
                return ConfigVault.Decrypt(await File.ReadAllBytesAsync(path, cancellationToken), passphrase);
            }
            catch (CryptographicException)
            {
                throw new InvalidOperationException("Could not decrypt the configuration vault. Check the passphrase.");
            }
        }

        Console.WriteLine("First run: enter the AIMA and Telegram settings. Values are saved encrypted in the Docker data volume.");
        var config = new AppConfig
        {
            Email = ReadLineRequired("AIMA email: "),
            ResidenceTitle = ReadLineRequired("Residence title: "),
            Password = ReadSecretPrompt("AIMA password: "),
            TelegramToken = ReadSecretPrompt("Telegram bot token: "),
            TelegramChatId = ReadLineRequired("Telegram chat ID: "),
            StateFile = Environment.GetEnvironmentVariable("AIMA_STATE_FILE") ?? "/data/state.json",
            CheckIntervalMinutes = int.TryParse(Environment.GetEnvironmentVariable("AIMA_CHECK_INTERVAL_MINUTES"), out var interval)
                ? Math.Clamp(interval, 5, 1440)
                : 30,
            RunOnce = string.Equals(Environment.GetEnvironmentVariable("AIMA_RUN_ONCE"), "true", StringComparison.OrdinalIgnoreCase)
        };

        var firstPassphrase = ReadSecretPrompt("Create vault passphrase: ");
        var confirmation = ReadSecretPrompt("Confirm vault passphrase: ");
        if (firstPassphrase.Length < 12 || firstPassphrase != confirmation)
            throw new InvalidOperationException("Vault passphrases must match and contain at least 12 characters.");

        var encrypted = ConfigVault.Encrypt(config, firstPassphrase);
        await File.WriteAllBytesAsync(path, encrypted, cancellationToken);
        Console.WriteLine($"Encrypted configuration saved to {path}.");
        return config;
    }

    private static string ReadLineRequired(string prompt)
    {
        Console.Write(prompt);
        var value = Console.ReadLine()?.Trim();
        return string.IsNullOrWhiteSpace(value) ? throw new InvalidOperationException("A required configuration value was empty.") : value;
    }

    private static string ReadSecretPrompt(string prompt)
    {
        Console.Write(prompt);
        return ReadSecret();
    }

    private static string ReadSecret()
    {
        var value = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter)
            {
                Console.WriteLine();
                return value.ToString();
            }

            if (key.Key == ConsoleKey.Backspace && value.Length > 0)
                value.Length--;
            else if (!char.IsControl(key.KeyChar))
                value.Append(key.KeyChar);
        }
    }
}
