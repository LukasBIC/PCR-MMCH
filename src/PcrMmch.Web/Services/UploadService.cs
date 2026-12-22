using System.Buffers;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Data;
using PcrMmch.Web.Domain;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services;

public record UploadResult(int StatusCode, string Message, Guid? AttachmentId = null)
{
    public bool Success => StatusCode is >= 200 and < 300;
}

/// <summary>
/// Streamované nahrání jednoho souboru (video nebo ZIP) do rozpracovaného případu.
/// Tělo požadavku = obsah souboru; nikdy se nedrží celé v paměti. Postup:
///  1) kontrola názvu, přípony, velikosti, limitu případu a volného místa (pod zámkem řádku případu),
///  2) záznam přílohy ve stavu Uploading,
///  3) zápis do dočasného souboru ve stejném oddílu se současným výpočtem SHA-256 a kontrolou magických bajtů,
///  4) fsync, atomický přesun do files/, stav Complete (opět pod zámkem případu),
///  5) antivir zapnutý → stav kontroly „Kontroluje se“ a probuzení kontroly na pozadí; vypnutý → „Nekontrolováno“.
/// Jakékoli selhání → stav Failed s důvodem, dočasný soubor se smaže.
/// </summary>
public class UploadService(
    AppDbContext db, CaseAccessService access, AuditService audit, IOptions<StorageOptions> options,
    TimeProvider time, ILogger<UploadService> log, IFreeSpaceProbe freeSpace,
    IOptions<AntivirusOptions> antivirus, Antivirus.AntivirusSignal scanSignal)
{
    /// <summary>Klíč transakčního advisory zámku: rezervace místa pro uploady napříč všemi případy se serializuje.</summary>
    private const long SpaceReservationLockKey = 0x50434D4D_0001; // "PCMM" + 1
    private const int BufferSize = 1 << 20; // 1 MiB
    private const UnixFileMode FileMode0640 = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;

    private StorageOptions O => options.Value;
    /// <summary>Limit souboru; se zapnutým antivirem nejvýš to, co clamd přijme (Antivirus:MaxFileSizeMb).</summary>
    public long MaxFileBytes => Math.Min(O.MaxFileSizeMb, antivirus.Value.Enabled ? antivirus.Value.MaxFileSizeMb : long.MaxValue) * 1024 * 1024;
    public long MaxCaseBytes => O.MaxCaseSizeMb * 1024 * 1024;

    public const int RecordingSourceMax = 300;
    public const int AttachmentNoteMax = 1000;

    public string FinalPath(Attachment a) => Path.Combine(O.Root, a.StorageKey);
    public string TempPath(Guid attachmentId) => Path.Combine(O.TempDir, $"{attachmentId:N}.part");

    public async Task<UploadResult> UploadAsync(ClaimsPrincipal user, Guid caseId, string? fileName, long? contentLength, Stream body, CancellationToken ct)
    {
        // --- 1) Kontroly před zápisem ---------------------------------------------------------------
        var name = SanitizeFileName(fileName);
        if (name is null)
            return new(400, "Chybí nebo je neplatný název souboru.");
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (!O.AllowedExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
            return new(415, $"Nepodporovaný typ souboru. Povolené jsou: {string.Join(", ", O.AllowedExtensions)}.");
        if (contentLength is null)
            return new(411, "Chybí velikost souboru (Content-Length).");
        var size = contentLength.Value;
        if (size <= 0)
            return new(400, "Soubor je prázdný.");
        if (size > MaxFileBytes)
            return new(413, $"Soubor je větší než povolený limit {AppTime.FormatSize(MaxFileBytes)}.");

        var c = await access.FindForPcrAsync(user, caseId, ct: ct);
        if (c is null)
        {
            await audit.WriteAsync(AuditService.Actions.AccessDenied, caseId: caseId, target: "upload", success: false, ct: ct);
            return new(404, "Případ nebyl nalezen.");
        }

        var userId = CaseAccessService.UserId(user);
        var attachment = new Attachment
        {
            Id = Guid.NewGuid(),
            CaseId = caseId,
            OriginalFileName = name,
            ContentType = "application/octet-stream",
            DeclaredSize = size,
            Status = AttachmentStatus.Uploading,
            UploadedById = userId,
            CreatedAt = time.GetUtcNow(),
        };
        attachment.StorageKey = $"files/{attachment.Id:N}";

        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            // Zámek řádku případu: souběžné uploady i odeslání se serializují (limit případu, zamčení).
            await LockCaseAsync(caseId, ct);
            await db.Entry(c).ReloadAsync(ct);
            if (!CaseAccessService.PcrCanEdit(c))
                return new(409, "Případ už byl odeslán a nelze k němu přidávat soubory.");

            var used = await db.Attachments
                .Where(a => a.CaseId == caseId && a.Status != AttachmentStatus.Failed)
                .SumAsync(a => a.Status == AttachmentStatus.Complete ? a.SizeBytes : a.DeclaredSize, ct);
            if (used + size > MaxCaseBytes)
                return new(413, $"Překročen limit velikosti případu {AppTime.FormatSize(MaxCaseBytes)} (již obsazeno {AppTime.FormatSize(used)}).");

            // Volné místo musí pokrýt i uploady, které právě běží (v jakémkoli případu): jejich zbývající část
            // se ještě zapíše. Globální zámek zajistí, že dvě souběžné rezervace nevidí stejné volné místo.
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({SpaceReservationLockKey})", ct);
            var reserved = await ReservedBytesAsync(ct);
            var free = freeSpace.AvailableBytes(O.FilesDir);
            if (free - reserved - size < O.MinFreeSpaceMb * 1024 * 1024)
            {
                log.LogWarning("Upload odmítnut kvůli volnému místu: volno {FreeMb} MB, rezervováno běžícími uploady {ReservedMb} MB, požadováno {SizeMb} MB",
                    free >> 20, reserved >> 20, size >> 20);
                return new(507, "Na serveru není dost volného místa. Kontaktujte správce.");
            }

            db.Attachments.Add(attachment);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        // --- 2) Streamovaný zápis -------------------------------------------------------------------
        var temp = TempPath(attachment.Id);
        string sha256;
        string contentType;
        long written = 0;
        try
        {
            var header = new byte[VideoSignature.HeaderLength];
            var headerFilled = 0;
            contentType = "";
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
            try
            {
                await using var fs = new FileStream(temp, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = 0, // vlastní 1MiB buffer, žádné další kopírování
                    Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
                    UnixCreateMode = OperatingSystem.IsWindows() ? null : FileMode0640,
                });
                int read;
                while ((read = await body.ReadAsync(buffer.AsMemory(0, BufferSize), ct)) > 0)
                {
                    if (written + read > size)
                        return await FailAsync(attachment, temp, 413, "Přijato více dat, než bylo ohlášeno.");

                    if (headerFilled < header.Length)
                    {
                        var take = Math.Min(read, header.Length - headerFilled);
                        buffer.AsSpan(0, take).CopyTo(header.AsSpan(headerFilled));
                        headerFilled += take;
                        if (headerFilled == header.Length)
                        {
                            contentType = VideoSignature.ContentTypeFor(ext, VideoSignature.Detect(header)) ?? "";
                            if (contentType == "")
                                return await FailAsync(attachment, temp, 415, ext switch
                                {
                                    ".zip" => "Obsah souboru neodpovídá archivu ZIP.",
                                    ".dav" => "Obsah souboru neodpovídá záznamu Dahua (DAV).",
                                    _ => $"Obsah souboru neodpovídá videu typu {ext.TrimStart('.').ToUpperInvariant()}.",
                                });
                        }
                    }

                    hash.AppendData(buffer, 0, read);
                    await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                    written += read;
                }
                if (written != size)
                    return await FailAsync(attachment, temp, 400, "Nahrávání nebylo dokončeno (přijata jen část souboru).");
                if (contentType == "")
                    return await FailAsync(attachment, temp, 415, "Soubor je příliš krátký na to, aby šlo o video nebo archiv ZIP.");

                await fs.FlushAsync(ct);
                fs.Flush(flushToDisk: true);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
            sha256 = Convert.ToHexStringLower(hash.GetHashAndReset());
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            // Klient přerušil spojení, vypršel limit, nebo chyba disku.
            log.LogInformation("Upload přílohy {AttachmentId} přerušen po {WrittenMb} MB: {Error}", attachment.Id, written >> 20, ex.GetType().Name);
            var reason = ex is IOException && ex is not Microsoft.AspNetCore.Http.BadHttpRequestException && !ct.IsCancellationRequested
                ? "Chyba při zápisu na disk serveru." : "Nahrávání bylo přerušeno.";
            return await FailAsync(attachment, temp, 400, reason);
        }

        // --- 3) Dokončení ---------------------------------------------------------------------------
        var final = FinalPath(attachment);
        try
        {
            File.Move(temp, final, overwrite: false); // stejný oddíl → atomické přejmenování
        }
        catch (IOException ex)
        {
            log.LogError(ex, "Přesun přílohy {AttachmentId} do úložiště selhal", attachment.Id);
            return await FailAsync(attachment, temp, 500, "Soubor se nepodařilo uložit.");
        }

        // Délka z hlavičky kontejneru (čte jen strukturu souboru; neznámá → PČR ji může zadat ručně).
        var duration = contentType == "application/zip" ? null : VideoDuration.TryRead(final);

        await using (var tx = await db.Database.BeginTransactionAsync(CancellationToken.None))
        {
            await LockCaseAsync(caseId, CancellationToken.None);
            await db.Entry(c).ReloadAsync(CancellationToken.None);
            var current = await db.Attachments.FirstOrDefaultAsync(a => a.Id == attachment.Id, CancellationToken.None);
            if (current is null || current.Status != AttachmentStatus.Uploading || !CaseAccessService.PcrCanEdit(c))
            {
                // Příloha byla mezitím odebrána / uklizena, nebo se případ zamkl – soubor zahodit.
                await tx.RollbackAsync(CancellationToken.None);
                TryDelete(final);
                if (current is not null && current.Status == AttachmentStatus.Uploading)
                    return await FailAsync(current, temp, 409, "Případ byl mezitím uzamčen.");
                return new(409, "Příloha byla během nahrávání odebrána.");
            }

            current.Status = AttachmentStatus.Complete;
            current.SizeBytes = written;
            current.Sha256 = sha256;
            current.ContentType = contentType;
            current.CompletedAt = time.GetUtcNow();
            current.DurationSeconds = duration;
            current.DurationManual = false;
            current.ScanStatus = antivirus.Value.Enabled ? ScanStatus.Pending : ScanStatus.NotScanned;
            // Do auditu ne původní název (může obsahovat osobní údaje) – jen identifikátor, velikost a otisk.
            audit.Add(AuditService.Actions.AttachmentUploaded, caseId: caseId, target: $"attachment:{current.Id}",
                detail: $"size={written}; sha256={sha256}; type={contentType}");
            await db.SaveChangesAsync(CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
        }
        if (antivirus.Value.Enabled)
        {
            scanSignal.Notify();
            return new(201, "Soubor byl nahrán, probíhá antivirová kontrola.", attachment.Id);
        }
        return new(201, "Soubor byl nahrán.", attachment.Id);
    }

    /// <summary>
    /// Volitelné údaje o záznamu (čas pořízení, místo/zdroj, poznámka, ruční délka) – jen u dokončené přílohy
    /// rozpracovaného případu. Ruční délku lze zadat, jen když ji nešlo zjistit ze souboru.
    /// Do auditu jdou jen názvy změněných polí (hodnoty mohou obsahovat osobní údaje).
    /// </summary>
    public async Task<UploadResult> UpdateDetailsAsync(ClaimsPrincipal user, Guid caseId, Guid attachmentId,
        DateTimeOffset? recordedAt, string? source, string? note, double? manualDuration, CancellationToken ct = default)
    {
        source = string.IsNullOrWhiteSpace(source) ? null : source.Trim();
        note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (source?.Length > RecordingSourceMax || note?.Length > AttachmentNoteMax)
            return new(400, "Text je příliš dlouhý.");
        if (manualDuration is <= 0 or >= VideoDuration.MaxSeconds)
            return new(400, "Neplatná délka videa.");
        if (recordedAt is { } r && r > time.GetUtcNow().AddDays(1))
            return new(400, "Datum pořízení nemůže být v budoucnosti.");

        var c = await access.FindForPcrAsync(user, caseId, ct: ct);
        if (c is null)
            return new(404, "Případ nebyl nalezen.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockCaseAsync(caseId, ct);
        await db.Entry(c).ReloadAsync(ct);
        if (!CaseAccessService.PcrCanEdit(c))
            return new(409, "Případ už byl odeslán, údaje nelze měnit.");
        var a = await db.Attachments.FirstOrDefaultAsync(x => x.Id == attachmentId && x.CaseId == caseId, ct);
        if (a is null || a.Status != AttachmentStatus.Complete)
            return new(404, "Příloha nebyla nalezena.");

        var changed = new List<string>();
        if (a.RecordedAt != recordedAt) { a.RecordedAt = recordedAt; changed.Add("čas pořízení"); }
        if (a.RecordingSource != source) { a.RecordingSource = source; changed.Add("místo/zdroj"); }
        if (a.Note != note) { a.Note = note; changed.Add("poznámka"); }
        if (!a.IsArchive && (a.DurationSeconds is null || a.DurationManual))
        {
            var d = manualDuration is null ? (double?)null : Math.Round(manualDuration.Value);
            if (a.DurationSeconds != d) { a.DurationSeconds = d; a.DurationManual = d is not null; changed.Add("délka"); }
        }
        if (changed.Count == 0)
            return new(200, "Beze změn.", a.Id);
        audit.Add(AuditService.Actions.AttachmentDetailsUpdated, caseId: caseId, target: $"attachment:{a.Id}",
            detail: "změněno: " + string.Join(", ", changed));
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(200, "Údaje o záznamu byly uloženy.", a.Id);
    }

    /// <summary>Odebere přílohu rozpracovaného případu (záznam i soubory). Jen pro PČR s právem úprav.</summary>
    public async Task<UploadResult> RemoveAsync(ClaimsPrincipal user, Guid caseId, Guid attachmentId, CancellationToken ct = default)
    {
        var c = await access.FindForPcrAsync(user, caseId, ct: ct);
        if (c is null)
            return new(404, "Případ nebyl nalezen.");

        Attachment? a;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await LockCaseAsync(caseId, ct);
            await db.Entry(c).ReloadAsync(ct);
            if (!CaseAccessService.PcrCanEdit(c))
                return new(409, "Případ už byl odeslán, přílohy nelze odebírat.");
            a = await db.Attachments.FirstOrDefaultAsync(x => x.Id == attachmentId && x.CaseId == caseId, ct);
            if (a is null)
                return new(404, "Příloha nebyla nalezena.");
            db.Attachments.Remove(a);
            audit.Add(AuditService.Actions.AttachmentRemoved, caseId: caseId, target: $"attachment:{a.Id}", detail: $"status={a.Status}");
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        // Soubory až po commitu: když smazání selže, zůstane jen osiřelý soubor (úklid), ne záznam bez souboru.
        TryDelete(TempPath(a.Id));
        if (a.ScanStatus == ScanStatus.Infected)
            return new(200, "Příloha byla odebrána. Zachycený soubor zůstává v karanténě pro správce.", a.Id);
        TryDelete(FinalPath(a));
        return new(200, "Příloha byla odebrána.", a.Id);
    }

    /// <summary>
    /// Místo, které ještě zaberou běžící uploady: ohlášená velikost minus to, co už leží v dočasném souboru
    /// (to už je z volného místa odečteno). Visící uploady (přerušené) se počítají, dokud je neuklidí úklid.
    /// </summary>
    public async Task<long> ReservedBytesAsync(CancellationToken ct = default)
    {
        var uploading = await db.Attachments.AsNoTracking()
            .Where(a => a.Status == AttachmentStatus.Uploading)
            .Select(a => new { a.Id, a.DeclaredSize })
            .ToListAsync(ct);
        long reserved = 0;
        foreach (var a in uploading)
        {
            var temp = new FileInfo(TempPath(a.Id));
            reserved += Math.Max(0, a.DeclaredSize - (temp.Exists ? temp.Length : 0));
        }
        return reserved;
    }

    private Task LockCaseAsync(Guid caseId, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM cases WHERE id = {caseId} FOR UPDATE", ct);

    private async Task<UploadResult> FailAsync(Attachment attachment, string temp, int status, string reason)
    {
        TryDelete(temp);
        try
        {
            var current = await db.Attachments.FirstOrDefaultAsync(a => a.Id == attachment.Id, CancellationToken.None);
            if (current is { Status: AttachmentStatus.Uploading })
            {
                current.Status = AttachmentStatus.Failed;
                current.FailureReason = reason;
                audit.Add(AuditService.Actions.AttachmentUploadFailed, caseId: current.CaseId, target: $"attachment:{current.Id}", detail: reason,
                    success: false);
                await db.SaveChangesAsync(CancellationToken.None);
            }
        }
        catch (Exception ex)
        {
            // Nepovedený zápis stavu dořeší úklid (visící Uploading → Failed).
            log.LogError(ex, "Nepodařilo se označit přílohu {AttachmentId} jako selhanou", attachment.Id);
        }
        return new(status, reason, attachment.Id);
    }

    public void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException ex)
        {
            log.LogWarning("Soubor {Path} se nepodařilo smazat: {Error}", Path.GetFileName(path), ex.Message);
        }
    }

    /// <summary>
    /// Původní název jen jako metadata: bez cesty, řídicích a neviditelných formátovacích znaků
    /// (Unicode Cf – např. U+202E obrací směr textu a umí zamaskovat skutečnou příponu; Zl/Zp oddělovače řádků)
    /// a s rozumnou délkou.
    /// </summary>
    public static string? SanitizeFileName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var name = raw.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        name = new string(name.Where(ch => !char.IsControl(ch) && char.GetUnicodeCategory(ch) is not
            (System.Globalization.UnicodeCategory.Format or System.Globalization.UnicodeCategory.LineSeparator
             or System.Globalization.UnicodeCategory.ParagraphSeparator)).ToArray()).Trim();
        if (name.Length == 0 || name is "." or "..") return null;
        if (name.Length > 255)
        {
            var ext = Path.GetExtension(name);
            name = name[..(255 - ext.Length)] + ext;
        }
        return name;
    }
}
