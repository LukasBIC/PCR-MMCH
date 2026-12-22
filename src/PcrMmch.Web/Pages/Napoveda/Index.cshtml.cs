using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Pages.Napoveda;

/// <summary>
/// Nápověda. Bez přihlášení jen přihlášení, časté dotazy a kontakt; přihlášený uživatel navíc část své role
/// (a odkaz na PDF návod své role). Obsah je statický, názvy organizací a limity jdou z konfigurace.
/// </summary>
public class IndexModel(
    IOptions<BrandingOptions> branding, IOptions<HelpOptions> help, IOptions<StorageOptions> storage,
    IOptions<SecurityOptions> security, IOptions<AccessOptions> access, IOptions<NotificationOptions> notifications,
    IOptions<ShredOptions> shred, IOptions<SealOptions> seal, IOptions<AntivirusOptions> antivirus) : PageModel
{
    /// <summary>Antivirová kontrola zapnutá (soubory se kontrolují, odeslat jde jen „Čistý“).</summary>
    public bool AntivirusEnabled => antivirus.Value.Enabled;
    /// <summary>Skutečný limit jednoho souboru (se zapnutým antivirem nejvýš jeho limit).</summary>
    public long MaxFileSizeMb => AntivirusEnabled ? Math.Min(storage.Value.MaxFileSizeMb, antivirus.Value.MaxFileSizeMb) : storage.Value.MaxFileSizeMb;
    /// <summary>Protokoly se pečetí (nastaven certifikát pečeti).</summary>
    public bool SealEnabled => !string.IsNullOrWhiteSpace(seal.Value.PfxPath);
    public BrandingOptions B => branding.Value;
    public HelpOptions Help => help.Value;
    public StorageOptions Storage => storage.Value;
    public SecurityOptions Security => security.Value;
    public AccessOptions Access => access.Value;
    public int ShredWarnDays => shred.Value.WarnDays;
    public int ShredDefaultYears => shred.Value.DefaultYears;
    /// <summary>Výchozí lhůta skartace slovy: „1 rok“, „3 roky“, „5 let“.</summary>
    public string ShredYearsText => Infrastructure.CaseDisplay.Years(shred.Value.DefaultYears);
    public string? PublicUrl => string.IsNullOrWhiteSpace(notifications.Value.PublicBaseUrl) ? null : notifications.Value.PublicBaseUrl.TrimEnd('/');

    /// <summary>Role přihlášeného uživatele (null = nepřihlášený nebo s dočasným heslem – vidí jen obecnou část).</summary>
    public string? Role { get; private set; }
    public bool SignedIn { get; private set; }
    public bool GuideAvailable { get; private set; }

    public void OnGet()
    {
        SignedIn = User.Identity?.IsAuthenticated == true;
        if (SignedIn && !User.HasClaim(AppClaims.MustChangePassword, "1"))
            Role = Roles.All.FirstOrDefault(User.IsInRole);
        GuideAvailable = Role is not null && HelpGuides.Find(Help, Role) is not null;
    }

    public static string Size(long mb) => mb >= 1024 && mb % 1024 == 0 ? $"{mb / 1024} GB" : $"{mb:N0} MB";

    public string Extensions => string.Join(", ", Storage.AllowedExtensions.Select(e => e.TrimStart('.').ToUpperInvariant()));

    /// <summary>Záznamy Dahua (.dav) jsou povolené (výchozí od 0.14.0; konfigurace je může vynechat).</summary>
    public bool DavAllowed => Storage.AllowedExtensions.Contains(".dav", StringComparer.OrdinalIgnoreCase);

    public static string RoleAnchor(string role) => HelpGuides.Slugs[role];
}
