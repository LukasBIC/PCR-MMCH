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
///   purge-test-cases --ids PRE-…,PRE-… [--confirm] [--reset-numbering]
///                                   – jednorázové odstranění testovacích případů cestou skartace; bez --confirm
///                                     jen výpis (dry-run). Exit 0 = hotovo, 2 = chybné parametry, 4 = odmítnuto,
///                                     5 = chybí skartační role, 1 = chyba při mazání.
///   tsa-test                        – zkušební časové razítko z SEAL_TSA_URL (stejné přihlášení a důvěra TLS jako při
///                                     pečetění); nic neukládá, nepotřebuje DB ani .pfx. Vypíše čas razítka a vydavatele TSA.
///                                     Exit 0 = razítko získáno, 2 = TSA nenastavená, 7 = spojení/HTTP/TLS, 8 = neplatná odpověď.
///   antivirus-test                  – ověří clamd: verze a stáří virové databáze, testovací vzorek EICAR (vytvořený jen
///                                     v paměti) musí být zachycen a čistá data ne. Nic neukládá, nepotřebuje DB.
///                                     Exit 0 = v pořádku, 2 = antivir vypnutý, 7 = clamd nedostupný, 8 = nečekaný výsledek.
/// </summary>
public static class CliCommands
{
    public static readonly string[] Names = ["migrate", "create-admin", "create-user", "healthcheck", "verify-storage", "retention-report", "offender-review", "purge-test-cases", "tsa-test", "antivirus-test"];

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
            case "purge-test-cases":
                if (await PendingMigrationsAsync(sp, stderr)) return 3;
                return await PurgeTestCasesAsync(sp.GetRequiredService<Admin.TestCasePurge>(), args, stdout, stderr);
            case "antivirus-test":
                return await AntivirusTestAsync(sp.GetRequiredService<Antivirus.ClamdClient>(),
                    sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<Infrastructure.AntivirusOptions>>().Value, stdout, stderr);
            case "tsa-test":
                return await TsaTestAsync(sp.GetRequiredService<Handovers.SealService>(), stdout, stderr);
            default:
                await stderr.WriteLineAsync($"Neznámý příkaz '{args[0]}'. Dostupné: {string.Join(", ", Names)}");
                return 1;
        }
    }

    /// <summary>Testovací řetězec EICAR (standardní neškodný vzorek) – skládá se z částí, aby ho v binárce ani ve zdroji
    /// nehlásily antiviry jako nález.</summary>
    public static byte[] EicarSample() => System.Text.Encoding.ASCII.GetBytes(
        "X5O!P%@AP[4\\PZX54(P^)7CC)7}" + "$" + "EICAR-STANDARD-ANTIVIRUS-TEST-FILE!" + "$" + "H+H*");

    private static async Task<int> AntivirusTestAsync(Antivirus.ClamdClient clamd, Infrastructure.AntivirusOptions o, TextWriter stdout, TextWriter stderr)
    {
        if (!o.Enabled)
        {
            await stderr.WriteLineAsync("Antivirová kontrola je vypnutá (CLAMAV_ENABLED=false).");
            return 2;
        }
        await stdout.WriteLineAsync($"Antivir: {o.Host}:{o.Port}, limit souboru {o.MaxFileSizeMb} MB, časový limit {o.TimeoutSeconds} s.");
        try
        {
            var v = await clamd.VersionAsync();
            var age = v.DatabaseDate is { } d ? DateTimeOffset.UtcNow - d : (TimeSpan?)null;
            await stdout.WriteLineAsync($"Verze:              {v.Engine}");
            await stdout.WriteLineAsync($"Virová databáze:    {v.DatabaseVersion?.ToString() ?? "?"} z {Infrastructure.AppTime.Format(v.DatabaseDate)}" +
                                        (age is { } a ? $" (stáří {(int)a.TotalHours} h{(a.TotalHours > o.DatabaseMaxAgeHours ? " – STARÁ, zkontrolujte freshclam" : "")})" : ""));
            using var eicar = new MemoryStream(EicarSample());
            var r1 = await clamd.ScanAsync(eicar);
            await stdout.WriteLineAsync($"Vzorek EICAR:       {r1.Verdict}{(r1.Detail is null ? "" : " – " + r1.Detail)}");
            using var clean = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("Syntetický čistý obsah – test PČR → MMCH.\n"));
            var r2 = await clamd.ScanAsync(clean);
            await stdout.WriteLineAsync($"Čistá data:         {r2.Verdict}");
            var ok = r1.Verdict == Antivirus.ClamdVerdict.Found && r2.Verdict == Antivirus.ClamdVerdict.Clean;
            await stdout.WriteLineAsync(ok ? "Výsledek: antivir funguje." : "Výsledek: NEČEKANÁ odpověď antiviru.");
            return ok ? 0 : 8;
        }
        catch (Antivirus.ClamdUnavailableException ex)
        {
            await stderr.WriteLineAsync("CHYBA: " + ex.Message);
            return 7;
        }
    }

    private static async Task<int> TsaTestAsync(Handovers.SealService seal, TextWriter stdout, TextWriter stderr)
    {
        await stdout.WriteLineAsync("Zkušební časové razítko RFC 3161 – nic se neukládá, případ ani protokol se nevytváří.");
        await stdout.WriteLineAsync("Požadavek: TimeStampReq v1, otisk SHA-256 (2.16.840.1.101.3.4.2.1) náhodných dat, nonce 64 b, certReq=true; " +
                                    "POST, Content-Type: application/timestamp-query.");
        try
        {
            var r = await seal.TestTimestampAsync(CancellationToken.None);
            var at = Infrastructure.AppTime.ToLocal(r.GenTime);
            await stdout.WriteLineAsync($"TSA:                {r.Url.GetLeftPart(UriPartial.Path)}");
            await stdout.WriteLineAsync($"Přihlášení:         {(r.Login ? $"HTTP Basic, uživatel {r.Username}, heslo {(r.PasswordSet ? "nastavené" : "CHYBÍ")}" : "bez přihlášení")}");
            await stdout.WriteLineAsync($"Důvěra TLS:         {(r.CaFile is null ? "systémové úložiště kontejneru" : "jen CA ze souboru " + r.CaFile)}");
            await stdout.WriteLineAsync($"Odpověď:            HTTP {r.HttpStatus}, {r.ContentType ?? "bez Content-Type"}, {r.ResponseBytes} B, {r.Elapsed.TotalSeconds:0.00} s");
            await stdout.WriteLineAsync($"Kontrola odpovědi:  stav granted, otisk SHA-256 souhlasí, nonce {(r.NonceReturned ? "souhlasí" : "nevrácen")}, podpis razítka platný");
            await stdout.WriteLineAsync($"ČAS RAZÍTKA:        {r.GenTime.UtcDateTime:yyyy-MM-dd'T'HH:mm:ss'Z'} (místní {at.ToString("d. M. yyyy HH:mm:ss", Infrastructure.AppTime.Culture)} " +
                                        $"{Infrastructure.AppTime.ZoneAbbreviation(r.GenTime)}){(r.AccuracyMicroseconds is { } us ? $", přesnost ±{us / 1000.0:0.###} ms" : "")}");
            await stdout.WriteLineAsync($"Algoritmus otisku:  {r.HashAlgorithmId}{(r.HashAlgorithmId == "2.16.840.1.101.3.4.2.1" ? " (SHA-256)" : " – NEČEKANÝ")}");
            await stdout.WriteLineAsync($"Politika TSA:       {r.PolicyId}");
            await stdout.WriteLineAsync($"Sériové č. razítka: {r.SerialNumber}");
            await stdout.WriteLineAsync($"Podepsal (TSA):     {r.SignerSubject}");
            await stdout.WriteLineAsync($"VYDAVATEL TSA:      {r.SignerIssuer}");
            await stdout.WriteLineAsync($"Certifikát TSA:     sériové č. {r.SignerSerial}, platnost do {Infrastructure.AppTime.FormatDate(r.SignerNotAfter)}, " +
                                        $"EKU timeStamping {(r.SignerHasTimestampingEku ? "ano" : "NE")}");
            await stdout.WriteLineAsync($"Řetězec cert. TSA:  {r.SignerChain}");
            await stdout.WriteLineAsync("Výsledek: razítko získáno – pečetění bude PAdES-B-T.");
            return 0;
        }
        catch (InvalidOperationException ex)
        {
            await stderr.WriteLineAsync("TSA není nastavená: " + ex.Message);
            return 2;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            await stderr.WriteLineAsync("CHYBA spojení s TSA: " + DescribeTsaFailure(ex));
            return 7;
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            await stderr.WriteLineAsync("CHYBA: odpověď TSA není platné razítko k požadavku – " + ex.Message);
            return 8;
        }
    }

    /// <summary>Srozumitelná příčina selhání (bez hesla: zprávy HttpClientu ani TLS hlavičky neobsahují).</summary>
    public static string DescribeTsaFailure(Exception ex)
    {
        if (ex is TaskCanceledException) return "vypršel časový limit (Seal:TsaTimeoutSeconds) – firewall nebo nedostupný server.";
        for (var e = ex.InnerException; e is not null; e = e.InnerException)
        {
            if (e is System.Security.Authentication.AuthenticationException)
                return "TLS – certifikát serveru TSA nebyl přijat: " + e.Message +
                       " Je-li z interní CA, nastavte SEAL_TSA_CA_FILE (docs/PECET.md).";
            if (e is System.Net.Sockets.SocketException se)
                return $"síť – {se.SocketErrorCode}: {se.Message}";
        }
        return ex.Message;
    }

    private static async Task<int> PurgeTestCasesAsync(Admin.TestCasePurge purge, string[] args, TextWriter stdout, TextWriter stderr)
    {
        var known = new[] { "--ids", "--confirm", "--reset-numbering" };
        var unknown = args.Skip(1).Where((a, i) => a.StartsWith("--") && !known.Contains(a)).ToList();
        var (numbers, error) = Admin.TestCasePurge.ParseIds(GetArg(args, "--ids"));
        if (unknown.Count > 0 || numbers is null)
        {
            await stderr.WriteLineAsync(unknown.Count > 0 ? $"Neznámý parametr: {string.Join(", ", unknown)}" : error);
            await stderr.WriteLineAsync("Použití: purge-test-cases --ids PRE-rrrr-nnnnnn[,PRE-…] [--confirm] [--reset-numbering]");
            return 2;
        }
        var confirm = args.Contains("--confirm");
        var reset = args.Contains("--reset-numbering");

        var plan = await purge.PlanAsync(numbers);
        await stdout.WriteLineAsync(confirm
            ? "Odstranění testovacích případů (OSTRÉ MAZÁNÍ):"
            : "Odstranění testovacích případů – DRY-RUN, nic se nemaže (mazání jen s --confirm):");
        await stdout.WriteLineAsync("Číslo předání\tČJ\tStav\tSouborů\tVelikost");
        foreach (var i in plan.Found)
            await stdout.WriteLineAsync($"{i.Number}\t{i.CaseNumber}\t{(i.Status switch { CaseStatus.Received => "převzato", CaseStatus.Submitted => "odesláno, nepřevzato", _ => "rozpracováno" })}\t{i.Files}" +
                                        $"{(i.MissingFiles > 0 ? $" (z toho chybí na disku {i.MissingFiles})" : "")}\t{Size(i.Bytes)}");
        await stdout.WriteLineAsync($"Celkem: {plan.Found.Count} případů, {plan.Found.Sum(i => i.Files)} souborů, {Size(plan.Found.Sum(i => i.Bytes))}.");
        foreach (var n in plan.NotFound)
            await stdout.WriteLineAsync($"NENALEZENO: {n}");
        await stdout.WriteLineAsync($"Případů v databázi: {plan.CasesInDb}, po odstranění zůstane: {plan.CasesRemaining}.");
        if (reset)
            await stdout.WriteLineAsync(plan.CasesRemaining == 0
                ? "Číslování předání: po odstranění se vrátí na začátek (další předání dostane pořadové číslo 000001)."
                : "Číslování předání: NELZE vrátit – v databázi zůstanou další případy.");

        if (plan.NotFound.Count > 0)
        {
            await stderr.WriteLineAsync("Odmítnuto: některá čísla předání neexistují. Opravte --ids, nic se nesmazalo.");
            return 4;
        }
        if (reset && plan.CasesRemaining > 0)
        {
            await stderr.WriteLineAsync("Odmítnuto: --reset-numbering jen když po odstranění nezůstane žádný případ. Nic se nesmazalo.");
            return 4;
        }
        if (!purge.HasShredRole)
        {
            await stderr.WriteLineAsync("Chybí skartační DB role: nastavte SHRED_DB_PASSWORD v .env a spusťte migrate (SHRED_ENABLED může zůstat false).");
            return 5;
        }
        if (!confirm)
        {
            await stdout.WriteLineAsync("Dry-run hotov. Pro skutečné smazání spusťte znovu se stejnými parametry a --confirm.");
            return 0;
        }

        var failed = 0;
        foreach (var i in plan.Found)
        {
            try
            {
                var d = await purge.DeleteAsync(i);
                if (d is null)
                {
                    failed++;
                    await stderr.WriteLineAsync($"{i.Number}: případ mezitím zmizel, nic se nesmazalo.");
                }
                else
                {
                    if (d.FileErrors > 0) failed++;
                    await stdout.WriteLineAsync($"Smazáno: {d.Number} (souborů {d.Files}{(d.FileErrors > 0 ? $", NEPODAŘILO SE smazat {d.FileErrors} – viz log" : "")}).");
                }
            }
            catch (Exception ex) when (ex is Npgsql.NpgsqlException or InvalidOperationException)
            {
                failed++;
                await stderr.WriteLineAsync($"{i.Number}: výmaz selhal: {ex.Message}");
            }
        }
        if (failed > 0)
        {
            await stderr.WriteLineAsync($"Chyby: {failed}. Číslování se nevracelo. Zkontrolujte verify-storage a audit.");
            return 1;
        }
        if (reset)
        {
            var resetError = await purge.ResetNumberingAsync();
            if (resetError is not null)
            {
                await stderr.WriteLineAsync(resetError);
                return 4;
            }
            await stdout.WriteLineAsync("Číslování předání vráceno na začátek.");
        }
        await stdout.WriteLineAsync("Hotovo.");
        return 0;

        static string Size(long b) => b >= 1024 * 1024 ? $"{b / 1024d / 1024:0.0} MB" : b >= 1024 ? $"{b / 1024d:0.0} kB" : $"{b} B";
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
            WHERE NOT EXISTS (SELECT 1 FROM case_offenders o WHERE o.case_id = c.id AND o.given_name IS NOT NULL)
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
        var fullName = GetArg(args, "--name") ?? (role == Roles.Admin ? "Administrátor" : username);
        var password = GeneratePasswordFor(username, fullName);
        var user = new AppUser
        {
            UserName = username,
            FullName = fullName,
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

    /// <summary>Dočasné heslo, které splňuje pravidla ZoKB pro daný účet (neobsahuje login ani jméno).</summary>
    public static string GeneratePasswordFor(string? userName, string? fullName)
    {
        for (var i = 0; ; i++)
        {
            var p = GeneratePassword();
            if (Security.PasswordPolicy.Check(p, userName, fullName).Count == 0 || i >= 50) return p;
        }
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
