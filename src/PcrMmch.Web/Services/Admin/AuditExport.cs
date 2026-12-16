using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services.Admin;

/// <summary>
/// Filtr auditního logu – sdílí ho stránka, export CSV i tisková verze, aby výstupy odpovídaly tomu, co admin vidí.
/// </summary>
/// <param name="Skupina">„bezpecnost“ = bezpečnostně významné změny účtů (jako na přehledu administrace).</param>
/// <param name="Ucet">Přesné jméno účtu: události, které účet provedl, i správa tohoto účtu (detail uživatele).</param>
public record AuditFilter(string? Akce, string? Uzivatel, string? Objekt, DateOnly? Od, DateOnly? Do, bool Neuspechy,
    string? Skupina = null, string? Ucet = null)
{
    public const string SecurityGroup = "bezpecnost";
    public bool SecurityOnly => Skupina == SecurityGroup;

    public IQueryable<AuditEvent> Apply(IQueryable<AuditEvent> q)
    {
        if (!string.IsNullOrEmpty(Akce)) q = q.Where(e => e.Action == Akce);
        if (SecurityOnly)
        {
            var security = Mail.OutboxService.SecurityActions;
            q = q.Where(e => security.Contains(e.Action));
        }
        if (!string.IsNullOrWhiteSpace(Ucet))
        {
            var account = Ucet.Trim();
            q = q.Where(e => e.UserName == account || (e.Target == account && e.Action.StartsWith("user.")));
        }
        if (!string.IsNullOrWhiteSpace(Uzivatel)) q = q.Where(e => EF.Functions.ILike(e.UserName, Like(Uzivatel)));
        if (!string.IsNullOrWhiteSpace(Objekt))
        {
            var like = Like(Objekt);
            q = Guid.TryParse(Objekt.Trim(), out var caseId)
                ? q.Where(e => e.CaseId == caseId || EF.Functions.ILike(e.Target ?? "", like))
                : q.Where(e => EF.Functions.ILike(e.Target ?? "", like));
        }
        // Dny v pražském čase → UTC hranice.
        if (Od is { } od) { var from = Utc(od); q = q.Where(e => e.At >= from); }
        if (Do is { } d) { var to = Utc(d.AddDays(1)); q = q.Where(e => e.At < to); }
        if (Neuspechy) q = q.Where(e => !e.Success);
        return q;
    }

    /// <summary>Parametry adresy (stejné názvy jako formulář filtru).</summary>
    public Dictionary<string, string?> Query() => new()
    {
        ["akce"] = Akce, ["uzivatel"] = Uzivatel, ["objekt"] = Objekt, ["od"] = Od?.ToString("yyyy-MM-dd"),
        ["do"] = Do?.ToString("yyyy-MM-dd"), ["neuspechy"] = Neuspechy ? "true" : null,
        ["skupina"] = SecurityOnly ? SecurityGroup : null, ["ucet"] = string.IsNullOrWhiteSpace(Ucet) ? null : Ucet.Trim(),
    };

    public string Url(string path, IDictionary<string, string?>? extra = null)
    {
        var p = Query();
        if (extra is not null) foreach (var (k, v) in extra) p[k] = v;
        return Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(path, p.Where(x => !string.IsNullOrEmpty(x.Value))!);
    }

    public bool IsEmpty => string.IsNullOrEmpty(Akce) && string.IsNullOrWhiteSpace(Uzivatel) && string.IsNullOrWhiteSpace(Objekt)
                           && Od is null && Do is null && !Neuspechy && !SecurityOnly && string.IsNullOrWhiteSpace(Ucet);

    /// <summary>Čitelný popis filtrů (tisková hlavička, audit exportu).</summary>
    public string Describe()
    {
        if (IsEmpty) return "bez filtrů (všechny záznamy)";
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(Akce)) parts.Add($"operace: {AuditDisplay.Label(Akce)} ({Akce})");
        if (!string.IsNullOrWhiteSpace(Uzivatel)) parts.Add($"uživatel obsahuje „{Clip(Uzivatel)}“");
        if (!string.IsNullOrWhiteSpace(Objekt)) parts.Add($"objekt / ID případu: „{Clip(Objekt)}“");
        if (Od is { } od) parts.Add($"od {od:dd.MM.yyyy}");
        if (Do is { } d) parts.Add($"do {d:dd.MM.yyyy}");
        if (Neuspechy) parts.Add("jen neúspěchy");
        if (SecurityOnly) parts.Add("bezpečnostně významné změny účtů");
        if (!string.IsNullOrWhiteSpace(Ucet)) parts.Add($"účet „{Clip(Ucet)}“ (provedl nebo se ho týká)");
        return string.Join("; ", parts);
    }

    private static string Clip(string s) => s.Trim().Length > 100 ? s.Trim()[..100] : s.Trim();

    private static DateTimeOffset Utc(DateOnly day) =>
        new(TimeZoneInfo.ConvertTimeToUtc(day.ToDateTime(TimeOnly.MinValue), AppTime.Zone), TimeSpan.Zero);

    private static string Like(string s)
    {
        s = Clip(s);
        return "%" + s.Replace(@"\", @"\\").Replace("%", @"\%").Replace("_", @"\_") + "%";
    }
}

