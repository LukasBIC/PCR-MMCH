using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Services;

/// <summary>
/// Jednorázové příkazy spouštěné místo webového serveru:
///   migrate                         – aplikuje databázové migrace a založí role
///   create-admin --username X [--name "..."] [--email a@b]
///                                   – založí administrátora s náhodným dočasným heslem (vypíše jej jednou)
///   create-user --username X --role Pcr|Mmch [--name "..."] [--email a@b]
///                                   – založí uživatele PČR/MMCH (provizorně, než bude správa uživatelů v UI)
///   healthcheck                     – pro Docker HEALTHCHECK (dotaz na /health/ready), nepotřebuje DB
/// </summary>
public static class CliCommands
{
    public static readonly string[] Names = ["migrate", "create-admin", "create-user", "healthcheck"];

    public static bool IsCliCommand(string[] args) => args.Length > 0 && Names.Contains(args[0]);

    public static async Task<int> HealthcheckAsync()
    {
        var port = Environment.GetEnvironmentVariable("ASPNETCORE_HTTP_PORTS")?.Split(';', ',')[0].Trim() ?? "8080";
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

    public static async Task<int> RunAsync(IServiceProvider services, string[] args, TextWriter? stdout = null, TextWriter? stderr = null)
    {
        stdout ??= Console.Out;
        stderr ??= Console.Error;
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;

        switch (args[0])
        {
            case "migrate":
            {
                var db = sp.GetRequiredService<AppDbContext>();
                var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
                await stdout.WriteLineAsync(pending.Count == 0
                    ? "Databáze je aktuální, žádné migrace k aplikaci."
                    : $"Aplikuji migrace: {string.Join(", ", pending)}");
                await db.Database.MigrateAsync();
                await SeedRolesAsync(sp);
                await stdout.WriteLineAsync("Hotovo.");
                return 0;
            }
            case "create-admin":
                return await CreateUserAsync(sp, args, Roles.Admin, stdout, stderr);
            case "create-user":
            {
                var role = GetArg(args, "--role");
                var match = Roles.All.FirstOrDefault(r => string.Equals(r, role, StringComparison.OrdinalIgnoreCase));
                if (match is null || match == Roles.Admin)
                {
                    await stderr.WriteLineAsync("Použití: create-user --username <jmeno> --role Pcr|Mmch [--name \"Celé jméno\"] [--email adresa]");
                    await stderr.WriteLineAsync("Administrátora zakládejte příkazem create-admin.");
                    return 2;
                }
                return await CreateUserAsync(sp, args, match, stdout, stderr);
            }
            default:
                await stderr.WriteLineAsync($"Neznámý příkaz '{args[0]}'. Dostupné: {string.Join(", ", Names)}");
                return 1;
        }
    }

    private static async Task<int> CreateUserAsync(IServiceProvider sp, string[] args, string role, TextWriter stdout, TextWriter stderr)
    {
        var username = GetArg(args, "--username");
        if (string.IsNullOrWhiteSpace(username))
        {
            await stderr.WriteLineAsync($"Použití: {args[0]} --username <jmeno> [--name \"Celé jméno\"] [--email adresa]");
            return 2;
        }
        var db = sp.GetRequiredService<AppDbContext>();
        if ((await db.Database.GetPendingMigrationsAsync()).Any())
        {
            await stderr.WriteLineAsync("Databáze nemá aplikované všechny migrace. Nejprve spusťte příkaz 'migrate'.");
            return 3;
        }
        await SeedRolesAsync(sp);
        var users = sp.GetRequiredService<UserManager<AppUser>>();
        if (await users.FindByNameAsync(username) is not null)
        {
            await stderr.WriteLineAsync($"Uživatel '{username}' již existuje. Heslo se nemění.");
            return 4;
        }
        var password = GeneratePassword();
        var user = new AppUser
        {
            UserName = username,
            FullName = GetArg(args, "--name") ?? (role == Roles.Admin ? "Administrátor" : username),
            Email = GetArg(args, "--email"),
            IsActive = true,
            MustChangePassword = true,
            CreatedAt = DateTimeOffset.UtcNow,
            LockoutEnabled = true,
        };
        var res = await users.CreateAsync(user, password);
        if (!res.Succeeded)
        {
            await stderr.WriteLineAsync("Nepodařilo se založit uživatele: " + string.Join("; ", res.Errors.Select(e => e.Description)));
            return 5;
        }
        await users.AddToRoleAsync(user, role);
        await sp.GetRequiredService<AuditService>().WriteAsync(
            role == Roles.Admin ? AuditService.Actions.AdminBootstrapped : AuditService.Actions.UserCreated,
            target: username, detail: $"role={role}; zdroj=cli", userName: "cli");
        await stdout.WriteLineAsync($"Uživatel '{username}' (role {role}) založen.");
        await stdout.WriteLineAsync($"Dočasné heslo (zobrazí se jen nyní, při prvním přihlášení se musí změnit): {password}");
        return 0;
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

    /// <summary>Hodnota parametru; hodnota začínající "--" se bere jako chybějící.</summary>
    private static string? GetArg(string[] args, string name)
    {
        var i = Array.IndexOf(args, name);
        if (i < 0 || i + 1 >= args.Length) return null;
        var v = args[i + 1];
        return v.StartsWith("--", StringComparison.Ordinal) ? null : v;
    }
}
