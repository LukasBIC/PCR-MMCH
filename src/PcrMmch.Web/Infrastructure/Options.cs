namespace PcrMmch.Web.Infrastructure;

/// <summary>Vzhled a názvy organizací – mění se pro jiné město bez zásahu do kódu.</summary>
public class BrandingOptions
{
    public const string Section = "Branding";
    public string CityName { get; set; } = "Chomutov";
    public string RecipientName { get; set; } = "Magistrát města Chomutova";
    public string RecipientShort { get; set; } = "MMCH";
    public string LegalEntity { get; set; } = "Statutární město Chomutov";
    public string SenderName { get; set; } = "Policie České republiky";
    public string SenderShort { get; set; } = "PČR";
    /// <summary>Kratší tvar názvu předávající organizace pro hlavičku postranního panelu. Prázdné = <see cref="SenderName"/>.</summary>
    public string? SenderNameCompact { get; set; } = "Policie ČR";
    /// <summary>Cesta k logu/znaku (SVG/PNG/WebP/JPEG) na disku. Prázdné = v hlavičce jen ikona aplikace.</summary>
    public string? LogoPath { get; set; }

    /// <summary>
    /// Logo/znak pro PDF (protokol, potvrzení o převzetí): PNG nebo JPEG. Prázdné = LogoPath, pokud je PNG/JPEG
    /// (SVG do PDF vložit nelze). Bez použitelného souboru je hlavička PDF jen textová.
    /// </summary>
    public string? PdfLogoPath { get; set; }

    public string? PdfLogoFile()
    {
        foreach (var p in new[] { PdfLogoPath, LogoPath })
            if (!string.IsNullOrWhiteSpace(p) && File.Exists(p) && Path.GetExtension(p).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg")
                return p;
        return null;
    }

    /// <summary>Je nastavené a existuje vlastní logo s podporovanou příponou?</summary>
    public bool HasLogo() => !string.IsNullOrWhiteSpace(LogoPath) && File.Exists(LogoPath)
        && Path.GetExtension(LogoPath).ToLowerInvariant() is ".svg" or ".png" or ".webp" or ".jpg" or ".jpeg";

    public string SidebarSenderName => string.IsNullOrWhiteSpace(SenderNameCompact) ? SenderName : SenderNameCompact;
    public string NetworkLabel { get; set; } = "Privátní síť MAN";
    public string AppTitle { get; set; } = "Předávání videozáznamů";
    /// <summary>Volitelný pruh nad aplikací, např. „VÝVOJOVÉ PROSTŘEDÍ · SYNTETICKÁ DATA“. Prázdné = nezobrazit.</summary>
    public string? EnvironmentLabel { get; set; }
    /// <summary>Text v patičce postranního panelu (a přihlášení) vedle verze aplikace.</summary>
    public string Copyright { get; set; } = "OIT MMCH©2026";
    public BrandColors Colors { get; set; } = new();
}

public class BrandColors
{
    public string Primary { get; set; } = "#5186AA";
    public string PrimaryStrong { get; set; } = "#215B7C";
    public string Dark { get; set; } = "#1B4963";
    public string Light { get; set; } = "#B6D5E9";
    public string Lime { get; set; } = "#C8D200";
    public string Orange { get; set; } = "#F29400";

    /// <summary>Jen #RRGGBB – hodnota jde do CSS, nic jiného se nepropustí.</summary>
    public static bool IsValid(string? color) =>
        color is { Length: 7 } && color[0] == '#' && color.Skip(1).All(Uri.IsHexDigit);
}

/// <summary>
/// Nápověda (/Napoveda): kontakt na podporu, údaje o kořenové certifikační autoritě a umístění PDF návodů.
/// Vše je volitelné – co není nastavené, nápověda vynechá nebo odkáže na správce.
/// </summary>
public class HelpOptions
{
    public const string Section = "Help";
    public string? SupportName { get; set; }
    public string? SupportEmail { get; set; }
    public string? SupportPhone { get; set; }
    /// <summary>Např. „Po–Pá 7:30–15:30“.</summary>
    public string? SupportHours { get; set; }
    /// <summary>Název kořenové certifikační autority, kterou musí klienti důvěřovat (interní PKI).</summary>
    public string? RootCaName { get; set; }
    /// <summary>Odkaz ke stažení certifikátu kořenové CA (jen http/https), např. na intranetu.</summary>
    public string? RootCaUrl { get; set; }
    /// <summary>Otisk SHA-256 certifikátu kořenové CA pro ověření před importem.</summary>
    public string? RootCaFingerprint { get; set; }
    /// <summary>
    /// Adresář s PDF návody (navod-pcr.pdf, navod-mmch.pdf, navod-admin.pdf). Prázdné = návody přibalené v image
    /// (Help/ vedle aplikace). Pro jiné město lze návody přegenerovat a uložit např. do /data/napoveda.
    /// </summary>
    public string? GuidesPath { get; set; }