/// <summary>Export auditu do CSV pro český Excel: UTF-8 s BOM, středník, CRLF, ochrana proti CSV injection.</summary>
public static class AuditCsv
{
    /// <summary>Výchozí nejvyšší počet řádků exportu a tisku (konfigurace Audit:ExportMaxRows).</summary>
    public const int DefaultMaxRows = 50_000;

    public static readonly string[] Header =
        ["Datum a čas", "Uživatel", "Operace", "Kód operace", "Objekt", "ID případu", "Druh přestupku", "Podrobnosti", "IP adresa", "Výsledek"];

    /// <summary>
    /// Aktuální platný druh přestupku všech případů (pro sloupec „Druh přestupku“). Jen identifikátor a druh –
    /// žádný obsah případu. Druh je k okamžiku exportu (změny druhu jsou v auditu jako case.offense_kind_changed).
    /// </summary>
    public static async Task<Dictionary<Guid, OffenseKind>> CaseKindsAsync(Data.AppDbContext db, CancellationToken ct = default) =>
        (await db.Cases.AsNoTracking().Select(c => new
            {
                c.Id,
                Kind = c.MmchInfo != null && c.MmchInfo.OffenseKindOverride != null ? c.MmchInfo.OffenseKindOverride.Value : c.OffenseKind,
            }).ToListAsync(ct))
            .ToDictionary(x => x.Id, x => x.Kind);

    /// <summary>Id anonymizovaných (smazaných s vazbami) účtů – v auditu se zobrazí „Smazaný uživatel (původně …)“.</summary>
    public static async Task<HashSet<Guid>> DeletedUsersAsync(Data.AppDbContext db, CancellationToken ct = default) =>
        (await db.Users.AsNoTracking().Where(u => u.DeletedAt != null).Select(u => u.Id).ToListAsync(ct)).ToHashSet();

    public static string? KindOf(AuditEvent e, IReadOnlyDictionary<Guid, OffenseKind>? kinds) =>
        e.CaseId is { } id && kinds?.TryGetValue(id, out var k) == true ? CaseDisplay.KindLabel(k) : null;

    public static string FileName(DateTimeOffset nowUtc) =>
        $"audit_{AppTime.ToLocal(nowUtc).ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}.csv";

    public static string FormatTime(DateTimeOffset utc) =>
        AppTime.ToLocal(utc).ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);

    public static IEnumerable<string?> Row(AuditEvent e, IReadOnlyDictionary<Guid, OffenseKind>? kinds = null, IReadOnlySet<Guid>? deletedUsers = null) =>
    [
        FormatTime(e.At), deletedUsers is null ? e.UserName : AuditDisplay.User(e, deletedUsers), AuditDisplay.Label(e.Action), e.Action, e.Target, e.CaseId?.ToString(),
        KindOf(e, kinds), e.Detail, AuditDisplay.Ip(e.IpAddress), e.Success ? "Úspěch" : "Neúspěch",
    ];

    /// <summary>
    /// Jedna buňka: hodnoty začínající znakem, který tabulkový procesor bere jako vzorec (= + - @, tabulátor,
    /// CR), dostanou na začátek apostrof; vše se uzavře do uvozovek (středníky, uvozovky a konce řádků uvnitř hodnot).
    /// </summary>
    public static string Cell(string? value)
    {
        var v = value ?? "";
        if (v.Length > 0 && v[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            v = "'" + v;
        return "\"" + v.Replace("\"", "\"\"") + "\"";
    }

    public static string Line(IEnumerable<string?> cells) => string.Join(";", cells.Select(Cell)) + "\r\n";

    /// <summary>Zapíše CSV do proudu (po řádcích, bez načtení všeho do paměti).</summary>
    public static async Task WriteAsync(Stream output, IAsyncEnumerable<AuditEvent> events, CancellationToken ct,
        IReadOnlyDictionary<Guid, OffenseKind>? kinds = null, IReadOnlySet<Guid>? deletedUsers = null)
    {
        await using var w = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), 64 * 1024, leaveOpen: true);
        await w.WriteAsync('﻿');               // BOM – Excel pak pozná UTF-8
        await w.WriteAsync(Line(Header));
        await foreach (var e in events.WithCancellation(ct))
            await w.WriteAsync(Line(Row(e, kinds, deletedUsers)));
        await w.FlushAsync(ct);
    }
}
