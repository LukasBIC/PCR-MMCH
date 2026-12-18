using System.Buffers;
using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Options;
using PcrMmch.Web.Infrastructure;

namespace PcrMmch.Web.Services.Antivirus;

public enum ClamdVerdict { Clean, Found, Error }

/// <summary>Odpověď clamd na INSTREAM: OK / nález (název) / chyba (text od clamd).</summary>
public sealed record ClamdScanResult(ClamdVerdict Verdict, string? Detail);

/// <summary>clamd neodpovídá (neběží, síť, vypršel čas) – soubor zůstává „Kontroluje se“ a zkusí se znovu.</summary>
public sealed class ClamdUnavailableException(string message, Exception? inner = null, bool timeout = false) : Exception(message, inner)
{
    public bool Timeout { get; } = timeout;
}

/// <summary>Verze z příkazu VERSION: „ClamAV 1.5.5/28215/Fri Dec 18 06:26:32 2026“.</summary>
public sealed record ClamdVersion(string Raw, string Engine, int? DatabaseVersion, DateTimeOffset? DatabaseDate)
{
    public string Short => DatabaseVersion is { } v ? $"{Engine}/{v}" : Engine;

    public static ClamdVersion Parse(string raw)
    {
        var parts = raw.Trim().Split('/', 3);
        int? db = parts.Length > 1 && int.TryParse(parts[1], out var v) ? v : null;
        DateTimeOffset? date = null;
        if (parts.Length > 2 && DateTime.TryParseExact(System.Text.RegularExpressions.Regex.Replace(parts[2].Trim(), @"\s+", " "),
                "ddd MMM d HH:mm:ss yyyy", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var d))
            date = new DateTimeOffset(d, TimeSpan.Zero);
        return new(raw.Trim(), parts[0].Trim(), db, date);
    }
}

/// <summary>
/// Klient clamd přes TCP (protokol „z“ – příkazy a odpovědi ukončené nulovým bajtem). Soubor se posílá příkazem INSTREAM
/// po blocích (4 bajty délky big-endian + data, konec = blok délky 0) – nikdy celý v paměti.
/// </summary>
public class ClamdClient(IOptions<AntivirusOptions> options)
{
    private const int ChunkSize = 1 << 20;
    private AntivirusOptions O => options.Value;

    public async Task<string> CommandAsync(string command, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, O.ConnectTimeoutSeconds) * 2));
        using var client = await ConnectAsync(cts.Token);
        var stream = client.GetStream();
        try
        {
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"z{command}\0"), cts.Token);
            return await ReadReplyAsync(stream, cts.Token) ?? throw new ClamdUnavailableException("clamd neodpověděl.");
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new ClamdUnavailableException("clamd neodpovídá: " + ex.Message, ex, ex is OperationCanceledException);
        }
    }

    public async Task<ClamdVersion> VersionAsync(CancellationToken ct = default) => ClamdVersion.Parse(await CommandAsync("VERSION", ct));

    public async Task<ClamdScanResult> ScanAsync(Stream data, CancellationToken ct = default)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, O.TimeoutSeconds)));
        using var client = await ConnectAsync(cts.Token);
        var stream = client.GetStream();
        var buffer = ArrayPool<byte>.Shared.Rent(ChunkSize + 4);
        try
        {
            await stream.WriteAsync("zINSTREAM\0"u8.ToArray(), cts.Token);
            try
            {
                int read;
                while ((read = await data.ReadAsync(buffer.AsMemory(4, ChunkSize), cts.Token)) > 0)
                {
                    BinaryPrimitives.WriteUInt32BigEndian(buffer, (uint)read);
                    await stream.WriteAsync(buffer.AsMemory(0, read + 4), cts.Token);
                }
                await stream.WriteAsync(new byte[4], cts.Token);
            }
            catch (IOException)
            {
                // clamd mohl spojení ukončit dřív (např. „INSTREAM size limit exceeded“) – odpověď si ještě přečteme.
            }
            var reply = await ReadReplyAsync(stream, cts.Token)
                        ?? throw new ClamdUnavailableException("clamd ukončil spojení bez odpovědi.");
            return ParseScanReply(reply);
        }
        catch (Exception ex) when (ex is IOException or SocketException || ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            throw new ClamdUnavailableException(ex is OperationCanceledException
                ? $"vypršel čas kontroly ({O.TimeoutSeconds} s)" : "spojení s clamd přerušeno: " + ex.Message, ex, ex is OperationCanceledException);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>„stream: OK“, „stream: Eicar-Test-Signature FOUND“, „INSTREAM size limit exceeded. ERROR“.</summary>
    public static ClamdScanResult ParseScanReply(string reply)
    {
        var r = reply.Trim();
        var body = r.StartsWith("stream:", StringComparison.Ordinal) ? r["stream:".Length..].Trim() : r;
        if (body == "OK") return new(ClamdVerdict.Clean, null);
        if (body.EndsWith(" FOUND", StringComparison.Ordinal)) return new(ClamdVerdict.Found, body[..^" FOUND".Length].Trim());
        if (body.EndsWith(" ERROR", StringComparison.Ordinal)) return new(ClamdVerdict.Error, body[..^" ERROR".Length].Trim());
        return new(ClamdVerdict.Error, "neočekávaná odpověď clamd: " + Truncate(body, 200));
    }

    private async Task<TcpClient> ConnectAsync(CancellationToken ct)
    {
        var client = new TcpClient { NoDelay = true };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, O.ConnectTimeoutSeconds)));
        try
        {
            await client.ConnectAsync(O.Host, O.Port, cts.Token);
            return client;
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            client.Dispose();
            throw new ClamdUnavailableException($"antivir {O.Host}:{O.Port} nedostupný ({(ex is SocketException se ? se.SocketErrorCode.ToString() : "časový limit spojení")})", ex);
        }
    }

    private static async Task<string?> ReadReplyAsync(NetworkStream stream, CancellationToken ct)
    {
        var buf = new byte[1024];
        var all = new List<byte>();
        while (all.Count < 8192)
        {
            var n = await stream.ReadAsync(buf, ct);
            if (n == 0) break;
            all.AddRange(buf.AsSpan(0, n));
            if (buf[n - 1] == 0) break;
        }
        return all.Count == 0 ? null : Encoding.UTF8.GetString(all.ToArray()).TrimEnd('\0', '\n');
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n] + "…";
}
