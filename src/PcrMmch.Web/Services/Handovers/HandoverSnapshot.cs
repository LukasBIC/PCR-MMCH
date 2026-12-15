using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace PcrMmch.Web.Services.Handovers;

/// <summary>
/// Neměnný snímek předaných údajů v okamžiku odeslání (ukládá se jako jsonb a z něj se generuje PDF).
/// Verze schématu umožní budoucí změny bez reinterpretace starých snímků.
/// Schéma 2: druh přestupku v údajích o případu (volitelné pole; snímky schématu 1 ho nemají = Neurčeno).
/// </summary>
public record HandoverSnapshot(
    int Schema,
    string HandoverNumber,
    DateTimeOffset SubmittedAt,
    SnapshotParty Sender,
    SnapshotParty Recipient,
    SnapshotUser SubmittedBy,
    SnapshotCase Case,
    IReadOnlyList<SnapshotAttachment> Attachments)
{
    public const int CurrentSchema = 2;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        WriteIndented = false,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static HandoverSnapshot FromJson(string json) => JsonSerializer.Deserialize<HandoverSnapshot>(json, Json)!;

    [JsonIgnore]
    public long TotalBytes => Attachments.Sum(a => a.SizeBytes);
}

public record SnapshotParty(string Name, string ShortName);
public record SnapshotUser(Guid Id, string UserName, string FullName);
public record SnapshotCase(Guid Id, string CaseNumber, string Title, string OffenderInfo, string? Description, int ShredYear, DateTimeOffset CreatedAt,
    [property: JsonConverter(typeof(JsonStringEnumConverter<Domain.OffenseKind>))] Domain.OffenseKind? OffenseKind = null);
public record SnapshotAttachment(Guid Id, string OriginalFileName, long SizeBytes, string Sha256, string ContentType, DateTimeOffset UploadedAt);