    public bool HasSupport => !string.IsNullOrWhiteSpace(SupportName) || !string.IsNullOrWhiteSpace(SupportEmail) || !string.IsNullOrWhiteSpace(SupportPhone);

    /// <summary>Odkaz na certifikát CA jen jako absolutní http(s) adresa – jinak se nezobrazí.</summary>
    public string? SafeRootCaUrl =>
        Uri.TryCreate(RootCaUrl?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) ? u.ToString() : null;
}

public class StorageOptions
{
    public const string Section = "Storage";
    /// <summary>Kořen trvalých dat (přílohy, protokoly, klíče). V kontejneru /data.</summary>
    public string Root { get; set; } = "/data";
    /// <summary>Maximální velikost jednoho souboru v MB.</summary>
    public long MaxFileSizeMb { get; set; } = 4096;
    /// <summary>Maximální součet velikostí příloh jednoho případu v MB.</summary>
    public long MaxCaseSizeMb { get; set; } = 16384;
    /// <summary>Minimální volné místo, které musí po nahrání zůstat (MB).</summary>
    public long MinFreeSpaceMb { get; set; } = 5120;
    /// <summary>Formáty, které aplikace umí ověřit podle obsahu (magické bajty).</summary>
    public static readonly string[] SupportedExtensions = [".mp4", ".mov", ".avi", ".mkv", ".zip", ".dav"];

    /// <summary>
    /// Seznam z konfigurace (Storage:AllowedExtensions:0, :1, …). Je to samostatná vlastnost bez výchozí hodnoty:
    /// ConfigurationBinder by prvky z konfigurace k poli s výchozí hodnotou připojil místo náhrady.
    /// </summary>
    [Microsoft.Extensions.Configuration.ConfigurationKeyName("AllowedExtensions")]
    public string[]? ConfiguredExtensions { get; set; }

    /// <summary>Povolené přípony: seznam z konfigurace výchozí nahrazuje (normalizovaný: malá písmena, s tečkou, bez duplicit).</summary>
    public string[] AllowedExtensions =>
        Normalize(ConfiguredExtensions) is { Length: > 0 } configured ? configured : SupportedExtensions;

    /// <summary>Nastavené přípony, které aplikace neumí ověřit podle obsahu (start s nimi selže).</summary>
    public string[] UnsupportedExtensions =>
        Normalize(ConfiguredExtensions).Except(SupportedExtensions).ToArray();

    private static string[] Normalize(string[]? list) => (list ?? [])
        .Select(e => e.Trim().ToLowerInvariant())
        .Where(e => e.Length > 0)
        .Select(e => e.StartsWith('.') ? e : "." + e)
        .Distinct()
        .ToArray();
    /// <summary>Nedokončené uploady starší než tento počet hodin se uklízí.</summary>
    public int StaleUploadHours { get; set; } = 24;

