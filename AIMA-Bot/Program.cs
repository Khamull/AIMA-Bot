using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private static async Task Main(string[] args)
    {
        if (args.Contains("--web", StringComparer.OrdinalIgnoreCase) ||
            string.Equals(Environment.GetEnvironmentVariable("AIMA_WEB_MODE"), "true", StringComparison.OrdinalIgnoreCase))
        {
            await DashboardHost.RunAsync();
            return;
        }

        if (args.Contains("--probe-portal", StringComparer.OrdinalIgnoreCase))
        {
            await ProbePortalAsync();
            return;
        }

        AppConfig config;
        try
        {
            config = string.Equals(Environment.GetEnvironmentVariable("AIMA_DOCKER_MODE"), "true", StringComparison.OrdinalIgnoreCase)
                ? await AppConfig.LoadDockerAsync()
                : AppConfig.LoadFromEnvironment();
        }
        catch (InvalidOperationException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return;
        }

        if (args.Contains("--get-telegram-chat-id", StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                await PrintTelegramChatIdsAsync(config);
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"Telegram update check failed: {exception.Message}");
            }

            return;
        }

        if (args.Contains("--test-telegram", StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                using var telegramClient = new HttpClient();
                var snapshot = await ReadPortalSnapshotAsync(config);
                var previousState = await LoadSavedStateAsync(config.StateFile);
                var statusChanged = previousState is not null && previousState.StatusHash != snapshot.StatusHash;
                var addressChanged = previousState is not null && previousState.AddressHash != snapshot.AddressHash;
                var message = BuildNotificationMessage(snapshot, statusChanged, addressChanged, isTest: true);
                await SendTelegramMessageAsync(config, telegramClient, message);
                Console.WriteLine("Current status test notification sent.");
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"Telegram test failed: {exception.Message}");
            }

            return;
        }

        if (args.Contains("--capture-layout", StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                await ReadPortalSnapshotAsync(config, captureLayout: true);
                Console.WriteLine("Authenticated status, workflow, and address field captured successfully.");
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"Authenticated inspection failed: {exception.Message}");
            }

            return;
        }

        Console.WriteLine("AIMA renewal monitor started.");
        Console.WriteLine($"Polling every {config.GetEffectiveCheckIntervalMinutes()} minutes.");

        using var httpClient = new HttpClient();
        while (true)
        {
            try
            {
                var snapshot = await ReadPortalSnapshotAsync(config);
                await ProcessSnapshotAsync(config, httpClient, snapshot);
            }
            catch (Exception exception)
            {
                Console.Error.WriteLine($"Check failed: {exception.Message}");
            }

            if (config.RunOnce)
                return;

            await Task.Delay(TimeSpan.FromMinutes(config.GetEffectiveCheckIntervalMinutes()));
        }
    }

    private static async Task ProbePortalAsync()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            Channel = null
        });

        var page = await browser.NewPageAsync();
        await page.GotoAsync("https://portal-renovacoes.aima.gov.pt/ords/r/aima/aima-pr/login",
            new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });

        foreach (var selector in new[] { "#P9999_USERNAME", "#P9999_TITULO_RESIDENCIA", "#P9999_PASSWORD", "#B310240280404023650" })
        {
            if (await page.Locator(selector).CountAsync() == 0)
                throw new InvalidOperationException($"Portal login control not found: {selector}");
        }

        Console.WriteLine("Portal probe succeeded: email, residence title, password, and authenticate controls found.");
    }

    internal static async Task<PortalSnapshot> ReadPortalSnapshotAsync(AppConfig config, bool captureLayout = false)
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions
        {
            Headless = true,
            Channel = null
        });

        var page = await browser.NewPageAsync();
        await page.GotoAsync(config.LoginUrl, new PageGotoOptions { WaitUntil = WaitUntilState.DOMContentLoaded });
        await page.Locator("#P9999_USERNAME").FillAsync(config.Email);
        await page.Locator("#P9999_TITULO_RESIDENCIA").FillAsync(config.ResidenceTitle);
        await page.Locator("#P9999_PASSWORD").FillAsync(config.Password);
        await page.Locator("#B310240280404023650").ClickAsync();

        try
        {
            await page.Locator("#P9999_USERNAME").WaitForAsync(new LocatorWaitForOptions
            {
                State = WaitForSelectorState.Hidden,
                Timeout = 30000
            });
        }
        catch (TimeoutException)
        {
            throw new InvalidOperationException("AIMA login did not complete. Check the local credentials or portal response.");
        }

        await page.WaitForTimeoutAsync(1500);
        var pageText = await page.Locator("body").InnerTextAsync();
        var lines = pageText
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(IsStatusLine)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        if (lines.Length == 0)
            throw new InvalidOperationException("Could not find process status text after login; no state was saved.");

        var address = await ReadFieldValueAsync(page, "Morada");
        var processStatus = ExtractProcessStatus(lines);
        var statusHash = Hash(string.Join("\n", processStatus.Stage, processStatus.Status, processStatus.Summary, processStatus.Details));
        var addressHash = Hash(Regex.Replace(address.Normalize(NormalizationForm.FormKC).Trim(), @"\s+", " "));

        if (captureLayout)
        {
            var screenshotPath = Path.Combine(AppContext.BaseDirectory, "aima-portal-layout.png");
            var masks = await BuildPrivacyMasksAsync(page, config.Email);
            await page.ScreenshotAsync(new PageScreenshotOptions
            {
                Path = screenshotPath,
                FullPage = true,
                Mask = masks,
                MaskColor = "#222222"
            });
            Console.WriteLine($"Page title: {await page.TitleAsync()}");
            Console.WriteLine($"Page path: {new Uri(page.Url).AbsolutePath}");
            Console.WriteLine($"Screenshot saved locally: {screenshotPath}");
        }

        return new PortalSnapshot(statusHash, addressHash, processStatus.Stage, processStatus.Status, processStatus.Summary, processStatus.Details);
    }

    private static ProcessStatus ExtractProcessStatus(string[] lines)
    {
        var status = lines.FirstOrDefault(line => Regex.IsMatch(line, @"(?i)^Pedido\s+")) ??
                     lines.FirstOrDefault(line => line.StartsWith("O seu pedido", StringComparison.OrdinalIgnoreCase)) ??
                     "Portal status unavailable";
        var details = lines
            .Where(line => line.StartsWith("Por favor", StringComparison.OrdinalIgnoreCase) ||
                           line.StartsWith("Tem ", StringComparison.OrdinalIgnoreCase) ||
                           line.StartsWith("Se já efetuou", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        var summary = lines.FirstOrDefault(line => line.StartsWith("O seu pedido", StringComparison.OrdinalIgnoreCase)) ??
                      (status == "Portal status unavailable" ? details.FirstOrDefault() ?? status : status);
        var stage = DetermineStage(status + " " + summary);

        // Some portal layouts omit the "Pedido" status and show the current action as guidance.
        // Use that guidance only as a fallback because the page also lists every workflow step.
        if (stage == "Unknown")
            stage = DetermineStage(string.Join(" ", details));

        if (status == "Portal status unavailable" && stage != "Unknown")
            status = StageStatus(stage);

        return new ProcessStatus(stage, status, summary, details);
    }

    private static string StageStatus(string stage) => stage switch
    {
        "Payment" => "Payment required",
        "Documents" => "Document submission required",
        "Assessment" => "Under assessment",
        "Completed" => "Completed",
        "Submitted" => "Submitted",
        _ => "Portal status unavailable"
    };

    private static string DetermineStage(string status)
    {
        if (Regex.IsMatch(status, @"(?i)pagamento|aguarda pagamento"))
            return "Payment";
        if (Regex.IsMatch(status, @"(?i)document"))
            return "Documents";
        if (Regex.IsMatch(status, @"(?i)avalia|an[aá]lis|decis"))
            return "Assessment";
        if (Regex.IsMatch(status, @"(?i)conclu|deferid|indeferid|expedi[cç][aã]o|entregue"))
            return "Completed";
        if (Regex.IsMatch(status, @"(?i)submetid|recebid"))
            return "Submitted";

        return "Unknown";
    }

    private static async Task<string> ReadFieldValueAsync(IPage page, string label)
    {
        var current = page.GetByText(label, new PageGetByTextOptions { Exact = true }).First;
        if (await current.CountAsync() == 0)
            throw new InvalidOperationException($"Could not find the '{label}' field after login.");

        for (var depth = 0; depth < 6; depth++)
        {
            current = current.Locator("xpath=..");
            var containerText = Regex.Replace(await current.InnerTextAsync(), @"\s+", " ").Trim();
            if (containerText.StartsWith(label, StringComparison.OrdinalIgnoreCase))
            {
                var value = containerText[label.Length..].Trim();
                if (!string.IsNullOrWhiteSpace(value))
                    return value;
            }
        }

        throw new InvalidOperationException($"Could not read the '{label}' field after login.");
    }

    private static async Task<IReadOnlyList<ILocator>> BuildPrivacyMasksAsync(IPage page, string email)
    {
        var masks = new List<ILocator>();
        foreach (var selector in new[] { "header", "#t_Header", ".t-Header-userMenu", "#t_Header_user", ".t-Header-navBar--end" })
        {
            var userMenu = page.Locator(selector);
            if (await userMenu.CountAsync() > 0)
                masks.Add(userMenu.First);
        }

        var emailLocator = page.GetByText(email, new PageGetByTextOptions { Exact = true });
        if (await emailLocator.CountAsync() > 0)
            masks.Add(emailLocator.First);

        foreach (var label in new[]
        {
            "Nome", "Data Nascimento", "NISS", "NIF", "NIE", "Morada", "Nacionalidade",
            "Situação AT/SS", "Última Validação", "Título Residência", "Data Validade", "Despacho"
        })
        {
            var labelLocators = await page.GetByText(label, new PageGetByTextOptions { Exact = true }).AllAsync();
            foreach (var locator in labelLocators)
                masks.Add(locator.Locator("xpath=../.."));
        }

        return masks;
    }

    private static bool IsStatusLine(string line) =>
        line.Length <= 500 && Regex.IsMatch(line,
            @"(?i)estado|status|processo|submetid|an[aá]lis|avalia[çc][aã]o|decis[aã]o|document|pagamento|pendente|deferid|indeferid|cart[aã]o|agend|biometr|conclu[ií]d|expedi[cç][aã]o|entregue|recebid");

    internal static async Task ProcessSnapshotAsync(AppConfig config, HttpClient httpClient, PortalSnapshot snapshot)
    {
        var previousState = await LoadSavedStateAsync(config.StateFile);

        if (previousState is null || string.IsNullOrWhiteSpace(previousState.StatusHash) || string.IsNullOrWhiteSpace(previousState.AddressHash))
        {
            await SaveStateAsync(config.StateFile, ToSavedState(snapshot, null));
            Console.WriteLine("Initial status and address baseline saved; no notification sent.");
            return;
        }

        var statusChanged = previousState.StatusHash != snapshot.StatusHash;
        var addressChanged = previousState.AddressHash != snapshot.AddressHash;
        if (!statusChanged && !addressChanged)
        {
            var noChangeMessage = BuildNotificationMessage(snapshot, statusChanged: false, addressChanged: false, isTest: false);
            await SendTelegramMessageAsync(config, httpClient, noChangeMessage);
            await SaveStateAsync(config.StateFile, ToSavedState(snapshot, false));
            Console.WriteLine("No tracked change; status summary sent.");
            return;
        }

        var message = BuildNotificationMessage(snapshot, statusChanged, addressChanged, isTest: false);
        await SendTelegramMessageAsync(config, httpClient, message);
        await SaveStateAsync(config.StateFile, ToSavedState(snapshot, addressChanged));
        Console.WriteLine("Tracked change detected and Telegram notification sent.");
    }

    internal static async Task<SavedState?> LoadSavedStateAsync(string path)
    {
        if (!File.Exists(path))
            return null;

        await using var input = File.OpenRead(path);
        return await JsonSerializer.DeserializeAsync<SavedState>(input);
    }

    private static SavedState ToSavedState(PortalSnapshot snapshot, bool? addressChanged) =>
        new(snapshot.StatusHash, snapshot.AddressHash, DateTimeOffset.UtcNow, snapshot.ProcessStage,
            snapshot.ProcessStatus, snapshot.ProcessSummary, snapshot.ProcessDetails, addressChanged);

    private static string BuildNotificationMessage(PortalSnapshot snapshot, bool statusChanged, bool addressChanged, bool isTest)
    {
        var timestamp = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm zzz");
        var title = isTest ? "AIMA monitor — test notification" : "AIMA monitor update";

        if (!statusChanged && !addressChanged)
        {
            return $"{title}\n\nNo changes since the previous check.\n\nPROCESS\nStage: {snapshot.ProcessStage}\nStatus: {snapshot.ProcessStatus}\nSummary: {snapshot.ProcessSummary}{FormatDetails(snapshot.ProcessDetails)}\n\nREGISTRATION DATA\nResidence address (Morada): unchanged\n\nChecked at: {timestamp} (local time)";
        }

        var changes = new List<string>();
        if (statusChanged)
            changes.Add($"PROCESS STATUS OR WORKFLOW CHANGED\nStage: {snapshot.ProcessStage}\nStatus: {snapshot.ProcessStatus}\nSummary: {snapshot.ProcessSummary}{FormatDetails(snapshot.ProcessDetails)}");
        if (addressChanged)
            changes.Add("REGISTRATION DATA CHANGED");

        var testNote = isTest ? "\n\nTest only: the saved baseline was not changed." : string.Empty;
        var addressResult = addressChanged ? "changed in the AIMA portal" : "unchanged since the previous check";
        return $"{title}\n\nChanges detected\n\n{string.Join("\n\n", changes)}\n\nREGISTRATION DATA\nResidence address (Morada): {addressResult}\n\nChecked at: {timestamp} (local time){testNote}";
    }

    private static string FormatDetails(string[] details) =>
        details.Length == 0 ? string.Empty : $"\nDetails:\n• {string.Join("\n• ", details)}";

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static async Task SaveStateAsync(string path, SavedState state)
    {
        await using var output = File.Create(path);
        await JsonSerializer.SerializeAsync(output, state, JsonOptions);
    }

    internal static async Task SendTelegramMessageAsync(AppConfig config, HttpClient httpClient, string message)
    {
        if (config.TelegramToken == "SEU_BOT_TOKEN" || config.TelegramChatId == "SEU_CHAT_ID")
            throw new InvalidOperationException("Telegram token and chat ID still contain the original placeholder values.");

        var endpoint = $"https://api.telegram.org/bot{config.TelegramToken}/sendMessage";
        using var response = await httpClient.PostAsJsonAsync(endpoint, new
        {
            chat_id = config.TelegramChatId,
            text = message
        });
        response.EnsureSuccessStatusCode();
    }

    private static async Task PrintTelegramChatIdsAsync(AppConfig config)
    {
        if (config.TelegramToken == "SEU_BOT_TOKEN")
            throw new InvalidOperationException("Set the new Telegram bot token in appsettings.json first.");

        using var httpClient = new HttpClient();
        var endpoint = $"https://api.telegram.org/bot{config.TelegramToken}/getUpdates";
        using var response = await httpClient.GetAsync(endpoint);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var document = await JsonDocument.ParseAsync(stream);
        var root = document.RootElement;
        if (!root.TryGetProperty("ok", out var ok) || !ok.GetBoolean())
            throw new InvalidOperationException("Telegram did not return updates. Send /start to the bot and try again.");

        var chatIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var update in root.GetProperty("result").EnumerateArray())
        {
            foreach (var messageName in new[] { "message", "edited_message", "channel_post", "edited_channel_post" })
            {
                if (!update.TryGetProperty(messageName, out var message) || !message.TryGetProperty("chat", out var chat))
                    continue;

                var id = chat.GetProperty("id").ToString();
                var type = chat.TryGetProperty("type", out var chatType) ? chatType.GetString() : "unknown";
                if (chatIds.Add(id))
                    Console.WriteLine($"Chat ID: {id} ({type})");
            }
        }

        if (chatIds.Count == 0)
            Console.WriteLine("No chat found. Open the bot in Telegram, send /start, then run this command again.");
    }
}

internal sealed record ProcessStatus(string Stage, string Status, string Summary, string[] Details);
internal sealed record PortalSnapshot(string StatusHash, string AddressHash, string ProcessStage, string ProcessStatus, string ProcessSummary, string[] ProcessDetails);
