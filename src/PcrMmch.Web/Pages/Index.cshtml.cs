using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services;

namespace PcrMmch.Web.Pages;

/// <summary>Rozcestník podle role. Funkce případů přibudou v dalších krocích (CLAUDE.md bod 7.4–7.8).</summary>
public class IndexModel(AppDbContext db, CaseAccessService access, TimeProvider time, Microsoft.Extensions.Options.IOptions<StorageOptions> storage, PcrMmch.Web.Services.Admin.RetentionService retention,
    IFreeSpaceProbe freeSpace, PcrMmch.Web.Services.Mail.OutboxService outbox, PcrMmch.Web.Services.Handovers.SealService sealService) : PageModel
{
    public PcrMmch.Web.Services.Handovers.SealStatus? Seal { get; private set; }
    public bool SealExpiresSoon { get; private set; }
    public string? Role { get; private set; }
    public Dictionary<string, int> UsersByRole { get; private set; } = [];
    public int ActiveUsers { get; private set; }

    // Admin – provozní přehled (bez obsahu případů).
    public int CaseCount { get; private set; }
    public int AuditLast24h { get; private set; }
    public int OutboxPending { get; private set; }
    public int OutboxFailed { get; private set; }
    public int RetentionCandidates { get; private set; }
    public long FreeBytes { get; private set; }
    public long MinFreeBytes { get; private set; }
    public bool StorageWritable { get; private set; }
    public IReadOnlyList<AuditEvent> RecentAudit { get; private set; } = [];
    /// <summary>Bezpečnostně významné změny účtů (S1): založení, reset hesla, změna role.</summary>
    public IReadOnlyList<AuditEvent> SecurityChanges { get; private set; } = [];
    public bool SecurityRecipientsConfigured { get; private set; }

    // PČR – počty a poslední případy v rozsahu viditelnosti uživatele.
    public int Drafts { get; private set; }
    public int Submitted { get; private set; }
    public int Received { get; private set; }
    public IReadOnlyList<Case> RecentCases { get; private set; } = [];

    // MMCH – přijaté případy.
    public int Total { get; private set; }
    public int ShredSoon { get; private set; }
    public MmchGroups MyGroups { get; private set; }
    /// <summary>Počty viditelných případů podle platného druhu přestupku.</summary>
    public Dictionary<OffenseKind, int> ByKind { get; private set; } = [];
    public int ShredOverdue { get; private set; }
    public int ShredNotReceived { get; private set; }
    public int ShredWarnDays => retention.Options.WarnDays;
    public StorageLine? Storage { get; private set; }

    public async Task OnGetAsync()
    {
        Role = Roles.All.FirstOrDefault(User.IsInRole);
        if (Role == Roles.Admin)
        {
            // Administrátor vidí jen provozní údaje, ne obsah případů.
            UsersByRole = await (from ur in db.UserRoles
                                 join r in db.Roles on ur.RoleId equals r.Id
                                 group ur by r.Name into g
                                 select new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key!, x => x.Count);
            ActiveUsers = await db.Users.CountAsync(u => u.IsActive);
            CaseCount = await db.Cases.CountAsync(c => c.Status != CaseStatus.Draft);
            var since = time.GetUtcNow().AddHours(-24);
            AuditLast24h = await db.AuditEvents.CountAsync(e => e.At >= since);
            OutboxPending = await db.OutboxEmails.CountAsync(m => m.Status == OutboxStatus.Pending);
            OutboxFailed = await db.OutboxEmails.CountAsync(m => m.Status == OutboxStatus.Failed);
            RetentionCandidates = await retention.Due().CountAsync();
            var st = storage.Value;
            StorageWritable = StorageInitializer.IsWritable(st);
            FreeBytes = freeSpace.AvailableBytes(st.Root);
            MinFreeBytes = st.MinFreeSpaceMb * 1024L * 1024;
            RecentAudit = await db.AuditEvents.AsNoTracking().OrderByDescending(e => e.Id).Take(ListPreview.Count).ToListAsync();
            var securityActions = PcrMmch.Web.Services.Mail.OutboxService.SecurityActions;
            SecurityChanges = await db.AuditEvents.AsNoTracking().Where(e => securityActions.Contains(e.Action))
                .OrderByDescending(e => e.Id).Take(ListPreview.Count).ToListAsync();
            SecurityRecipientsConfigured = outbox.SecurityRecipients().Length > 0;
            Seal = sealService.Status();
            SealExpiresSoon = Seal.Ready && sealService.ExpiresSoon(Seal);
        }
        else if (Role == Roles.Pcr)
        {
            var visible = access.VisibleToPcr(User);
            var counts = await visible.GroupBy(c => c.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync();
            Drafts = counts.Where(x => x.Key == CaseStatus.Draft).Sum(x => x.Count);
            Submitted = counts.Where(x => x.Key == CaseStatus.Submitted).Sum(x => x.Count);
            Received = counts.Where(x => x.Key == CaseStatus.Received).Sum(x => x.Count);
            RecentCases = await visible.Include(c => c.Handover).OrderByDescending(c => c.UpdatedAt).Take(ListPreview.Count).AsNoTracking().ToListAsync();
        }
        else if (Role == Roles.Mmch)
        {
            var visible = access.VisibleToMmch(User);
            MyGroups = await access.MmchGroupsAsync(User);
            ByKind = (await visible.Select(Case.OffenseKindEffective).GroupBy(k => k).Select(g => new { g.Key, Count = g.Count() }).ToListAsync())
                .ToDictionary(x => x.Key, x => x.Count);
            Submitted = await visible.CountAsync(c => c.Status == CaseStatus.Submitted);
            Received = await visible.CountAsync(c => c.Status == CaseStatus.Received);
            Total = Submitted + Received;
            // Skartace: po termínu a do Shred:WarnDays dní (případy skupin uživatele).
            ShredSoon = await retention.DueOrUpcoming(visible).CountAsync();
            ShredOverdue = await retention.Due(visible).CountAsync();
            ShredNotReceived = await retention.Due(visible).CountAsync(c => !c.RetentionHold && c.Status == CaseStatus.Submitted);
            // Úložiště: všechna dokončená videa aplikace vůči volnému místu na oddílu (sdílený prostředek).
            var used = await db.Attachments.Where(a => a.Status == AttachmentStatus.Complete).SumAsync(a => (long?)a.SizeBytes) ?? 0;
            Storage = new StorageLine(used, freeSpace.AvailableBytes(storage.Value.Root));
            RecentCases = await PcrMmch.Web.Pages.Mmch.Cases.IndexModel.Recent(visible).Take(ListPreview.Count).ToListAsync();
        }
    }
}

/// <summary>Řádek „Úložiště: X obsazeno · Y volné · Z %“ – podíl videí aplikace na místě, které jim je k dispozici.</summary>
public record StorageLine(long UsedBytes, long FreeBytes)
{
    public const double WarnPercent = 80;
    public double Percent => UsedBytes + FreeBytes <= 0 ? 0 : 100.0 * UsedBytes / (UsedBytes + FreeBytes);
    public bool Warning => Percent > WarnPercent;
    public string PercentText => Percent.ToString(Percent < 10 ? "0.0" : "0", PcrMmch.Web.Infrastructure.AppTime.Culture) + " %";
}
