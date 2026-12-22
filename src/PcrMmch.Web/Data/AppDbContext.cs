using Microsoft.AspNetCore.Identity;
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
    public DbSet<ShredYearChange> ShredYearChanges => Set<ShredYearChange>();
    public DbSet<OffenseKindChange> OffenseKindChanges => Set<OffenseKindChange>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<ShredRun> ShredRuns => Set<ShredRun>();
    public DbSet<OutboxEmail> OutboxEmails => Set<OutboxEmail>();
    public DbSet<PasswordHistory> PasswordHistory => Set<PasswordHistory>();
    public DbSet<AppSetting> AppSettings => Set<AppSetting>();
    public DbSet<PcrUnit> PcrUnits => Set<PcrUnit>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.HasSequence<long>("handover_number_seq");

        // Identity tabulky bez prefixu AspNet; názvy sloupců převede na snake_case ApplySnakeCaseNames().
        b.Entity<AppUser>(e =>
        {
            e.ToTable("users");
            e.Property(x => x.FullName).HasMaxLength(200);
            e.Property(x => x.Unit).HasMaxLength(Services.Admin.UserAdminService.UnitMax);
            e.Property(x => x.ServiceNumber).HasMaxLength(Services.Admin.UserAdminService.ServiceNumberMax);
            e.HasIndex(x => x.UnitId);
            e.HasOne(x => x.PcrUnit).WithMany().HasForeignKey(x => x.UnitId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<PcrUnit>(e =>
        {
            e.ToTable("pcr_units");
            e.Property(x => x.Name).HasMaxLength(Services.Admin.UserAdminService.UnitMax).IsRequired();
            e.HasIndex(x => x.Name).IsUnique();
        });
        b.Entity<CaseOffender>(e =>
        {
            e.ToTable("case_offenders");
            e.Property(x => x.Surname).HasMaxLength(Services.CaseRules.OffenderSurnameColumnMax).IsRequired();
            e.Property(x => x.GivenName).HasMaxLength(Services.CaseRules.OffenderGivenNameMax);
            e.HasIndex(x => new { x.CaseId, x.Position }).IsUnique();
            e.Ignore(x => x.Name);
        });
        b.Entity<AppSetting>(e =>
        {
            e.ToTable("app_settings");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(100);
            e.Property(x => x.Value).HasMaxLength(1000).IsRequired();
        });
        b.Entity<AppRole>().ToTable("roles");
        b.Entity<IdentityUserRole<Guid>>().ToTable("user_roles");
        b.Entity<IdentityUserClaim<Guid>>().ToTable("user_claims");
        b.Entity<IdentityUserLogin<Guid>>().ToTable("user_logins");
        b.Entity<IdentityUserToken<Guid>>().ToTable("user_tokens");
        b.Entity<IdentityRoleClaim<Guid>>().ToTable("role_claims");

        b.Entity<Case>(e =>
        {
            e.ToTable("cases");
            e.Property(x => x.CaseNumber).HasMaxLength(100).IsRequired();
            e.Property(x => x.Title).HasMaxLength(300).IsRequired();
            e.HasMany(x => x.Offenders).WithOne().HasForeignKey(o => o.CaseId).OnDelete(DeleteBehavior.Cascade);
            e.Ignore(x => x.OrderedOffenders);
            e.Ignore(x => x.PrimaryOffender);
            e.Property(x => x.Description).HasMaxLength(4000);
            e.Property(x => x.RetentionHoldReason).HasMaxLength(1000);
            e.HasIndex(x => x.Status);
            e.HasIndex(x => x.ShredYear);
            e.HasIndex(x => x.ShredDate);
            e.HasIndex(x => x.OffenseKind);
            e.HasIndex(x => x.CreatedById);
            e.HasIndex(x => x.PcrUnitId);
            e.HasOne(x => x.PcrUnit).WithMany().HasForeignKey(x => x.PcrUnitId).OnDelete(DeleteBehavior.Restrict);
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
            e.Property(x => x.FailureReason).HasMaxLength(300);
            e.Property(x => x.RecordingSource).HasMaxLength(Services.UploadService.RecordingSourceMax);
            e.Property(x => x.Note).HasMaxLength(Services.UploadService.AttachmentNoteMax);
            e.Property(x => x.ScanResult).HasMaxLength(500);
            e.Property(x => x.ScanEngine).HasMaxLength(100);
            e.Ignore(x => x.IsArchive);
            e.Ignore(x => x.IsDav);
            e.Ignore(x => x.Released);
            e.HasIndex(x => x.ScanStatus);
            e.HasIndex(x => x.StorageKey).IsUnique();
            e.HasOne(x => x.Case).WithMany(x => x.Attachments).HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UploadedById).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.CaseId, x.Status });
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
            e.Property(x => x.ReceiptStorageKey).HasMaxLength(200);
            e.Property(x => x.ReceiptSha256).HasMaxLength(64);
            e.Property(x => x.ProtocolStorageKey).HasMaxLength(200);
            e.Property(x => x.ProtocolSha256).HasMaxLength(64);
            e.HasOne(x => x.Case).WithOne(x => x.Handover).HasForeignKey<Handover>(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.SubmittedById).OnDelete(DeleteBehavior.Restrict);
        });

        b.Entity<MmchCaseInfo>(e =>
        {
            e.ToTable("mmch_case_info");
            e.HasKey(x => x.CaseId);
            e.Property(x => x.EspisNumber).HasMaxLength(100);
            e.Property(x => x.Note).HasMaxLength(4000);
            e.HasOne<Case>().WithOne(x => x.MmchInfo).HasForeignKey<MmchCaseInfo>(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UpdatedById).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => x.ShredYearOverride);
        });

        b.Entity<ShredYearChange>(e =>
        {
            e.ToTable("shred_year_changes");
            e.HasKey(x => x.Id);
            e.Property(x => x.Reason).HasMaxLength(Services.MmchCaseService.ShredYearReasonMaxLength);
            e.HasOne<Case>().WithMany(x => x.ShredYearChanges).HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ChangedById).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.CaseId, x.ChangedAt });
        });
        b.Entity<OffenseKindChange>(e =>
        {
            e.ToTable("offense_kind_changes");
            e.HasKey(x => x.Id);
            e.Property(x => x.Reason).HasMaxLength(Services.MmchCaseService.OffenseKindReasonMaxLength);
            e.HasOne<Case>().WithMany(x => x.OffenseKindChanges).HasForeignKey(x => x.CaseId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.ChangedById).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.CaseId, x.ChangedAt });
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

        b.Entity<ShredRun>(e =>
        {
            e.ToTable("shred_runs");
            e.Property(x => x.Error).HasMaxLength(2000);
            e.HasIndex(x => x.StartedAt);
        });

        b.Entity<OutboxEmail>(e =>
        {
            e.ToTable("outbox_emails");
            e.Property(x => x.To).HasMaxLength(1000);
            e.Property(x => x.Subject).HasMaxLength(300);
            e.Property(x => x.LastError).HasMaxLength(2000);
            e.HasIndex(x => new { x.Status, x.NextAttemptAt });
            e.HasIndex(x => new { x.CaseId, x.RecipientUserId });
        });

        b.Entity<PasswordHistory>(e =>
        {
            e.ToTable("password_history");
            e.Property(x => x.PasswordHash).HasMaxLength(500).IsRequired();
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.UserId, x.Id });
        });

        ApplySnakeCaseNames(b);
    }

    /// <summary>Převede názvy tabulek, sloupců, klíčů a indexů na snake_case (konvence PostgreSQL).</summary>
    private static void ApplySnakeCaseNames(ModelBuilder b)
    {
        foreach (var entity in b.Model.GetEntityTypes())
        {
            if (entity.GetTableName() is { } table)
                entity.SetTableName(ToSnakeCase(table));
            foreach (var p in entity.GetProperties())
                p.SetColumnName(ToSnakeCase(p.GetColumnName()));
            foreach (var k in entity.GetKeys())
                if (k.GetName() is { } kn) k.SetName(ToSnakeCase(kn));
            foreach (var fk in entity.GetForeignKeys())
                if (fk.GetConstraintName() is { } fn) fk.SetConstraintName(ToSnakeCase(fn));
            foreach (var ix in entity.GetIndexes())
                if (ix.GetDatabaseName() is { } ixn) ix.SetDatabaseName(ToSnakeCase(ixn));
        }
    }

    public static string ToSnakeCase(string name)
    {
        var sb = new System.Text.StringBuilder(name.Length + 8);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                var prev = i > 0 ? name[i - 1] : '_';
                var nextIsLower = i + 1 < name.Length && char.IsLower(name[i + 1]);
                if (prev != '_' && (char.IsLower(prev) || char.IsDigit(prev) || (char.IsUpper(prev) && nextIsLower)))
                    sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }
}
