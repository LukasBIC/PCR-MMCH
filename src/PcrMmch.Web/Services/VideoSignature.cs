namespace PcrMmch.Web.Services;

/// <summary>
/// Kontrola skutečného typu videa podle prvních bajtů souboru. Nenahrazuje antivirovou kontrolu –
/// jen odmítne soubory, které zjevně nejsou videem deklarovaného typu.
/// </summary>
public static class VideoSignature
{
    /// <summary>Kolik úvodních bajtů je potřeba k rozhodnutí.</summary>
    public const int HeaderLength = 12;

    public enum Kind { Unknown, IsoBmff, QuickTime, Avi, Matroska, Zip, Dav }

    /// <summary>
    /// Záznam z kamer / DVR Dahua (.dav, 0.14.0): prohlížeč ho neumí přehrát, ukládá a stahuje se jako obecná binární data.
    /// </summary>
    public const string DavContentType = "application/octet-stream";

    public static Kind Detect(ReadOnlySpan<byte> h)
    {
        if (h.Length < HeaderLength) return Kind.Unknown;
        var box = h.Slice(4, 4);
        // MP4 / MOV (ISO base media): [velikost][ftyp]
        if (box.SequenceEqual("ftyp"u8)) return Kind.IsoBmff;
        // Starší QuickTime soubory začínají jinou atomovou hlavičkou.
        if (box.SequenceEqual("moov"u8) || box.SequenceEqual("mdat"u8) || box.SequenceEqual("wide"u8)
            || box.SequenceEqual("free"u8) || box.SequenceEqual("skip"u8) || box.SequenceEqual("pnot"u8))
            return Kind.QuickTime;
        // AVI: RIFF....AVI␠
        if (h[..4].SequenceEqual("RIFF"u8) && h.Slice(8, 4).SequenceEqual("AVI "u8)) return Kind.Avi;
        // Matroska / WebM: EBML hlavička 1A 45 DF A3
        if (h[0] == 0x1A && h[1] == 0x45 && h[2] == 0xDF && h[3] == 0xA3) return Kind.Matroska;
        // ZIP: lokální hlavička prvního souboru „PK\x03\x04“ (prázdný archiv PK\x05\x06 ani dělený PK\x07\x08 se nepřijímá).
        if (h[0] == 0x50 && h[1] == 0x4B && h[2] == 0x03 && h[3] == 0x04) return Kind.Zip;
        // Dahua DAV: soubor začíná rámcem „DHAV“, novější exporty hlavičkou „DAHUA“ (stejně jako sonda dhav v FFmpeg).
        if (h[..4].SequenceEqual("DHAV"u8) || h[..5].SequenceEqual("DAHUA"u8)) return Kind.Dav;
        return Kind.Unknown;
    }

    /// <summary>Odpovídá obsah příponě? Vrací MIME typ, nebo null při neshodě.</summary>
    public static string? ContentTypeFor(string extension, Kind kind) => (extension.ToLowerInvariant(), kind) switch
    {
        (".mp4", Kind.IsoBmff) => "video/mp4",
        (".mov", Kind.IsoBmff or Kind.QuickTime) => "video/quicktime",
        (".avi", Kind.Avi) => "video/x-msvideo",
        (".mkv", Kind.Matroska) => "video/x-matroska",
        (".zip", Kind.Zip) => "application/zip",
        (".dav", Kind.Dav) => DavContentType,
        _ => null,
    };
}