    public string FilesDir => Path.Combine(Root, "files");
    /// <summary>Karanténa zavirovaných / podezřelých souborů (soubor + popis .json); mimo dosah aplikace i uživatelů.</summary>
    public string QuarantineDir => Path.Combine(Root, "quarantine");
    public string ProtocolsDir => Path.Combine(Root, "protocols");
    public string ReceiptsDir => Path.Combine(Root, "receipts");
    public string TempDir => Path.Combine(Root, "tmp");
    public string KeysDir => Path.Combine(Root, "keys");
    public string MailDropDir => Path.Combine(Root, "maildrop");
}

/// <summary>Pravidla přístupu. Výchozí hodnoty jsou restriktivní; konečné nastavení musí potvrdit zadavatel.</summary>
public class AccessOptions
{
    public const string Section = "Access";
    /// <summary>
    /// "Own" = uživatel PČR vidí jen případy, které sám založil.
    /// "Unit" = vidí (a rozpracované může upravovat) i případy svého útvaru z číselníku (0.12.1); bez útvaru jen vlastní.
    /// "Organization" = vidí všechny případy PČR.
    /// </summary>
    public string PcrVisibility { get; set; } = "Own";
    public bool PcrVisibilityIsUnit => string.Equals(PcrVisibility, "Unit", StringComparison.OrdinalIgnoreCase);
    /// <summary>Smí PČR po odeslání číst metadata a protokol (bez videí)?</summary>
    public bool PcrCanViewAfterSubmit { get; set; } = true;
    public bool PcrVisibilityIsOrganization => string.Equals(PcrVisibility, "Organization", StringComparison.OrdinalIgnoreCase);
}

public class NotificationOptions
{
    public const string Section = "Notifications";
    /// <summary>Příjemci avíza o novém předání (adresy MMCH).</summary>
    public string[] Recipients { get; set; } = [];
    /// <summary>Příjemci avíz o dopravních přestupcích (skupina MMCH). Prázdné = <see cref="Recipients"/>.</summary>
    public string[] TrafficRecipients { get; set; } = [];
    /// <summary>Příjemci avíz o obecných přestupcích (skupina MMCH). Prázdné = <see cref="Recipients"/>.</summary>
    public string[] GeneralRecipients { get; set; } = [];
    /// <summary>
    /// Příjemci bezpečnostních avíz (vedoucí MMCH, bezpečnost): založení účtu, reset hesla, změna role.
    /// Avízo neobsahuje heslo ani údaje o případech.
    /// </summary>
    public string[] SecurityRecipients { get; set; } = [];
    /// <summary>Veřejná URL aplikace pro odkaz v avízu, např. https://zaznamy-pcr.chomutov.cz</summary>
    public string? PublicBaseUrl { get; set; }
    public int MaxAttempts { get; set; } = 20;
    /// <summary>Doručování fronty avíz na pozadí (vypíná se jen v testech, kde se fronta volá explicitně).</summary>
    public bool BackgroundDelivery { get; set; } = true;
}

public class SmtpOptions
{
    public const string Section = "Smtp";
    /// <summary>"Smtp" = odesílat přes SMTP server, "Pickup" = ukládat .eml do adresáře (vývoj/test), "None" = jen fronta.</summary>
    public string Mode { get; set; } = "None";
    public string? Host { get; set; }
    public int Port { get; set; } = 25;
    /// <summary>"None", "StartTls", "SslOnConnect", "Auto"</summary>
    public string Security { get; set; } = "StartTls";
    public string? UserName { get; set; }
    public string? Password { get; set; }
    public string From { get; set; } = "noreply@example.invalid";
    public string FromName { get; set; } = "Předávání videozáznamů";
}

/// <summary>
/// Skartace (od 0.10.0): datum skartace = datum odeslání na MMCH + <see cref="DefaultYears"/> let (MMCH ho může změnit).
/// Výmaz provádí jen denní úloha (žádné tlačítko). Bez <see cref="Enabled"/> běží úloha v režimu dry-run (jen výpis do logu).
/// </summary>
/// <summary>
/// Odesílání PDF protokolů do podatelny (0.13.0). Zapnutí a adresu mění administrátor v aplikaci (tabulka app_settings);
/// zde jen výchozí adresa pro formulář a limit velikosti přílohy.
/// </summary>
public class FilingOptions
{
    public const string Section = "Filing";
    /// <summary>Adresa předvyplněná v nastavení, dokud ji administrátor neuloží.</summary>
    public string DefaultAddress { get; set; } = "podatelna@chomutov.cz";
    /// <summary>
    /// Největší PDF, které se pošle (MB). Větší se neodešle (trvalá chyba, bez opakování) – zpráva s přílohou je v base64
    /// o ~37 % větší, proto drž limit pod limitem SMTP serveru. Pokud server hlásí SIZE, kontroluje se i ten.
    /// </summary>
    public int MaxAttachmentMb { get; set; } = 10;
    public long MaxAttachmentBytes => (long)MaxAttachmentMb * 1024 * 1024;
}

public class ShredOptions
{
    public const string Section = "Shred";
    public const int MaxDefaultYears = 100;
    /// <summary>Výchozí lhůta skartace v letech od odeslání (SHRED_DEFAULT_YEARS, 1–100, výchozí 3).</summary>
    public int DefaultYears { get; set; } = 3;
    /// <summary>Skutečný výmaz (SHRED_ENABLED). Výchozí false = dry-run do logu.</summary>
    public bool Enabled { get; set; }
    /// <summary>Místní čas denního běhu (HH:mm).</summary>
    public string RunAt { get; set; } = "03:00";
    /// <summary>Kolik dní předem se případ objeví v přehledu „K výmazu“ a v týdenním souhrnu.</summary>
    public int WarnDays { get; set; } = 30;
    /// <summary>Den týdne souhrnného e-mailu MMCH (Monday…Sunday).</summary>
    public DayOfWeek DigestDay { get; set; } = DayOfWeek.Monday;
    public bool DigestEnabled { get; set; } = true;
    /// <summary>Spuštění úlohy na pozadí (testy ji volají přímo).</summary>
    public bool BackgroundJob { get; set; } = true;

