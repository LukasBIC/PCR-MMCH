using System.Globalization;

namespace PcrMmch.Web.Infrastructure;

/// <summary>Časy se ukládají v UTC, zobrazují v místním čase (Europe/Prague) v českém formátu.</summary>
public static class AppTime
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Prague");
    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("cs-CZ");

    public static DateTimeOffset ToLocal(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, Zone);

    public static int CurrentYear(TimeProvider time) => ToLocal(time.GetUtcNow()).Year;

    /// <summary>Např. „10. 11. 2026 · 09:42“.</summary>
    public static string Format(DateTimeOffset? utc) =>
        utc is null ? "—" : ToLocal(utc.Value).ToString("d. M. yyyy · HH:mm", Culture);

    public static string FormatDate(DateTimeOffset? utc) =>
        utc is null ? "—" : ToLocal(utc.Value).ToString("d. M. yyyy", Culture);

    /// <summary>Velikost souboru: „248,0 MB“, „1,25 GB“.</summary>
    public static string FormatSize(long bytes) =>
        bytes >= 1L << 30
            ? (bytes / (double)(1L << 30)).ToString("0.00", Culture) + " GB"
            : Math.Max(0.01, bytes / (double)(1L << 20)).ToString("0.0", Culture) + " MB";
}
