using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace PcrMmch.Web.Services.Handovers;

/// <summary>
/// Neměnný snímek předaných údajů v okamžiku odeslání (ukládá se jako jsonb a z něj se generuje PDF).
/// Verze schématu umožní budoucí změny bez reinterpretace starých snímků.
/// Schéma 2 (v0.7): profil předávajícího, účel a právní základ, odkaz na detail (QR), údaje o záznamech
/// a druh přestupku. Nová pole jsou volitelná – snímky schématu 1 se čtou beze změny (hodnoty null = u druhu Neurčeno)
/// a jejich PDF se nepřegenerovává.
/// Schéma 3 (v0.10): přestupce po částech (příjmení, jméno, datum narození; OffenderInfo = „PŘÍJMENÍ Jméno“ pro čtenáře
/// starších schémat) a datum skartace = datum odeslání + výchozí lhůta (ShredYear = rok tohoto data).
/// Schéma 4 (v0.12): výsledek antivirové kontroly příloh (Antivirus) a přílohy typu archiv ZIP (ContentType application/zip).
/// </summary>
public record HandoverSnapshot(
    int Schema,
    string HandoverNumber,
    DateTimeOffset SubmittedAt,
    SnapshotParty Sender,
    SnapshotParty Recipient,
    SnapshotUser SubmittedBy,
    SnapshotCase Case,
    IReadOnlyList<SnapshotAttachment> Attachments,
    string? Purpose = null,
    string? DetailUrl = null,
    string? Antivirus = null)
{
    public const int CurrentSchema = 4;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        WriteIndented = false,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static HandoverSnapshot FromJson(string json) => JsonSerializer.Deserialize<HandoverSnapshot>(json, Json)!;

    [JsonIgnore]
    public long TotalBytes => Attachments.Sum(a => a.SizeBytes);

    /// <summary>„2 videozáznamy a 1 archiv ZIP“ (jen videa = dosavadní text „2 videozáznamy“).</summary>
    [JsonIgnore]
    public bool HasArchives => Attachments.Any(a => a.IsArchive);
}

public record SnapshotParty(string Name, string ShortName);
public record SnapshotUser(Guid Id, string UserName, string FullName,
    string? Unit = null, string? ServiceNumber = null, string? Phone = null, string? Email = null);
public record SnapshotCase(Guid Id, string CaseNumber, string Title, string OffenderInfo, string? Description, int ShredYear, DateTimeOffset CreatedAt,
    [property: JsonConverter(typeof(JsonStringEnumConverter<Domain.OffenseKind>))] Domain.OffenseKind? OffenseKind = null,
    DateOnly? ShredDate = null,
    string? OffenderSurname = null, string? OffenderGivenName = null, DateOnly? OffenderBirthDate = null);
public record SnapshotAttachment(Guid Id, string OriginalFileName, long SizeBytes, string Sha256, string ContentType, DateTimeOffset UploadedAt,
    double? DurationSeconds = null, bool DurationManual = false, DateTimeOffset? RecordedAt = null,
    string? RecordingSource = null, string? Note = null)
{
    [JsonIgnore]
    public bool IsArchive => ContentType == "application/zip";
}
