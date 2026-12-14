using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Services;

/// <summary>
/// Jednorázové příkazy spouštěné místo webového serveru:
///   migrate                         – aplikuje databázové migrace
///   create-admin --username X [--name "..."] [--email a@b]
///                                   – založí administrátora s náhodným dočasným heslem (vypíše jej jednou)
///   healthcheck                     – pro Docker HEALTHCHECK (dotaz na /health/ready)
/// </summary>
public static class CliCommands
{
    public static readonly string[] Names = ["migrate", "create-admin", "healthcheck"];

    public static bool IsCliCommand(string[] args) => args.Length > 0 && Names.Contains(args[0]);

    public static async Task<int> HealthcheckAsync()
    {
        var port = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")?.Split(';', ',')[0] ?? "8080";
        try
        {
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var res = await client.GetAsync($"http://127.0.0.1:{port}/health/ready");
            return res.IsSuccessStatusCode ? 0 : 1;
        }
        catch
        {
            return 1;
        }
    }

    public static async Task<int> RunAsync(WebApplication app, string[] args)
    {
        using var scope = app.Services.CreateScope();
        var sp = scope.ServiceProvider;
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("cli");

        switch (args[0])
        {
            case "migrate":
            {
                var db = sp.GetRequiredService<AppDbContext>();
                var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
                Console.WriteLine(pending.Count == 0
                    ? "Databáze je aktuální, žádné migrace k aplikaci."
                    : $"Aplikuji migrace: {string.Join(", ", pending)}");
                await db.Database.MigrateAsync();
                await SeedRolesAsync(sp);
                Console.WriteLine("Hotovo.");
                return 0;
            }
            case "create-admin":
            {
                var username = GetArg(args, "--username");
                if (string.IsNullOrWhiteSpace(username))
                {
                    Console.Error.WriteLine("Použití: create-admin --username <jmeno> [--name \"Celé jméno\"] [--email adresa]");
                    return 2;
                }
                var db = sp.GetRequiredService<AppDbContext>();
                if ((await db.Database.GetPendingMigrationsAsync()).Any())
                {
                    Console.Error.WriteLine("Databáze nemá aplikované všechny migrace. Nejprve spusťte příkaz 'migrate'.");
                    return 3;
                }
                await SeedRolesAsync(sp);
                var users = sp.GetRequiredService<UserManager<AppUser>>();
                if (await users.FindByNameAsync(username) is not null)
                {
                    Console.Error.WriteLine($"Uživatel '{username}' již existuje. Heslo se nemění.");
                    return 4;
                }
                var password = GeneratePassword();
                var user = new AppUser
                {
                    UserName = username,
                    FullName = GetArg(args, "--name") ?? "Administrátor",
                    Email = GetArg(args, "--email"),
                    IsActive = true,
                    MustChangePassword = true,
                    CreatedAt = DateTimeOffset.UtcNow,
                    LockoutEnabled = true,
                };
                var res = await users.CreateAsync(user, password);
                if (!res.Succeeded)
                {
                    Console.Error.WriteLine("Nepodařilo se založit uživatele: " + string.Join("; ", res.Errors.Select(e => e.Description)));
                    return 5;
                }
                await users.AddToRoleAsync(user, Roles.Admin);
                await sp.GetRequiredService<AuditService>().WriteAsync(AuditService.Actions.AdminBootstrapped,
                    target: username, userName: "cli");
                Console.WriteLine($"Administrátor '{username}' založen.");
                Console.WriteLine($"Dočasné heslo (zobrazí se jen nyní, při prvním přihlášení se musí změnit): {password}");
                return 0;
            }
            default:
                log.LogError("Neznámý příkaz {Command}", args[0]);
                return 1;
        }
    }

    public static async Task SeedRolesAsync(IServiceProvider sp)
    {
        var roles = sp.GetRequiredService<RoleManager<AppRole>>();
        foreach (var r in Roles.All)
            if (!await roles.RoleExistsAsync(r))
                await roles.CreateAsync(new AppRole(r));
    }

    public static string GeneratePassword(int length = 20)
    {
        // Bez snadno zaměnitelných znaků; vždy obsahuje všechny požadované třídy.
        const string lower = "abcdefghijkmnopqrstuvwxyz", upper = "ABCDEFGHJKLMNPQRSTUVWXYZ", digits = "23456789", symbols = "-_.!+";
        const string all = lower + upper + digits + symbols;
        var chars = new char[length];
        chars[0] = lower[RandomNumberGenerator.GetInt32(lower.Length)];
        chars[1] = upper[RandomNumberGenerator.GetInt32(upper.Length)];
        chars[2] = digits[RandomNumberGenerator.GetInt32(digits.Length)];
        chars[3] = symbols[RandomNumberGenerator.GetInt32(symbols.Length)];
        for (var i = 4; i < length; i++) chars[i] = all[RandomNumberGenerator.GetInt32(all.Length)];
        RandomNumberGenerator.Shuffle(chars.AsSpan());
        return new string(chars);
    }

    private static string? GetArg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
