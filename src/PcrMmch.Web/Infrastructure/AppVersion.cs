using System.Reflection;

namespace PcrMmch.Web.Infrastructure;

/// <summary>
/// Verze aplikace: sémantická verze z csproj (&lt;Version&gt;) + krátká git revize ze sestavení.
/// Revize: z InformationalVersion („0.1.0+&lt;sha&gt;“, Dockerfile předává SourceRevisionId=GIT_REVISION),
/// jinak z proměnné APP_REVISION. Zkracuje se na 12 znaků jako tag image z deploy/build-image.sh.
/// </summary>
public static class AppVersion
{
    public const int RevisionLength = 12;

    public static readonly (string Version, string? Revision) Current =
        Parse(typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            Environment.GetEnvironmentVariable("APP_REVISION"));

    public static string Version => Current.Version;
    public static string? Revision => Current.Revision;

    /// <summary>Např. „verze 0.1.0 (8577c84e1f2a)“.</summary>
    public static string Display => Format(Current);

    public static string Format((string Version, string? Revision) v) =>
        v.Revision is null ? $"verze {v.Version}" : $"verze {v.Version} ({v.Revision})";

    public static (string Version, string? Revision) Parse(string? informational, string? envRevision)
    {
        var parts = (informational ?? "0.0.0").Split('+', 2);
        var rev = parts.Length == 2 ? parts[1] : envRevision;
        rev = rev?.Trim();
        if (string.IsNullOrEmpty(rev) || rev == "unknown") rev = null;
        else if (rev.Length > RevisionLength && rev.All(Uri.IsHexDigit)) rev = rev[..RevisionLength];
        return (parts[0], rev);
    }
}