    public TimeOnly RunAtTime => TimeOnly.TryParse(RunAt, System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : new TimeOnly(3, 0);
}

public class SecurityOptions
{
    public const string Section = "Security";
    public int SessionIdleMinutes { get; set; } = 30;
    /// <summary>Absolutní platnost přihlášení bez ohledu na aktivitu (hodiny); 0 = bez limitu.</summary>
    public int SessionAbsoluteHours { get; set; } = 10;
    public int MaxFailedLogins { get; set; } = 5;
    public int LockoutMinutes { get; set; } = 15;
    /// <summary>Nejvýše tolik pokusů o přihlášení (POST) z jedné IP adresy za okno; 0 = bez omezení.
    /// Pozor na NAT: všichni uživatelé za jednou adresou sdílejí limit.</summary>
    public int LoginAttemptsPerWindow { get; set; } = 20;
    public int LoginWindowSeconds { get; set; } = 60;
    /// <summary>Kolik událostí „přístup odepřen“ za minutu se zapíše do auditu za jednoho uživatele/adresu; 0 = vše.</summary>
    public int AccessDeniedAuditPerMinute { get; set; } = 30;
    /// <summary>Sítě/proxy, ze kterých se přijímají X-Forwarded-* hlavičky (CIDR).</summary>
    public string[] TrustedProxyNetworks { get; set; } = ["127.0.0.1/32", "::1/128"];
    /// <summary>Vyžadovat Secure cookie (za HTTPS proxy true).</summary>
    public bool RequireHttpsCookies { get; set; } = true;
}

/// <summary>
/// Oddělení databázových rolí (N2). Používá jen příkaz <c>migrate</c>, který běží s ConnectionStrings:Owner
/// (vlastník schématu); aplikace se připojuje přes ConnectionStrings:Default jako <see cref="AppRole"/>.
/// Bez AppRole migrate role nespravuje (vývoj/testy s jedním účtem).
/// </summary>
public class DatabaseOptions
{
    public const string Section = "Database";
    /// <summary>Jméno aplikační role, např. pcrmmch_app.</summary>
    public string? AppRole { get; set; }
    /// <summary>Heslo aplikační role – nastaví se při každém migrate (tím se dá i rotovat).</summary>
    public string? AppRolePassword { get; set; }
    /// <summary>
    /// Skartační role: jediná smí mazat odeslané případy, předání, evidenci a historii (trigger + granty).
    /// Používá ji jen skartační úloha. Bez hesla se role nezaloží a úloha běží jen jako dry-run.
    /// </summary>
    public string ShredRole { get; set; } = "pcrmmch_shred";
    public string? ShredRolePassword { get; set; }
}

/// <summary>Texty předávacího protokolu.</summary>
public class ProtocolOptions
{
    public const string Section = "Protocol";
    public const string DefaultPurpose =
        "Předání podkladů (videozáznamů) pro řízení o přestupku podle zákona č. 250/2016 Sb., o odpovědnosti za přestupky a řízení o nich.";

    /// <summary>Sekce „Účel a právní základ“. Prázdné = <see cref="DefaultPurpose"/>.</summary>
    public string? Purpose { get; set; }

