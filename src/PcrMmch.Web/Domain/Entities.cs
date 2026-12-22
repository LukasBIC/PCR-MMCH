using Microsoft.AspNetCore.Identity;

namespace PcrMmch.Web.Domain;

/// <summary>Názvy rolí. Role jsou zároveň „organizací“ uživatele.</summary>
public static class Roles
{
    public const string Admin = "Admin";
    public const string Pcr = "Pcr";
    public const string Mmch = "Mmch";
    public static readonly string[] All = [Admin, Pcr, Mmch];
}

public class AppUser : IdentityUser<Guid>
{
    /// <summary>Skupiny MMCH (druhy přestupků, které uživatel MMCH vidí). Bez skupiny nevidí žádný případ.</summary>
    public MmchGroups MmchGroups { get; set; }

    public string FullName { get; set; } = "";
    public bool IsActive { get; set; } = true;
    public bool MustChangePassword { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastLoginAt { get; set; }

    // Profil předávajícího (uživatel PČR; vyplňuje administrátor). Telefon a e-mail jsou ve sloupcích Identity
    // (PhoneNumber, Email). Údaje se při odeslání zkopírují do neměnného snímku předání a do protokolu.
    /// <summary>
    /// Název útvaru do protokolu (např. obvodní oddělení). Od 0.12.1 se plní z číselníku <see cref="PcrUnit"/>
    /// (<see cref="UnitId"/>); u účtů bez útvaru z číselníku může zůstat starší text.
    /// </summary>
    public string? Unit { get; set; }
    /// <summary>Útvar PČR z číselníku – určuje viditelnost případů v režimu Access:PcrVisibility=Unit.</summary>
    public Guid? UnitId { get; set; }
    public PcrUnit? PcrUnit { get; set; }
    /// <summary>Služební číslo.</summary>
    public string? ServiceNumber { get; set; }

    /// <summary>
    /// Čas smazání účtu administrátorem (0.11.0). Účet s vazbami (případy, předání, audit) se nemaže, ale anonymizuje:
    /// login „smazany-…“, jméno „Smazaný uživatel“, bez e-mailu, hesla a skupin, trvale zablokovaný. Audit si
    /// původní login drží ve vlastních záznamech a zobrazí „Smazaný uživatel (původně …)“.
    /// </summary>
    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>Útvar PČR (číselník spravuje administrátor). Uživatelé PČR téhož útvaru vidí případy útvaru (režim Unit).</summary>
public class PcrUnit
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Neaktivní útvar nelze přiřadit dalším uživatelům; viditelnost existujících případů se nemění.</summary>
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; }
}

