using System.Diagnostics;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var stateFile = "../AIMA-Bot/AIMA-Bot/bin/Debug/net10.0/state.json";

app.MapGet("/", async ctx =>
{
    if (File.Exists(stateFile))
    {
        var json = await File.ReadAllTextAsync(stateFile);
        await ctx.Response.WriteAsync($"<pre>{json}</pre>");
    }
    else
    {
        await ctx.Response.WriteAsync("Nenhum status encontrado.");
    }
});

app.MapPost("/run", async ctx =>
{
    try
    {
        // Executa o bot console
        var psi = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = "run --project ../AIMA-Bot/AIMA-Bot.csproj",
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        var proc = Process.Start(psi)!;
        string output = await proc.StandardOutput.ReadToEndAsync();
        await proc.WaitForExitAsync();

        await ctx.Response.WriteAsync($"<pre>{output}</pre>");
    }
    catch (Exception ex)
    {
        await ctx.Response.WriteAsync("Erro ao executar o bot: " + ex.Message);
    }
});

app.Run("http://0.0.0.0:5000");
