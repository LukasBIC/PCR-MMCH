using System.Globalization;

namespace PcrMmch.Web.Infrastructure;

/// <summary>Časy se ukládají v UTC, zobrazují v místním čase (Europe/Prague) v českém formátu.</summary>
public static class AppTime
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Prague");
    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("cs-CZ");

    public static DateTimeOffset ToLocal(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, Zone);

    public static int CurrentYear(TimeProvider time) => ToLocal(time.GetUtcNow()).Year;

    /// <summary>Dnešní místní datum (Europe/Prague).</summary>
    public static DateOnly Today(TimeProvider time) => DateOnly.FromDateTime(ToLocal(time.GetUtcNow()).DateTime);

    public static string FormatDate(DateOnly? d) => d is null ? "—" : d.Value.ToString("d. M. yyyy", Culture);

    /// <summary>
    /// Zastaralé pravidlo do 0.9.x: den a měsíc odeslání v roce skartace zadaném PČR (29. 2. v nepřestupném roce = 28. 2.).
    /// Zůstává jen pro zobrazení starých údajů; od 0.10.0 platí <see cref="ShredDateAfterYears"/>.
    /// </summary>
    public static DateOnly ShredDate(DateTimeOffset submittedAt, int shredYear)
    {
        var local = ToLocal(submittedAt);
        var day = Math.Min(local.Day, DateTime.DaysInMonth(shredYear, local.Month));
        return new DateOnly(shredYear, local.Month, day);
    }

    /// <summary>
    /// Datum skartace od 0.10.0: místní datum odeslání na MMCH + <paramref name="years"/> let; 29. 2. → 28. 2.,
    /// pokud cílový rok není přestupný (DateOnly.AddYears).
    /// </summary>
    public static DateOnly ShredDateAfterYears(DateTimeOffset submittedAt, int years) =>
        DateOnly.FromDateTime(ToLocal(submittedAt).DateTime).AddYears(years);

    /// <summary>Např. „10. 11. 2026 · 09:42“.</summary>
    public static string Format(DateTimeOffset? utc) =>
        utc is null ? "—" : ToLocal(utc.Value).ToString("d. M. yyyy · HH:mm", Culture);

    public static string FormatDate(DateTimeOffset? utc) =>
        utc is null ? "—" : ToLocal(utc.Value).ToString("d. M. yyyy", Culture);

    /// <summary>Zkratka pásma pro daný okamžik: SEČ (zimní čas), SELČ (letní čas).</summary>
    public static string ZoneAbbreviation(DateTimeOffset utc) =>
        Zone.IsDaylightSavingTime(ToLocal(utc)) ? "SELČ" : "SEČ";

    /// <summary>Čas s pásmem pro dokumenty, např. „15. 12. 2026 · 12:20:27 SEČ“.</summary>
    public static string FormatWithZone(DateTimeOffset? utc) =>
        utc is null ? "—" : ToLocal(utc.Value).ToString("d. M. yyyy · HH:mm:ss", Culture) + " " + ZoneAbbreviation(utc.Value);

    /// <summary>Délka videa: „1:02:03“ nebo „4:05“ (pod hodinu); null = „—“.</summary>
    public static string FormatDuration(double? seconds)
    {
        if (seconds is null) return "—";
        var t = TimeSpan.FromSeconds(Math.Round(seconds.Value));
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
    }

    /// <summary>Volitelné údaje o záznamu na jeden řádek: „délka 4:05 · pořízeno … · místo/zdroj …“ (prázdné = "").</summary>
    public static string AttachmentDetails(Domain.Attachment a)
    {
        var parts = new List<string>();
        if (a.DurationSeconds is not null) parts.Add($"délka {FormatDuration(a.DurationSeconds)}{(a.DurationManual ? " (ručně)" : "")}");
        if (a.RecordedAt is not null) parts.Add($"pořízeno {Format(a.RecordedAt)}");
        if (!string.IsNullOrWhiteSpace(a.RecordingSource)) parts.Add($"místo/zdroj: {a.RecordingSource}");
        return string.Join(" · ", parts);
    }

    /// <summary>Ruční délka: „245“ (sekundy), „4:05“ nebo „1:02:03“. Null = prázdné nebo neplatné.</summary>
    public static double? ParseDuration(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Trim().Split(':');
        if (parts.Length > 3 || parts.Any(p => p.Length == 0 || p.Length > 6 || !p.All(char.IsAsciiDigit))) return null;
        double total = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            var v = int.Parse(parts[i], CultureInfo.InvariantCulture);
            if (i > 0 && v >= 60) return null;
            total = total * 60 + v;
        }
        return total;
    }

    /// <summary>Hodnota z &lt;input type="datetime-local"&gt; (místní čas) → UTC. Null = prázdné nebo neplatné.</summary>
    public static DateTimeOffset? ParseLocalInput(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!DateTime.TryParseExact(value.Trim(), ["yyyy-MM-ddTHH:mm", "yyyy-MM-ddTHH:mm:ss"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var local)) return null;
        if (local.Year < 1990) return null;
        return new DateTimeOffset(local, Zone.GetUtcOffset(local)).ToUniversalTime();
    }

    /// <summary>UTC → hodnota pro &lt;input type="datetime-local"&gt;.</summary>
    public static string ToLocalInput(DateTimeOffset? utc) =>
        utc is null ? "" : ToLocal(utc.Value).ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture);

    /// <summary>SHA-256 ve skupinách po 8 znacích (čitelnost a porovnání v tištěném dokumentu).</summary>
    public static string GroupHash(string? hex) =>
        string.IsNullOrEmpty(hex) ? "—" : string.Join(' ', Enumerable.Range(0, (hex.Length + 7) / 8).Select(i => hex.Substring(i * 8, Math.Min(8, hex.Length - i * 8))));

    /// <summary>Velikost souboru: „248,0 MB“, „1,25 GB“.</summary>
    public static string FormatSize(long bytes) =>
        bytes >= 1L << 30
            ? (bytes / (double)(1L << 30)).ToString("0.00", Culture) + " GB"
            : Math.Max(0.01, bytes / (double)(1L << 20)).ToString("0.0", Culture) + " MB";
}