    public string EffectivePurpose => string.IsNullOrWhiteSpace(Purpose) ? DefaultPurpose : Purpose.Trim();
}

/// <summary>
/// Elektronická pečeť PAdES (Seal:*). Bez cesty k .pfx se PDF vytváří bez pečeti. Heslo se nikdy neloguje ani nevypisuje.
/// </summary>
public class SealOptions
{
    public const string Section = "Seal";
    /// <summary>Cesta k certifikátu PKCS#12 (.pfx) uvnitř kontejneru, např. /data/secrets/pecet.pfx. Prázdné = bez pečeti.</summary>
    public string? PfxPath { get; set; }
    /// <summary>Heslo k .pfx (jen z prostředí / .env).</summary>
    public string? PfxPassword { get; set; }
    /// <summary>URL autority časových razítek (RFC 3161) pro PAdES-B-T. Prázdné = PAdES-B-B bez razítka.</summary>
    public string? TsaUrl { get; set; }
    public int TsaTimeoutSeconds { get; set; } = 15;
    /// <summary>Přihlášení k TSA (HTTP Basic, např. placená služba certifikační autority). Prázdné = bez přihlášení.</summary>
    public string? TsaUsername { get; set; }
    /// <summary>Heslo k TSA – tajemství, jen z .env; nikdy se neloguje. Posílá se jen přes HTTPS.</summary>
    public string? TsaPassword { get; set; }
    /// <summary>
    /// Soubor s certifikáty CA (PEM nebo DER) pro HTTPS spojení k TSA, např. /data/ca/smch-int-ca.pem. Prázdné = systémové
    /// úložiště kontejneru. Nastavené = TSA se ověřuje VÝHRADNĚ proti kořenovým (self-signed) certifikátům ze souboru;
    /// ostatní certifikáty v souboru slouží jako mezilehlé.
    /// </summary>
    public string? TsaCaFile { get; set; }
    /// <summary>Kolik dní před koncem platnosti certifikátu upozorní přehled administrace.</summary>
    public int WarnDays { get; set; } = 30;

    public bool Configured => !string.IsNullOrWhiteSpace(PfxPath);

    /// <summary>TSA URL jen absolutní http/https, jinak null.</summary>
    public Uri? SafeTsaUrl =>
        Uri.TryCreate(TsaUrl?.Trim(), UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) ? u : null;

    /// <summary>Bez hesla – pro případné ladicí výpisy.</summary>
    public override string ToString() => $"Seal(PfxPath={PfxPath}, Tsa={(SafeTsaUrl is null ? "vypnuto" : SafeTsaUrl.Host)}, TsaLogin={TsaLogin})";

    public bool TsaLogin => !string.IsNullOrWhiteSpace(TsaUsername);
}

/// <summary>Antivirová kontrola nahraných souborů přes clamd (ClamAV), od 0.12.0. Viz docs/ANTIVIR.md.</summary>
public class AntivirusOptions
{
    public const string Section = "Antivirus";
    /// <summary>Zapnuto: každý soubor se po nahrání kontroluje; odeslat a stáhnout jde jen „Čistý“. Vypnuto = stav „Nekontrolováno“.</summary>
    public bool Enabled { get; set; }
    public string Host { get; set; } = "clamav";
    public int Port { get; set; } = 3310;
    /// <summary>Nejdelší doba kontroly jednoho souboru (s) – včetně přenosu do clamd. 4 GB video trvá řádově minuty.</summary>
    public int TimeoutSeconds { get; set; } = 900;
    public int ConnectTimeoutSeconds { get; set; } = 5;
    /// <summary>Po jaké době zkusit znovu, když clamd neodpovídá (s).</summary>
    public int RetrySeconds { get; set; } = 60;
    /// <summary>Po kolika vypršeních času se soubor označí „Chyba kontroly“ (nedostupný clamd se zkouší bez omezení).</summary>
    public int MaxTimeouts { get; set; } = 3;
    /// <summary>
    /// Největší soubor, který clamd přijme (MB) – musí odpovídat StreamMaxLength v deploy/clamav/clamd.conf. Při zapnutém
    /// antiviru je to zároveň horní mez velikosti souboru (větší by nešel zkontrolovat).
    /// </summary>
    public long MaxFileSizeMb { get; set; } = 4000;
    /// <summary>ZIP: nejvýš rozbalených dat celkem včetně vnořených archivů (MB); víc = ZIP bomba.</summary>
    public long ZipMaxUncompressedMb { get; set; } = 4000;
    /// <summary>ZIP: nejvýš souborů celkem včetně vnořených archivů.</summary>
    public int ZipMaxEntries { get; set; } = 10000;
    /// <summary>ZIP: nejvýš úrovní vnořených archivů (archiv v archivu).</summary>
    public int ZipMaxDepth { get; set; } = 8;
    /// <summary>Upozornění v přehledu správce, když je virová databáze starší (hodiny).</summary>
    public int DatabaseMaxAgeHours { get; set; } = 48;
    /// <summary>False = pracovník na pozadí neběží (testy volají AntivirusScanner přímo).</summary>
    public bool BackgroundWorker { get; set; } = true;
}
