using System.Buffers;
using System.IO.Compression;

namespace PcrMmch.Web.Services.Antivirus;

/// <summary>
/// Vlastní kontrola ZIP archivu před antivirem. clamd některé případy nepozná (ověřeno 18. 12. 2026 s ClamAV 1.5.5:
/// ZIP64 bombu 4,2 GB nul i poškozený archiv vyhodnotil „OK“), proto se archiv skutečně rozbalí do prázdna se sdíleným
/// limitem a kontroluje se:
///  - čitelnost (centrální adresář, CRC, podporovaná komprese) – nečitelný = podezřelý,
///  - šifrování kterékoli položky – nejde zkontrolovat = podezřelý,
///  - objem rozbalených dat, počet souborů a hloubka vnoření (ZIP bomby),
///  - vnořené ZIP archivy rekurzivně (rozbalí se do dočasného souboru, který se hned smaže).
/// Nález má tvar názvu signatury „PcrMmch.Zip.*“; null = archiv v pořádku a jde k antiviru.
/// </summary>
public sealed class ZipInspector(long maxUncompressedBytes, int maxEntries, int maxDepth, string tempDir)
{
    public const string Unreadable = "PcrMmch.Zip.Unreadable";
    public const string Encrypted = "PcrMmch.Zip.Encrypted";
    public const string UnsupportedCompression = "PcrMmch.Zip.UnsupportedCompression";
    public const string Bomb = "PcrMmch.Zip.Bomb";
    public const string TooManyFiles = "PcrMmch.Zip.TooManyFiles";
    public const string TooDeep = "PcrMmch.Zip.TooDeep";

    private long remaining = maxUncompressedBytes;
    private int entries;

    /// <summary>Lidsky čitelný popis nálezu (aplikační i heuristiky clamd), jinak null.</summary>
    public static string? Describe(string? signature) => signature switch
    {
        Unreadable => "nečitelný nebo poškozený archiv",
        Encrypted or "Heuristics.Encrypted.Zip" or "Heuristics.Encrypted.RAR" or "Heuristics.Encrypted.7Zip"
            or "Heuristics.Encrypted.PDF" => "šifrovaný archiv nebo dokument – obsah nejde zkontrolovat",
        UnsupportedCompression => "archiv s nepodporovanou kompresí – zabalte běžným ZIP",
        Bomb => "archiv se rozbalí na příliš velký objem (možná ZIP bomba)",
        TooManyFiles => "archiv obsahuje příliš mnoho souborů",
        TooDeep => "příliš mnoho vnořených archivů",
        { } s when s.StartsWith("Heuristics.Limits.Exceeded", StringComparison.Ordinal) => "překročen limit antivirové kontroly (možná ZIP bomba)",
        { } s when s.StartsWith("Heuristics.", StringComparison.Ordinal) => "podezřelý obsah (heuristika antiviru)",
        _ => null,
    };

    public async Task<string?> InspectAsync(string path, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous);
        return await InspectAsync(fs, 1, ct);
    }

    private async Task<string?> InspectAsync(Stream zip, int depth, CancellationToken ct)
    {
        if (depth > maxDepth) return TooDeep;
        ZipArchive archive;
        try { archive = new ZipArchive(zip, ZipArchiveMode.Read, leaveOpen: true); }
        catch (InvalidDataException) { return Unreadable; }
        using (archive)
        {
            IReadOnlyList<ZipArchiveEntry> list;
            try { list = archive.Entries; }
            catch (InvalidDataException) { return Unreadable; }
            if (list.Count == 0) return Unreadable;   // prázdný archiv nemá smysl předávat
            foreach (var entry in list)
            {
                ct.ThrowIfCancellationRequested();
                if (++entries > maxEntries) return TooManyFiles;
                if (entry.IsEncrypted) return Encrypted;
                if (entry.FullName.EndsWith('/') && entry.Length == 0) continue;   // adresář
                if (entry.Length > remaining) return Bomb;                     // ohlášená velikost už sama přes limit

                var finding = await ReadEntryAsync(entry, depth, ct);
                if (finding is not null) return finding;
            }
        }
        return null;
    }

    /// <summary>Rozbalí položku do prázdna (počítá skutečné bajty); vnořený ZIP do dočasného souboru a zkontroluje ho.</summary>
    private async Task<string?> ReadEntryAsync(ZipArchiveEntry entry, int depth, CancellationToken ct)
    {
        string? nestedPath = null;
        var buffer = ArrayPool<byte>.Shared.Rent(1 << 20);
        try
        {
            Stream entryStream;
            try { entryStream = entry.Open(); }
            catch (InvalidDataException) { return Unreadable; }
            catch (NotSupportedException) { return UnsupportedCompression; }
            await using (entryStream)
            {
                var head = new byte[4];
                var headLen = 0;
                FileStream? nested = null;
                try
                {
                    int n;
                    while ((n = await entryStream.ReadAsync(buffer.AsMemory(0, 1 << 20), ct)) > 0)
                    {
                        remaining -= n;
                        if (remaining < 0) return Bomb;
                        if (headLen < 4)
                        {
                            var take = Math.Min(4 - headLen, n);
                            buffer.AsSpan(0, take).CopyTo(head.AsSpan(headLen));
                            headLen += take;
                            if (headLen == 4 && head is [0x50, 0x4B, 0x03, 0x04])
                            {
                                nestedPath = Path.Combine(tempDir, $"zipcheck-{Guid.NewGuid():N}.tmp");
                                nested = new FileStream(nestedPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16,
                                    FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                            }
                        }
                        if (nested is not null) await nested.WriteAsync(buffer.AsMemory(0, n), ct);
                    }
                }
                catch (InvalidDataException) { if (nested is not null) await nested.DisposeAsync(); return Unreadable; }   // CRC, poškozená data
                catch (NotSupportedException) { if (nested is not null) await nested.DisposeAsync(); return UnsupportedCompression; }

                if (nested is null) return null;
                await using (nested)
                {
                    nested.Position = 0;
                    return await InspectAsync(nested, depth + 1, ct);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            if (nestedPath is not null && File.Exists(nestedPath)) File.Delete(nestedPath);
        }
    }
}
