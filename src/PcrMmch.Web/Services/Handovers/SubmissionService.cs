using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Npgsql;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;
using PcrMmch.Web.Services.Mail;
using HandoverEntity = PcrMmch.Web.Domain.Handover;

namespace PcrMmch.Web.Services.Handovers;

public enum SubmitStatus { Submitted, AlreadySubmitted, NotReady, NotFound }

public record SubmitResult(SubmitStatus Status, string? HandoverNumber = null, IReadOnlyList<string>? Problems = null);

/// <summary>
/// Odeslání případu na MMCH (CLAUDE.md bod 3 – Předání). Vše v jedné transakci:
/// zámek řádku případu (FOR UPDATE) → kontrola připravenosti a souborů → číslo ze sekvence →
/// neměnný JSON snímek → PDF protokol (SHA-256) → záznam předání → zamčení případu → avízo do outboxu
/// (+ protokol do podatelny, je-li zapnuto) → audit.
/// Duplicitní odeslání brání zámek; druhou pojistkou je unikátní index handovers(case_id).
/// </summary>
public class SubmissionService(
    AppDbContext db, CaseAccessService access, AuditService audit, OutboxService outbox, OutboxSignal outboxSignal,
    UploadService uploads, IOptions<StorageOptions> storage, IOptions<BrandingOptions> branding, SealService seal,
    IOptions<ProtocolOptions> protocol, IOptions<ShredOptions> shred, TimeProvider time, ILogger<SubmissionService> log,
    FilingService filing)
{
    private const UnixFileMode ReadOnly0440 = UnixFileMode.UserRead | UnixFileMode.GroupRead;

    public async Task<SubmitResult> SubmitAsync(ClaimsPrincipal user, Guid caseId, CancellationToken ct = default)
    {
        var visible = await access.FindForPcrAsync(user, caseId, ct: ct);
        if (visible is null)
        {
            await audit.WriteAsync(AuditService.Actions.AccessDenied, caseId: caseId, target: "submit", success: false, ct: ct);
            return new(SubmitStatus.NotFound);
        }

        string? protocolPath = null;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cases WHERE id = {caseId} FOR UPDATE", ct);
            // Po získání zámku vše načíst znovu – souběžný požadavek mohl případ právě odeslat.
            db.ChangeTracker.Clear();
            var c = await db.Cases.Include(x => x.Attachments).Include(x => x.Handover).FirstAsync(x => x.Id == caseId, ct);

            if (c.Status != CaseStatus.Draft || c.Handover is not null)
                return new(SubmitStatus.AlreadySubmitted, c.Handover?.Number);

            var problems = CaseRules.SubmissionProblems(c).ToList();
            var files = c.Attachments.Where(a => a.Status == AttachmentStatus.Complete).OrderBy(a => a.CreatedAt).ToList();
            foreach (var a in files)
            {
                var info = new FileInfo(uploads.FinalPath(a));
                if (!info.Exists || info.Length != a.SizeBytes)
                {
                    log.LogError("Příloha {AttachmentId} chybí v úložišti nebo nesouhlasí velikost", a.Id);
                    problems.Add($"Soubor „{a.OriginalFileName}“ chybí v úložišti. Odeberte ho a nahrajte znovu.");
                }
            }
            if (problems.Count > 0)
                return new(SubmitStatus.NotReady, Problems: problems);

            var userId = CaseAccessService.UserId(user);
            var submitter = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, ct);
            var b = branding.Value;
            var now = time.GetUtcNow();
            var seq = await db.Database.SqlQuery<long>($"SELECT nextval('handover_number_seq') AS \"Value\"").SingleAsync(ct);
            var number = $"PRE-{AppTime.ToLocal(now).Year}-{seq:000000}";
            var handoverId = Guid.NewGuid();
            // Datum skartace = místní datum odeslání + výchozí lhůta (29. 2. → 28. 2.); MMCH ho později může změnit.
            var shredDate = AppTime.ShredDateAfterYears(now, shred.Value.DefaultYears);

            var snapshot = new HandoverSnapshot(
                HandoverSnapshot.CurrentSchema, number, now,
                new SnapshotParty(b.SenderName, b.SenderShort),
                new SnapshotParty(b.RecipientName, b.RecipientShort),
                new SnapshotUser(submitter.Id, submitter.UserName ?? "", submitter.FullName,
                    submitter.Unit, submitter.ServiceNumber, submitter.PhoneNumber, submitter.Email),
                new SnapshotCase(c.Id, c.CaseNumber, c.Title, c.OffenderName, c.Description, shredDate.Year, c.CreatedAt, c.OffenseKind,
                    shredDate, c.OffenderSurname, c.OffenderGivenName, c.OffenderBirthDate),
                files.Select(a => new SnapshotAttachment(a.Id, a.OriginalFileName, a.SizeBytes, a.Sha256!, a.ContentType,
                    a.CompletedAt ?? a.CreatedAt, a.DurationSeconds, a.DurationManual, a.RecordedAt, a.RecordingSource, a.Note)).ToList(),
                protocol.Value.EffectivePurpose,
                outbox.HandoverShortUrlOrNull(number),
                AntivirusSummary(files));

            // PDF protokol: dočasný soubor → atomický přesun → jen pro čtení.
            // Zapečetěné PDF (je-li pečeť k dispozici); SHA-256 v záznamu se počítá z finálního souboru.
            var pdf = await seal.ProduceAsync(stamp => ProtocolPdf.RenderSealable(snapshot, b, AppVersion.Display, b.PdfLogoFile(), stamp),
                $"Předávací protokol {number}", ct);
            var protocolKey = $"protocols/{handoverId:N}.pdf";
            protocolPath = Path.Combine(storage.Value.Root, protocolKey);
            var temp = Path.Combine(storage.Value.TempDir, $"{handoverId:N}.pdf.part");
            await File.WriteAllBytesAsync(temp, pdf, ct);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(temp, ReadOnly0440);
            File.Move(temp, protocolPath, overwrite: false);

            db.Handovers.Add(new HandoverEntity
            {
                Id = handoverId,
                CaseId = c.Id,
                SequenceNumber = seq,
                Number = number,
                SubmittedAt = now,
                SubmittedById = submitter.Id,
                SubmittedByName = submitter.FullName,
                SnapshotJson = snapshot.ToJson(),
                ProtocolStorageKey = protocolKey,
                ProtocolSha256 = Convert.ToHexStringLower(SHA256.HashData(pdf)),
            });
            c.Status = CaseStatus.Submitted;
            c.ShredDate = shredDate;
            c.InitialShredDate = shredDate;
            c.ShredYear = shredDate.Year;
            c.UpdatedAt = now;
            await outbox.EnqueueHandoverNoticesAsync(c.Id, number, now, snapshot.Attachments.Count,
                snapshot.Case.OffenseKind ?? OffenseKind.Unspecified, ct: ct);
            // Podatelna (0.13.0): jen při zapnutém odesílání; PDF se přiloží až při doručení z úložiště.
            await filing.EnqueueProtocolAsync(c.Id, number, c.CaseNumber, now, ct);
            audit.Add(AuditService.Actions.CaseSubmitted, caseId: c.Id, target: number,
                detail: $"files={files.Count}; bytes={snapshot.TotalBytes}");

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            protocolPath = null; // potvrzeno – soubor zůstává
            outboxSignal.Notify();
            log.LogInformation("Případ {CaseId} odeslán jako {Number} ({Files} souborů)", c.Id, number, files.Count);
            return new(SubmitStatus.Submitted, number);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Druhá pojistka: souběžné odeslání prošlo jiným procesem.
            log.LogWarning("Duplicitní odeslání případu {CaseId} zachyceno unikátním indexem", caseId);
            return new(SubmitStatus.AlreadySubmitted);
        }
        finally
        {
            // Transakce neproběhla → PDF bez záznamu smazat (číslo ze sekvence zůstane nevyužité, to je v pořádku).
            if (protocolPath is not null && File.Exists(protocolPath))
                File.Delete(protocolPath); // mazání závisí na právech adresáře, ne souboru
        }
    }

    /// <summary>Text do protokolu: „bez nálezu (ClamAV 1.5.5/28215)“ / „neprovedena – antivir je vypnutý“.</summary>
    public static string AntivirusSummary(IReadOnlyList<Attachment> files)
    {
        if (files.Count > 0 && files.All(a => a.ScanStatus == ScanStatus.Clean))
        {
            var engines = files.Select(a => a.ScanEngine).OfType<string>().Distinct().ToList();
            return "všechny soubory bez nálezu" + (engines.Count > 0 ? $" ({string.Join(", ", engines)})" : "");
        }
        return files.Any(a => a.ScanStatus == ScanStatus.Clean)
            ? "část souborů nekontrolována (antivir vypnutý)"
            : "neprovedena – antivirová kontrola je vypnutá";
    }

    /// <summary>Cesta k PDF protokolu po ověření SHA-256 (neměnnost). Null = soubor chybí nebo byl změněn.</summary>
    public Task<string?> VerifiedProtocolPathAsync(HandoverEntity h, CancellationToken ct = default) =>
        VerifiedPathAsync(h.ProtocolStorageKey, h.ProtocolSha256, "Protokol", h.Number, ct);

    /// <summary>
    /// Cesta k PDF potvrzení o převzetí (vznikala do 0.9.x) po ověření SHA-256. Null = nevzniklo, chybí nebo bylo změněno.
    /// </summary>
    public Task<string?> VerifiedReceiptPathAsync(HandoverEntity h, CancellationToken ct = default) =>
        VerifiedPathAsync(h.ReceiptStorageKey, h.ReceiptSha256, "Potvrzení o převzetí", h.Number, ct);

    private async Task<string?> VerifiedPathAsync(string? key, string? sha256, string what, string number, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(sha256)) return null;
        var path = Path.Combine(storage.Value.Root, key);
        if (!File.Exists(path)) return null;
        await using var fs = File.OpenRead(path);
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(fs, ct));
        if (hash != sha256)
        {
            log.LogError("{What} {Number} nesouhlasí s uloženým SHA-256 – možná změna souboru", what, number);
            return null;
        }
        return path;
    }
}
