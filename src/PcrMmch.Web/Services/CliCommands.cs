using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Services;

/// <summary>
/// Jednorázové příkazy spouštěné místo webového serveru:
///   migrate                         – aplikuje databázové migrace a založí role
///   offender-review                 – vypíše případy s nejasně rozděleným přestupcem (migrace 0.10.0)
///   create-admin --username X [--name "..."] [--email a@b]
///                                   – založí administrátora s náhodným dočasným heslem (vypíše jej jednou)
///   create-user --username X --role Pcr|Mmch [--name "..."] [--email a@b]
///                                   – založí uživatele PČR/MMCH (provizorně, než bude správa uživatelů v UI)
///   healthcheck                     – pro Docker HEALTHCHECK (dotaz na /health/ready), nepotřebuje DB
///   verify-storage [--quick]        – kontrola souborů proti DB (existence, velikost, SHA-256, osiřelé soubory);
///                                     --quick bez přepočtu SHA-256 videí. Exit 0 = v pořádku, 6 = nalezeny problémy.
///   retention-report                – dry-run: kandidáti výmazu podle aktuálního pravidla (nic nemaže)
/// </summary>
public static class CliCommands
{
    public static readonly string[] Names = ["migrate", "create-admin", "create-user", "healthcheck", "verify-storage", "retention-report", "offender-review"];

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
                return await MigrateAsync(sp, stdout, stderr);
            case "offender-review":
                return await OffenderReviewAsync(sp.GetRequiredService<AppDbContext>(), stdout, quietWhenEmpty: false);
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
            case "verify-storage":
            {
                if (await PendingMigrationsAsync(sp, stderr)) return 3;
                var quick = args.Contains("--quick");
                var report = await sp.GetRequiredService<StorageVerifier>().VerifyAsync(hash: !quick);
                await stdout.WriteLineAsync($"Zkontrolováno videí: {report.AttachmentsChecked}, protokolů: {report.ProtocolsChecked}, " +
                                            $"přepočteno SHA-256: {report.BytesHashed / 1024 / 1024} MB{(quick ? " (rychlá kontrola bez SHA-256 videí)" : "")}");
                foreach (var p in report.Problems)
                    await stdout.WriteLineAsync($"PROBLÉM {p.Kind}: {p.Item} – {p.Detail}");
                await stdout.WriteLineAsync(report.Ok ? "V pořádku." : $"Nalezeno problémů: {report.Problems.Count}");
                return report.Ok ? 0 : 6;
            }
            case "retention-report":
            {
                if (await PendingMigrationsAsync(sp, stderr)) return 3;
                var retention = sp.GetRequiredService<Admin.RetentionService>();
                var job = sp.GetRequiredService<Admin.ShredJob>();
                var rows = await retention.DueOrUpcoming(sp.GetRequiredService<AppDbContext>().Cases).OrderBy(c => c.ShredDate)
                    .Select(c => new { Number = c.Handover != null ? c.Handover.Number : "—", c.ShredDate, c.Status, c.RetentionHold })
                    .ToListAsync();
                await stdout.WriteLineAsync($"Jen výpis – nic se nemaže. Režim úlohy: {Admin.ShredJob.ModeText(job.Mode)}; dnes {Infrastructure.AppTime.FormatDate(retention.Today)}; " +
                                            $"upozornění {retention.Options.WarnDays} dní předem.");
                foreach (var r in rows)
                    await stdout.WriteLineAsync($"{r.Number}\t{Infrastructure.AppTime.FormatDate(r.ShredDate)}\t{Admin.RetentionService.StateTag(retention.StateOf(r.Status, r.RetentionHold, r.ShredDate)).Text}");
                await stdout.WriteLineAsync($"Po termínu nebo do {retention.Options.WarnDays} dní: {rows.Count}");
                return 0;
            }
            default:
                await stderr.WriteLineAsync($"Neznámý příkaz '{args[0]}'. Dostupné: {string.Join(", ", Names)}");
                return 1;
        }
    }

    /// <summary>
    /// Migrace pod vlastníkem schématu (ConnectionStrings:Owner, jinak Default), pak aplikační DB role a granty
    /// (Database:AppRole, N2) a nakonec aplikační role uživatelů – ty už přes připojení aplikace.
    /// </summary>
    private static async Task<int> MigrateAsync(IServiceProvider sp, TextWriter stdout, TextWriter stderr)
    {
        var cfg = sp.GetRequiredService<IConfiguration>();
        var ownerCs = cfg.GetConnectionString("Owner");
        var appCs = cfg.GetConnectionString("Default")!;
        var dbo = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Infrastructure.DatabaseOptions>>().Value;
        var appRole = string.IsNullOrWhiteSpace(dbo.AppRole) ? null : dbo.AppRole.Trim();

        if (appRole is not null)
        {
            if (string.IsNullOrWhiteSpace(ownerCs))
            {
                await stderr.WriteLineAsync("Database:AppRole je nastavená, ale chybí ConnectionStrings:Owner (připojení vlastníka schématu).");
                return 2;
            }
            if (!DatabaseRoles.IsValidRoleName(appRole) || string.IsNullOrEmpty(dbo.AppRolePassword))
            {
                await stderr.WriteLineAsync("Neplatné Database:AppRole (a–z, 0–9, _) nebo chybí Database:AppRolePassword.");
                return 2;
            }
            if (!string.Equals(new Npgsql.NpgsqlConnectionStringBuilder(appCs).Username, appRole, StringComparison.Ordinal))
            {
                await stderr.WriteLineAsync($"ConnectionStrings:Default se nepřipojuje jako aplikační role '{appRole}'.");
                return 2;
            }
        }

        var options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(string.IsNullOrWhiteSpace(ownerCs) ? appCs : ownerCs).Options;
        await using (var owner = new AppDbContext(options))
        {
            var pending = (await owner.Database.GetPendingMigrationsAsync()).ToList();
            await stdout.WriteLineAsync(pending.Count == 0
                ? "Databáze je aktuální, žádné migrace k aplikaci."
                : $"Aplikuji migrace: {string.Join(", ", pending)}");
            await owner.Database.MigrateAsync();
        }
        if (appRole is not null)
        {
            try
            {
                await DatabaseRoles.ApplyAsync(ownerCs!, appRole, dbo.AppRolePassword!, dbo.ShredRole?.Trim(), dbo.ShredRolePassword);
            }
            catch (Npgsql.PostgresException ex)
            {
                await stderr.WriteLineAsync("Nastavení aplikační role selhalo: " + ex.MessageText);
                return 7;
            }
            Npgsql.NpgsqlConnection.ClearAllPools(); // případné staré heslo v poolu
            await stdout.WriteLineAsync($"Aplikační role '{appRole}' a její oprávnění nastaveny.");
            await stdout.WriteLineAsync(string.IsNullOrEmpty(dbo.ShredRolePassword)
                ? "Skartační role není nastavená (chybí SHRED_DB_PASSWORD) – skartace poběží jen jako dry-run."
                : $"Skartační role '{dbo.ShredRole}' nastavena (jen ta smí mazat odeslané případy).");
        }
        await SeedRolesAsync(sp);
        await using (var owner = new AppDbContext(options))
            await OffenderReviewAsync(owner, stdout, quietWhenEmpty: true);
        await stdout.WriteLineAsync("Hotovo.");
        return 0;
    }

    /// <summary>
    /// Výpis případů, u nichž migrace 0.10.0 nerozdělila údaj o přestupci (text zůstal v příjmení). Jen ČJ, číslo předání
    /// a důvod – žádné osobní údaje (ty si oprávněný pracovník zobrazí v aplikaci).
    /// </summary>
    private static async Task<int> OffenderReviewAsync(AppDbContext db, TextWriter stdout, bool quietWhenEmpty)
    {
        var rows = await db.Database.SqlQueryRaw<OffenderReviewRow>("""
            SELECT r.case_id AS "CaseId", r.case_number AS "CaseNumber", r.handover_number AS "HandoverNumber", r.reason AS "Reason"
            FROM offender_migration_review r JOIN cases c ON c.id = r.case_id
            WHERE c.offender_given_name IS NULL
            ORDER BY r.handover_number NULLS FIRST, r.case_number
            """).ToListAsync();
        if (rows.Count == 0)
        {
            if (!quietWhenEmpty) await stdout.WriteLineAsync("Přestupce: žádné nejasné záznamy z migrace 0.10.0.");
            return 0;
        }
        await stdout.WriteLineAsync($"Přestupce – nejasné záznamy z migrace 0.10.0 (text ponechán v příjmení, zkontrolujte ručně): {rows.Count}");
        await stdout.WriteLineAsync("Číslo předání\tČJ\tId případu\tDůvod");
        foreach (var r in rows)
            await stdout.WriteLineAsync($"{r.HandoverNumber ?? "(rozpracováno)"}\t{r.CaseNumber}\t{r.CaseId}\t{r.Reason}");
        return 0;
    }

    private sealed record OffenderReviewRow(Guid CaseId, string CaseNumber, string? HandoverNumber, string Reason);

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
        sp.GetRequiredService<Mail.OutboxService>().EnqueueSecurityNotice(
            role == Roles.Admin ? "založení účtu administrátora" : "založení účtu", username, $"role {role}", "cli", "příkazová řádka na serveru");
        await sp.GetRequiredService<AuditService>().WriteAsync(
            role == Roles.Admin ? AuditService.Actions.AdminBootstrapped : AuditService.Actions.UserCreated,
            target: username, detail: $"role={role}; zdroj=cli", userName: "cli");
        await stdout.WriteLineAsync($"Uživatel '{username}' (role {role}) založen.");
        await stdout.WriteLineAsync($"Dočasné heslo (zobrazí se jen nyní, při prvním přihlášení se musí změnit): {password}");
        return 0;
    }

    private static async Task<bool> PendingMigrationsAsync(IServiceProvider sp, TextWriter stderr)
    {
        if (!(await sp.GetRequiredService<AppDbContext>().Database.GetPendingMigrationsAsync()).Any()) return false;
        await stderr.WriteLineAsync("Databáze nemá aplikované všechny migrace. Nejprve spusťte příkaz 'migrate'.");
        return true;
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