/// <summary>Historie hashů hesel (ZoKB: nové heslo nesmí být shodné s posledními 5). Jen hash, nikdy heslo.</summary>
public class PasswordHistory
{
    public long Id { get; set; }
    public Guid UserId { get; set; }
    public string PasswordHash { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public class AppRole : IdentityRole<Guid>
{
    public AppRole() { }
    public AppRole(string name) : base(name) { }
}

/// <summary>Přestupce u případu (0.14.0). Případ jich může mít více; pořadí určuje Position (0 = první).</summary>
public class CaseOffender
{
    public Guid Id { get; set; }
    public Guid CaseId { get; set; }
    public int Position { get; set; }
    /// <summary>Příjmení (povinné).</summary>
    public string Surname { get; set; } = "";
    public string? GivenName { get; set; }
    public DateOnly? BirthDate { get; set; }

    /// <summary>„PŘÍJMENÍ Jméno“.</summary>
    public string Name => Infrastructure.CaseDisplay.OffenderName(Surname, GivenName);
}

public enum CaseStatus
{
    /// <summary>Rozpracováno na PČR, MMCH nevidí.</summary>
    Draft = 0,
    /// <summary>Odesláno, pro PČR uzamčeno, čeká na převzetí MMCH.</summary>
    Submitted = 1,
    /// <summary>Převzetí potvrzeno pracovníkem MMCH.</summary>
    Received = 2,
}

public class Case
{
    public Guid Id { get; set; }
    /// <summary>Číslo jednací PČR.</summary>
    public string CaseNumber { get; set; } = "";
    public string Title { get; set; } = "";
    // Přestupci (osobní údaje – nelogovat, neposílat e-mailem). Do 0.9.x jedno pole „offender_info“, 0.10.0 příjmení /
    // jméno / datum narození v cases, od 0.14.0 seznam v case_offenders (alespoň jeden, pořadí Position).
    public List<CaseOffender> Offenders { get; set; } = [];

    /// <summary>Přestupci v pořadí zadání (kolekce musí být načtená – Include).</summary>
    public IReadOnlyList<CaseOffender> OrderedOffenders => Offenders.OrderBy(o => o.Position).ToList();

    /// <summary>První přestupce (pro krátký přehled); null = zatím žádný.</summary>
    public CaseOffender? PrimaryOffender => Offenders.OrderBy(o => o.Position).FirstOrDefault();

    public string? Description { get; set; }

    /// <summary>
    /// Zastaralé: rok skartace zadávaný PČR do verze 0.9.x (případy odeslané od 0.10.0 mají rok data skartace,
    /// rozpracované null). Platí jen <see cref="ShredDate"/>.
    /// </summary>
    public int? ShredYear { get; set; }

    /// <summary>Druh přestupku zvolený PČR (po odeslání se nemění). Neurčeno = případy z doby před zavedením druhu.</summary>
    public OffenseKind OffenseKind { get; set; }

    public CaseStatus Status { get; set; }
    public Guid CreatedById { get; set; }
    public AppUser? CreatedBy { get; set; }
    /// <summary>
    /// Útvar PČR autora v okamžiku založení (0.12.1). Případ zůstává útvaru i po přeřazení autora; null = autor
    /// neměl útvar (vidí ho jen autor).
    /// </summary>
    public Guid? PcrUnitId { get; set; }
    public PcrUnit? PcrUnit { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    public DateTimeOffset? ReceivedAt { get; set; }
    public Guid? ReceivedById { get; set; }
    public AppUser? ReceivedBy { get; set; }

    /// <summary>Pozastavení skartace (např. probíhající řízení).</summary>
    public bool RetentionHold { get; set; }
    public string? RetentionHoldReason { get; set; }

    /// <summary>
    /// Zastaralé (pravidlo do 0.9.0: výmaz obsahu se zachováním záznamu). Od 0.9.1 skartace maže celý případ;
    /// sloupec zůstává kvůli případným starým záznamům a kontrolám přístupu.
    /// </summary>
    public DateTimeOffset? PurgedAt { get; set; }

    /// <summary>
    /// Platné datum skartace (místní datum). Od 0.10.0 vzniká při odeslání: datum odeslání + Shred:DefaultYears
    /// (29. 2. → 28. 2.); MMCH ho může změnit (historie v <see cref="ShredYearChanges"/>). Null = rozpracovaný případ.
    /// </summary>
    public DateOnly? ShredDate { get; set; }

    /// <summary>
    /// Datum skartace určené při odeslání (to, které je v předávacím protokolu a které vidí PČR). Změny MMCH ho nemění.
    /// U předání do 0.9.x dopočteno migrací z roku zadaného PČR.
    /// </summary>
    public DateOnly? InitialShredDate { get; set; }

    public List<Attachment> Attachments { get; set; } = [];
    public Handover? Handover { get; set; }
    public MmchCaseInfo? MmchInfo { get; set; }
    public List<ShredYearChange> ShredYearChanges { get; set; } = [];
    public List<OffenseKindChange> OffenseKindChanges { get; set; } = [];

    /// <summary>Platný druh přestupku: zařazení/oprava MMCH, jinak údaj PČR. Jen v paměti (vyžaduje načtené MmchInfo).</summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public OffenseKind EffectiveOffenseKind => MmchInfo?.OffenseKindOverride ?? OffenseKind;

    /// <summary>Platný druh přestupku pro dotazy EF (přeložitelné do SQL).</summary>
    public static readonly System.Linq.Expressions.Expression<Func<Case, OffenseKind>> OffenseKindEffective =
        c => c.MmchInfo != null && c.MmchInfo.OffenseKindOverride != null ? c.MmchInfo.OffenseKindOverride.Value : c.OffenseKind;

}

/// <summary>
/// Změna skartace pracovníkem MMCH (historie, tabulka shred_year_changes). Do 0.9.x se měnil rok (s důvodem),
/// od 0.10.0 přímo datum (<see cref="OldDate"/> → <see cref="NewDate"/>, bez důvodu; roky = roky těchto dat).
/// Údaj ve snímku předání zůstává beze změny; platné datum je v <see cref="Case.ShredDate"/>.
/// </summary>
public class ShredYearChange
{
    public long Id { get; set; }
    public Guid CaseId { get; set; }
    public int OldYear { get; set; }
    public int NewYear { get; set; }
    /// <summary>Původní datum skartace (změny od 0.10.0; u starších změn roku null).</summary>
    public DateOnly? OldDate { get; set; }
    /// <summary>Nové datum skartace (změny od 0.10.0).</summary>
    public DateOnly? NewDate { get; set; }
    /// <summary>Důvod (jen změny roku do 0.9.x; od 0.10.0 se nezadává).</summary>
    public string? Reason { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
    public Guid ChangedById { get; set; }
}

/// <summary>Druh přestupku. Hodnoty 1 a 2 odpovídají bitům <see cref="MmchGroups"/>.</summary>
public enum OffenseKind
{
    /// <summary>Neurčeno – případy odeslané před zavedením druhu; vidí je obě skupiny MMCH.</summary>
    Unspecified = 0,
    Traffic = 1,
    /// <summary>„Obecný a ostatní“ (interní kód beze změny kvůli uloženým datům).</summary>
    General = 2,
}

/// <summary>Skupiny uživatelů MMCH podle druhu přestupku (uživatel může být v obou).</summary>
[Flags]
public enum MmchGroups
{
    None = 0,
    Traffic = 1,
    General = 2,
}

/// <summary>Historie zařazení a oprav druhu přestupku pracovníkem MMCH (aplikace smí jen přidávat).</summary>
public class OffenseKindChange
{
    public long Id { get; set; }
    public Guid CaseId { get; set; }
    public OffenseKind OldKind { get; set; }
    public OffenseKind NewKind { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset ChangedAt { get; set; }
    public Guid ChangedById { get; set; }
}

public enum AttachmentStatus
{
    Uploading = 0,
    Complete = 1,
    Failed = 2,
}

/// <summary>Výsledek antivirové kontroly přílohy (od 0.12.0). Odeslat ani stáhnout lze jen soubor, který je <see cref="Attachment.Released"/>.</summary>
public enum ScanStatus
{
    /// <summary>Kontroluje se – čeká na antivir (i když clamd neběží; zkouší se znovu).</summary>
    Pending = 0,
    /// <summary>Bez nálezu.</summary>
    Clean = 1,
    /// <summary>Zavirovaný nebo podezřelý (šifrovaný / nečitelný archiv, ZIP bomba) – soubor je v karanténě.</summary>
    Infected = 2,
    /// <summary>Kontrolu nešlo dokončit (chyba clamd, opakovaně vypršel čas) – blokováno.</summary>
    Error = 3,
    /// <summary>Nekontrolováno: soubor z doby bez antiviru nebo antivir vypnutý (Antivirus:Enabled=false).
    /// Po zapnutí antiviru se vrátí do stavu Pending.</summary>
    NotScanned = 4,
}

public class Attachment
{
    public Guid Id { get; set; }
    public Guid CaseId { get; set; }
    public Case? Case { get; set; }
    /// <summary>Původní název souboru – pouze metadata, nikdy se nepoužije jako cesta.</summary>
    public string OriginalFileName { get; set; } = "";
    /// <summary>Interní relativní cesta v úložišti (generovaná).</summary>
    public string StorageKey { get; set; } = "";
    public string ContentType { get; set; } = "application/octet-stream";
    public long DeclaredSize { get; set; }
    public long SizeBytes { get; set; }
    public string? Sha256 { get; set; }
    public AttachmentStatus Status { get; set; }
    /// <summary>Důvod selhání nahrávání (pro uživatele, bez osobních údajů).</summary>
    public string? FailureReason { get; set; }
    public Guid UploadedById { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }

    // Volitelné údaje o záznamu (průvodce PČR, krok 2) – součást snímku a protokolu.
    /// <summary>Délka videa v sekundách (zjištěná z hlavičky souboru, nebo zadaná ručně).</summary>
    public double? DurationSeconds { get; set; }
    /// <summary>Délku zadal uživatel (z hlavičky souboru ji nešlo zjistit).</summary>
    public bool DurationManual { get; set; }
    /// <summary>Datum a čas pořízení záznamu (UTC).</summary>
    public DateTimeOffset? RecordedAt { get; set; }
    /// <summary>Místo nebo zdroj záznamu (např. kamera, adresa).</summary>
    public string? RecordingSource { get; set; }
    public string? Note { get; set; }

    // Antivirová kontrola (0.12.0).
    public ScanStatus ScanStatus { get; set; } = ScanStatus.NotScanned;
    /// <summary>Název nálezu (např. Eicar-Test-Signature, Heuristics.Encrypted.Zip) nebo popis chyby kontroly.</summary>
    public string? ScanResult { get; set; }
    /// <summary>Kdo kontroloval: „ClamAV 1.5.5/28215“ (verze a číslo virové databáze).</summary>
    public string? ScanEngine { get; set; }
    public DateTimeOffset? ScannedAt { get; set; }
    /// <summary>Neúspěšné pokusy (antivir nedostupný / vypršel čas) – pro informaci a omezení opakování po vypršení času.</summary>
    public int ScanAttempts { get; set; }

    /// <summary>ZIP archiv (ne video) – jen ke stažení, nikdy se nepřehrává ani nerozbaluje.</summary>
    public bool IsArchive => ContentType == "application/zip";

    /// <summary>Záznam Dahua (.dav, 0.14.0) – jen ke stažení, otevírá se přehrávačem Dahua (Smart Player).</summary>
    public bool IsDav => ContentType == Services.VideoSignature.DavContentType;

    /// <summary>Smí se odeslat a stáhnout: kontrola bez nálezu, nebo antivir vypnutý (NotScanned).</summary>
    public bool Released => Status == AttachmentStatus.Complete && ScanStatus is ScanStatus.Clean or ScanStatus.NotScanned;
}

/// <summary>Neměnný záznam o předání. Vzniká právě jednou pro případ.</summary>
public class Handover
{
    public Guid Id { get; set; }
    public Guid CaseId { get; set; }
    public Case? Case { get; set; }
    public long SequenceNumber { get; set; }
    /// <summary>Lidsky čitelné číslo předání, např. PRE-2026-000001.</summary>
    public string Number { get; set; } = "";
    public DateTimeOffset SubmittedAt { get; set; }
    public Guid SubmittedById { get; set; }
    public string SubmittedByName { get; set; } = "";
    /// <summary>JSON snímek předaných údajů v okamžiku odeslání.</summary>
    public string SnapshotJson { get; set; } = "";
    public string ProtocolStorageKey { get; set; } = "";
    public string ProtocolSha256 { get; set; } = "";

    // Potvrzení o převzetí (PDF) – vznikalo při převzetí MMCH do verze 0.9.x; od 0.10.0 se negeneruje, starší
    // potvrzení zůstávají stažitelná. SHA-256 po zápisu nelze změnit (trigger).
    public string? ReceiptStorageKey { get; set; }
    public string? ReceiptSha256 { get; set; }
    public DateTimeOffset? ReceiptCreatedAt { get; set; }
}

/// <summary>Interní evidence MMCH – oddělená od původních údajů PČR.</summary>
public class MmchCaseInfo
{
    public Guid CaseId { get; set; }
    public string? EspisNumber { get; set; }
    public string? Note { get; set; }
    /// <summary>Zastaralé: rok skartace upravený MMCH do 0.9.x (od 0.10.0 se mění přímo <see cref="Case.ShredDate"/>).</summary>
    public int? ShredYearOverride { get; set; }
    /// <summary>Druh přestupku zařazený nebo opravený MMCH (null = platí údaj PČR). Historie v <see cref="OffenseKindChange"/>.</summary>
    public OffenseKind? OffenseKindOverride { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid UpdatedById { get; set; }
}

/// <summary>Běh skartační úlohy (jen počty a stav, bez obsahu případů).</summary>
public class ShredRun
{
    public long Id { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    /// <summary>Jen výpis do logu (SHRED_ENABLED=false nebo chybí skartační DB role) – nic se nemazalo.</summary>
    public bool DryRun { get; set; }
    /// <summary>Případy po termínu skartace (bez rozpracovaných).</summary>
    public int Due { get; set; }
    public int Deleted { get; set; }
    /// <summary>Po termínu, ale MMCH je dosud nepřevzalo – výmaz se neprovede.</summary>
    public int BlockedNotReceived { get; set; }
    /// <summary>Po termínu, ale skartace je pozastavená.</summary>
    public int Held { get; set; }
    public int Failed { get; set; }
    /// <summary>Souhrnné upozornění MMCH (týdenní) bylo při tomto běhu zařazeno do fronty.</summary>
    public bool DigestQueued { get; set; }
    public string? Error { get; set; }
}

public class AuditEvent
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; }
    public Guid? UserId { get; set; }
    public string UserName { get; set; } = "";
    public string Action { get; set; } = "";
    public Guid? CaseId { get; set; }
    /// <summary>Krátký popis objektu (např. číslo předání). Bez osobních údajů.</summary>
    public string? Target { get; set; }
    public string? Detail { get; set; }
    public string? IpAddress { get; set; }
    public bool Success { get; set; } = true;
}

public enum OutboxStatus
{
    Pending = 0,
    Sent = 1,
    Failed = 2,
}

/// <summary>Druh zprávy – určuje příjemce (avíza o předání vs. bezpečnostní avíza o změnách účtů).</summary>
public enum OutboxKind
{
    Handover = 0,
    Security = 1,
    /// <summary>Týdenní souhrn případů ke skartaci pro MMCH (bez osobních údajů).</summary>
    ShredDigest = 2,
    /// <summary>Upozornění přímo uživateli na jeho účet („Vaše heslo bylo změněno“).</summary>
    UserNotice = 3,
    /// <summary>
    /// Zapečetěný PDF protokol do podatelny / spisové služby (0.13.0). PDF se přikládá až při doručení z úložiště
    /// (ověřené SHA-256); CaseId null = testovací e-mail z administrace s testovacím PDF.
    /// </summary>
    Filing = 4,
}

/// <summary>
/// Nastavení měnitelné administrátorem za běhu (bez restartu), klíč → hodnota (0.13.0). Chybějící záznam = výchozí hodnota
/// v kódu. Změny se auditují.
/// </summary>
public class AppSetting
{
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; }
    public Guid? UpdatedById { get; set; }
}

public class OutboxEmail
{
    public Guid Id { get; set; }
    public OutboxKind Kind { get; set; } = OutboxKind.Handover;
    public DateTimeOffset CreatedAt { get; set; }
    public string To { get; set; } = "";
    public string Subject { get; set; } = "";
    public string Body { get; set; } = "";
    public OutboxStatus Status { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public DateTimeOffset? SentAt { get; set; }
    public string? LastError { get; set; }
    public Guid? CaseId { get; set; }
    /// <summary>
    /// Adresát avíza o předání (uživatel MMCH ze skupiny podle druhu, 0.11.0) – podle něj se pozná, že avízo k případu
    /// už dostal (max. 1 e-mail na případ). Null = záložní adresy z konfigurace nebo starší avíza.
    /// </summary>
    public Guid? RecipientUserId { get; set; }
}
