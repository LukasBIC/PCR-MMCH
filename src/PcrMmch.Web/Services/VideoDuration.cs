using System.Buffers.Binary;

namespace PcrMmch.Web.Services;

/// <summary>
/// Délka videa z hlavičky kontejneru – bez externích programů (ffprobe je v Debianu sestavený s GPL komponentami).
/// Čte jen strukturu souboru (MP4/MOV: moov/mvhd, AVI: hdrl/avih, MKV: Segment/Info/Duration), nikdy obsah stop.
/// Nejasný nebo poškozený soubor vrací null – PČR pak může délku zadat ručně.
/// </summary>
public static class VideoDuration
{
    /// <summary>Rozumný strop (48 h) – vyšší hodnota znamená chybnou hlavičku.</summary>
    public const double MaxSeconds = 48 * 3600;

    public static double? TryRead(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.RandomAccess);
            var head = new byte[12];
            if (fs.Read(head, 0, 12) < 12) return null;
            fs.Position = 0;
            double? d =
                head.AsSpan(0, 4).SequenceEqual("RIFF"u8) && head.AsSpan(8, 4).SequenceEqual("AVI "u8) ? Avi(fs)
                : head[0] == 0x1A && head[1] == 0x45 && head[2] == 0xDF && head[3] == 0xA3 ? Matroska(fs)
                : IsoBmff(fs);
            return d is > 0 and < MaxSeconds && double.IsFinite(d.Value) ? Math.Round(d.Value, 3) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or OverflowException or EndOfStreamException)
        {
            return null;
        }
    }

    // ---- MP4 / MOV (ISO BMFF, QuickTime): moov může být na začátku i na konci souboru. -------------------
    private static double? IsoBmff(Stream s)
    {
        if (FindBox(s, 0, s.Length, "moov"u8) is not { } moov) return null;
        if (FindBox(s, moov.Start, moov.End, "mvhd"u8) is not { } mvhd) return null;
        s.Position = mvhd.Start;
        var b = ReadExactly(s, (int)Math.Min(32, mvhd.End - mvhd.Start));
        if (b.Length < 20) return null;
        ulong timescale, duration;
        if (b[0] == 1)
        {
            if (b.Length < 32) return null;
            timescale = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(20));
            duration = BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(24));
        }
        else
        {
            timescale = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(12));
            duration = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(16));
            if (duration == uint.MaxValue) return null; // neznámá délka
        }
        return timescale == 0 ? null : duration / (double)timescale;
    }

    /// <summary>Najde box daného typu mezi start a end (jen na této úrovni); vrací rozsah jeho obsahu.</summary>
    private static (long Start, long End)? FindBox(Stream s, long start, long end, ReadOnlySpan<byte> type)
    {
        var pos = start;
        for (var guard = 0; pos + 8 <= end && guard < 10_000; guard++)
        {
            s.Position = pos;
            var h = ReadExactly(s, 8);
            long size = BinaryPrimitives.ReadUInt32BigEndian(h);
            var header = 8L;
            if (size == 1)
            {
                size = (long)BinaryPrimitives.ReadUInt64BigEndian(ReadExactly(s, 8));
                header = 16;
            }
            else if (size == 0)
            {
                size = end - pos; // box až do konce rodiče
            }
            if (size < header || pos + size > end) return null;
            if (h.AsSpan(4, 4).SequenceEqual(type)) return (pos + header, pos + size);
            pos += size;
        }
        return null;
    }

    // ---- AVI: RIFF 'AVI ' → LIST 'hdrl' → 'avih' (µs na snímek × počet snímků). -------------------------
    private static double? Avi(Stream s)
    {
        s.Position = 12;
        var end = Math.Min(s.Length, 1 << 20);
        while (s.Position + 8 <= end)
        {
            var h = ReadExactly(s, 8);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(4));
            if (h.AsSpan(0, 4).SequenceEqual("LIST"u8))
            {
                var listType = ReadExactly(s, 4);
                if (listType.AsSpan().SequenceEqual("hdrl"u8)) continue; // vnořit se do hdrl
                s.Position += size - 4 + (size & 1);
                continue;
            }
            if (h.AsSpan(0, 4).SequenceEqual("avih"u8))
            {
                if (size < 20) return null;
                var avih = ReadExactly(s, 20);
                var usPerFrame = BinaryPrimitives.ReadUInt32LittleEndian(avih);
                var frames = BinaryPrimitives.ReadUInt32LittleEndian(avih.AsSpan(16));
                return usPerFrame == 0 || frames == 0 ? null : usPerFrame * (double)frames / 1_000_000;
            }
            s.Position += size + (size & 1);
        }
        return null;
    }

    // ---- Matroska / WebM: EBML → Segment → Info → TimecodeScale (2AD7B1), Duration (4489, float). -------
    private const uint EbmlHeader = 0x1A45DFA3, Segment = 0x18538067, Info = 0x1549A966, Cluster = 0x1F43B675;
    private const uint TimecodeScale = 0x2AD7B1, DurationId = 0x4489;

    private static double? Matroska(Stream s)
    {
        var limit = Math.Min(s.Length, 16L << 20);
        // EBML hlavička
        var (id, size, unknown) = Element(s);
        if (id != EbmlHeader || unknown) return null;
        s.Position += size;
        (id, size, unknown) = Element(s);
        if (id != Segment) return null;
        var segEnd = unknown ? limit : Math.Min(limit, s.Position + size);
        while (s.Position < segEnd)
        {
            (id, size, unknown) = Element(s);
            if (unknown || id == Cluster) return null; // Info je vždy před clustery
            if (id != Info) { s.Position += size; continue; }
            var infoEnd = s.Position + size;
            ulong scale = 1_000_000;
            double? duration = null;
            while (s.Position < infoEnd)
            {
                var (cid, csize, _) = Element(s);
                if (csize > 8 && cid is TimecodeScale or DurationId) return null;
                var data = cid is TimecodeScale or DurationId ? ReadExactly(s, (int)csize) : null;
                if (data is null) { s.Position += csize; continue; }
                if (cid == TimecodeScale)
                {
                    scale = 0;
                    foreach (var x in data) scale = scale << 8 | x;
                }
                else
                {
                    duration = data.Length switch
                    {
                        4 => BinaryPrimitives.ReadSingleBigEndian(data),
                        8 => BinaryPrimitives.ReadDoubleBigEndian(data),
                        _ => null,
                    };
                }
            }
            return duration is null || scale == 0 ? null : duration * scale / 1e9;
        }
        return null;
    }

    /// <summary>EBML element: ID (1–4 B s délkovou značkou) a velikost (vint 1–8 B); „unknown“ = samé jedničky.</summary>
    private static (uint Id, long Size, bool Unknown) Element(Stream s)
    {
        var first = s.ReadByte();
        if (first <= 0) throw new EndOfStreamException();
        var idLen = LeadingLength(first, 4);
        uint id = (uint)first;
        for (var i = 1; i < idLen; i++) id = id << 8 | (uint)ReadByte(s);

        var b = ReadByte(s);
        var len = LeadingLength(b, 8);
        long value = b & (0xFF >> len);
        var allOnes = value == (0xFF >> len);
        for (var i = 1; i < len; i++)
        {
            var x = ReadByte(s);
            allOnes &= x == 0xFF;
            value = value << 8 | (long)x;
        }
        return (id, value, allOnes);
    }

    private static int LeadingLength(int b, int max)
    {
        for (var len = 1; len <= max; len++)
            if ((b & (0x80 >> (len - 1))) != 0) return len;
        throw new EndOfStreamException("Neplatný EBML vint.");
    }

    private static int ReadByte(Stream s) => s.ReadByte() is var x and >= 0 ? x : throw new EndOfStreamException();

    private static byte[] ReadExactly(Stream s, int count)
    {
        var b = new byte[count];
        s.ReadExactly(b);
        return b;
    }
}
