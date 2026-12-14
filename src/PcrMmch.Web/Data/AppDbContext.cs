using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using PcrMmch.Web.Domain;

namespace PcrMmch.Web.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options)
    : IdentityDbContext<AppUser, AppRole, Guid>(options)
{
    public DbSet<Case> Cases => Set<Case>();
    public DbSet<Attachment> Attachments => Set<Attachment>();
    public DbSet<Handover> Handovers => Set<Handover>();
    public DbSet<MmchCaseInfo> MmchCaseInfos => Set<MmchCaseInfo>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<OutboxEmail> OutboxEmails => Set<OutboxEmail>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.HasSequence<long>("handover_number_seq");

        b.Entity<AppUser>(e =>
        {
            e.Property(x => x.FullName).HasMaxLength(200);
        });

        b.Entity<Case>(e =>
        {
            e.ToTable("cases");
            e.Property(x => x.CaseNumber).HasMaxLength(100).IsRequired();
            e.Property(x => x.Title).HasMaxLength(300).IsRequired();
            e.Property(x => x.OffenderInfo).HasMaxLength(1000).IsRequired();
            e.Property(x => x.Description).HasMaxLength(4000);
            e.Property(x => x.RetentionHoldReason).HasMaxLength(1000);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.ShredYear);
            e.HasIndex(x => x.CreatedById);
            e.HasOne(x => x.CreatedBy).WithMany().HasForeignKey(x => x.CreatedById).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ReceivedBy).WithMany().HasForeignKey(x => x.ReceivedById).OnDelete(DeleteBehavior.Restrict);
            // Optimistická souběžnost přes systémový sloupec xmin.
            e.Property<uint>("xmin").IsRowVersion();
        });

        b.Entity<Attachment>(e =>
        {
            e.ToTable("attachments");
            e.Property(x => x.OriginalFileName).HasMaxLength(255).IsRequired();
            e.Property(x => x.StorageKey).HasMaxLength(200).IsRequired();
            e.Property(x => x.ContentType).HasMaxLength(100);
            e.Property(x => x.Sha256).HasMaxLength(64);
            e.HasIndex(x => x.StorageKey).IsUnique();
            e.HasOne(x => x.Case).WithMany(x => x.Attachments).HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<Handover>(e =>
        {
            e.ToTable("handovers");
            // Jedno předání na případ – druhá pojistka proti duplicitnímu odeslání.
            e.HasIndex(x => x.CaseId).IsUnique();
            e.HasIndex(x => x.Number).IsUnique();
            e.Property(x => x.Number).HasMaxLength(40);
            e.Property(x => x.SubmittedByName).HasMaxLength(200);
            e.Property(x => x.SnapshotJson).HasColumnType("jsonb");
            e.Property(x => x.ProtocolStorageKey).HasMaxLength(200);
            e.Property(x => x.ProtocolSha256).HasMaxLength(64);
            e.HasOne(x => x.Case).WithOne(x => x.Handover).HasForeignKey<Handover>(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<MmchCaseInfo>(e =>
        {
            e.ToTable("mmch_case_info");
            e.HasKey(x => x.CaseId);
            e.Property(x => x.EspisNumber).HasMaxLength(100);
            e.Property(x => x.Note).HasMaxLength(4000);
            e.HasOne<Case>().WithOne(x => x.MmchInfo).HasForeignKey<MmchCaseInfo>(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<AuditEvent>(e =>
        {
            e.ToTable("audit_events");
            e.Property(x => x.UserName).HasMaxLength(256);
            e.Property(x => x.Action).HasMaxLength(100);
            e.Property(x => x.Target).HasMaxLength(200);
            e.Property(x => x.Detail).HasMaxLength(2000);
            e.Property(x => x.IpAddress).HasMaxLength(64);
            e.HasIndex(x => x.At);
            e.HasIndex(x => x.CaseId);
        });

        b.Entity<OutboxEmail>(e =>
        {
            e.ToTable("outbox_emails");
            e.Property(x => x.To).HasMaxLength(1000);
            e.Property(x => x.Subject).HasMaxLength(300);
            e.Property(x => x.LastError).HasMaxLength(2000);
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
        });
    }
}
