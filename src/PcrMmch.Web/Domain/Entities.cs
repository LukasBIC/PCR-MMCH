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
    /// <summary>Útvar (např. obvodní oddělení).</summary>
    public string? Unit { get; set; }
    /// <summary>Služební číslo.</summary>
    public string? ServiceNumber { get; set; }
}

public class AppRole : IdentityRole<Guid>
{
    public AppRole() { }
    public AppRole(string name) : base(name) { }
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
    /// <summary>Identifikace přestupce (osobní údaj – nelogovat, neposílat e-mailem).</summary>
    public string OffenderInfo { get; set; } = "";
    public string? Description { get; set; }
    public int ShredYear { get; set; }

    /// <summary>Druh přestupku zvolený PČR (po odeslání se nemění). Neurčeno = případy z doby před zavedením druhu.</summary>
    public OffenseKind OffenseKind { get; set; }

    public CaseStatus Status { get; set; }
    public Guid CreatedById { get; set; }
    public AppUser? CreatedBy { get; set; }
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
    /// Datum skartace (místní datum): den a měsíc odeslání na MMCH v platném roce skartace. Vzniká při odeslání,
    /// přepočítá se při změně roku skartace MMCH. Null = rozpracovaný případ.
    /// </summary>
    public DateOnly? ShredDate { get; set; }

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

    /// <summary>
    /// Platný rok skartace: úprava MMCH, jinak rok od PČR. Jen v paměti (vyžaduje načtené MmchInfo);
    /// v dotazech se používá <see cref="ShredYearEffective"/>.
    /// </summary>
    [System.ComponentModel.DataAnnotations.Schema.NotMapped]
    public int EffectiveShredYear => MmchInfo?.ShredYearOverride ?? ShredYear;

    /// <summary>Platný rok skartace pro dotazy EF (přeložitelné do SQL).</summary>
    public static readonly System.Linq.Expressions.Expression<Func<Case, int>> ShredYearEffective =
        c => c.MmchInfo != null && c.MmchInfo.ShredYearOverride != null ? c.MmchInfo.ShredYearOverride.Value : c.ShredYear;
}

/// <summary>
/// Změna roku skartace pracovníkem MMCH (historie). Údaj PČR v <see cref="Case.ShredYear"/> a ve snímku předání
/// zůstává beze změny; platný rok je v <see cref="MmchCaseInfo.ShredYearOverride"/>.
/// </summary>
public class ShredYearChange
{
    public long Id { get; set; }
    public Guid CaseId { get; set; }
    public int OldYear { get; set; }
    public int NewYear { get; set; }
    public string Reason { get; set; } = "";
    public DateTimeOffset ChangedAt { get; set; }
    public Guid ChangedById { get; set; }
}

/// <summary>Druh přestupku. Hodnoty 1 a 2 odpovídají bitům <see cref="MmchGroups"/>.</summary>
public enum OffenseKind
{
    /// <summary>Neurčeno – případy odeslané před zavedením druhu; vidí je obě skupiny MMCH.</summary>
    Unspecified = 0,
    Traffic = 1,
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

    // Potvrzení o převzetí (PDF) – vzniká při převzetí MMCH; SHA-256 po zápisu nelze změnit (trigger).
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
    /// <summary>Rok skartace upravený MMCH (null = platí rok od PČR). Historie změn je v <see cref="ShredYearChange"/>.</summary>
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
}
