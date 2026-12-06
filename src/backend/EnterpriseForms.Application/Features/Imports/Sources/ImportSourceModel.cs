namespace EnterpriseForms.Application.Features.Imports.Sources;

// Phase C13 WP2 (WP-0 §3.1, §3.10, §3.11): the neutral parsed form of an import source. The readers (CSV RFC 4180, JSON
// enterpriseforms.import.records.v1, the same-organization C12 JsonArchive) produce it; the mapper turns it into mapped candidates. A source
// value is customer data: it is never logged, audited, echoed in a report or used as an identifier (item paths are built from ordinals).

/// <summary>Whole-source refusal codes (no partial dry run, §3.11).</summary>
public static class ImportSourceErrorCodes
{
    public const string LimitExceeded = "IMPORT_LIMIT_EXCEEDED";
    public const string Malformed = "IMPORT_SOURCE_MALFORMED";
    public const string FormatUnsupported = "IMPORT_FORMAT_UNSUPPORTED";
    public const string CsvShapeUnsupported = "IMPORT_CSV_SHAPE_UNSUPPORTED";
    public const string IdentifierSpoofed = "IMPORT_IDENTIFIER_SPOOFED";
    public const string ArchiveInvalid = "IMPORT_ARCHIVE_INVALID";
    public const string ArchiveSignatureInvalid = "IMPORT_ARCHIVE_SIGNATURE_INVALID";
    public const string ArchiveOrganizationMismatch = "IMPORT_ARCHIVE_ORGANIZATION_MISMATCH";
    public const string ArchiveRequesterMismatch = "IMPORT_ARCHIVE_REQUESTER_MISMATCH";
    public const string SourceRejected = "IMPORT_SOURCE_REJECTED";
}

/// <summary>
/// A refusal of the whole source. <see cref="Detail"/> is a fixed, value-free explanation; <see cref="RowNumber"/>, <see cref="ColumnIndex"/>
/// and <see cref="EntryIndex"/> locate the refusal structurally (never a value, header text or entry name).
/// </summary>
public sealed class ImportSourceException(string code, string detail, int? rowNumber = null, int? columnIndex = null, int? entryIndex = null) : Exception(code + ": " + detail)
{
    public string Code { get; } = code;

    public string Detail { get; } = detail;

    public int? RowNumber { get; } = rowNumber;

    public int? ColumnIndex { get; } = columnIndex;

    public int? EntryIndex { get; } = entryIndex;
}

/// <summary>Engineering defaults of §3.11 (validated at startup by <c>ImportOptions</c>).</summary>
public sealed record ImportSourceLimits
{
    public long MaximumTextSourceBytes { get; init; } = 100L * 1024 * 1024;

    public long MaximumArchiveBytes { get; init; } = 2L * 1024 * 1024 * 1024;

    public int MaximumItems { get; init; } = 2000;

    public int MaximumFieldsPerRow { get; init; } = 250;

    public int MaximumValueLength { get; init; } = 4000;

    public int MaximumJsonDepth { get; init; } = 32;

    public long MaximumJsonTokens { get; init; } = 5_000_000;

    public int MaximumArchiveEntries { get; init; } = 10_000;

    public int MaximumDocumentsPerRecord { get; init; } = 100;

    public int MaximumDocumentEntries { get; init; } = 10_000;

    public int MaximumCsvColumns { get; init; } = 1024;

    public int MaximumCsvLineBytes { get; init; } = 1024 * 1024;

    /// <summary>A document version (UploadLimits: 500 MiB; the scanner's 600M is larger).</summary>
    public long MaximumDocumentBytes { get; init; } = 500L * 1024 * 1024;

    /// <summary>A JSON or manifest entry of an archive (scanned on its own before parsing).</summary>
    public long MaximumArchiveJsonEntryBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>Tree depth (roots are depth 1).</summary>
    public int MaximumTreeDepth { get; init; } = 8;
}

public enum ImportSourceValueKind
{
    /// <summary>A CSV cell, a JSON string, or an archive scalar's invariant text.</summary>
    Text,

    /// <summary>A JSON number (its exact token text, never re-formatted).</summary>
    Number,

    /// <summary>A JSON boolean (<c>true</c>/<c>false</c> text).</summary>
    Boolean,

    /// <summary>A JSON null (an explicit absent value).</summary>
    Null,

    /// <summary>A JSON array of strings (option keys of a multi-select) or archive option ids.</summary>
    List,
}

/// <summary>
/// One source value. <see cref="SourceKey"/> is structural: the CSV column index (invariant decimal text), the JSON <c>fieldKey</c>, or the
/// archive <c>FieldDefinitionId</c> (lower-case <c>D</c>). <see cref="Text"/> holds the scalar text; <see cref="Items"/> the list members
/// (JSON option keys; archive option ids).
/// </summary>
public sealed record ImportSourceValue(string SourceKey, ImportSourceValueKind Kind, string? Text, IReadOnlyList<string>? Items = null);

/// <summary>One repeating-group entry in source order. JSON: <see cref="GroupKey"/> is the group key; archive: null (the group follows from the field) and <see cref="OccurrenceKey"/> is the source occurrence id.</summary>
public sealed record ImportSourceGroupEntry(string? GroupKey, string OccurrenceKey, IReadOnlyList<ImportSourceValue> Values);

/// <summary>
/// One document version of an archive record, verified against the signed manifest (SHA-256 and size). <see cref="FileName"/> (the entry
/// name's last segment, already sanitized by the export) is customer data passed only to the document pipeline as the original file name;
/// <see cref="DeclaredContentType"/> is passed as the declared type, which the Worker's content sniffing decides (never trusted).
/// </summary>
public sealed record ImportSourceDocumentVersion(
    Guid SourceFileAttachmentId,
    int VersionNumber,
    Guid FieldDefinitionId,
    int EntryIndex,
    string Sha256Hex,
    long ByteLength,
    long DataOffset,
    string FileName = "document",
    string DeclaredContentType = "application/octet-stream");

/// <summary>
/// One source record (root or child). <see cref="RowNumber"/> is 1-based in source order (CSV: data row; JSON and archive: record order,
/// parents before their children). <see cref="ParentRowNumber"/> names the parent record (JSON nesting; an archive's signed parent link).
/// </summary>
public sealed record ImportSourceRecord(
    int RowNumber,
    string? SourceRecordKey,
    Guid? SourceFormDefinitionId,
    int? ParentRowNumber,
    string? ParentRelationshipKey,
    IReadOnlyList<ImportSourceValue> Values,
    IReadOnlyList<ImportSourceGroupEntry> GroupEntries,
    IReadOnlyList<ImportSourceDocumentVersion> Documents,
    IReadOnlyList<string> OwnershipClaims,
    bool PartialSource,
    int WithheldDocumentCount = 0);

/// <summary>
/// The verified signed statement of an archive (authenticity only; it confers nothing). <see cref="WithheldDocumentCount"/> (BL-DOCSEC-01
/// DS-2a review M1) is the number of document versions the signed manifest lists as withheld: above zero the archive is a partial package,
/// and its approval needs the importer's acknowledgement of <see cref="ManifestSha256"/> (held by the Authority).
/// </summary>
public sealed record ImportArchiveStatement(Guid OrganizationId, Guid ExportJobId, Guid ExportAuthorizationId, Guid RequestedByUserId, string ManifestSha256, DateTimeOffset PublishedOn,
    int WithheldDocumentCount = 0);

/// <summary>
/// A parsed source (in memory only). CSV: <see cref="ColumnCount"/> and the NFC header texts, used only to detect ownership-claim columns and
/// spoofed identifiers; headers are never stored, logged or echoed (mapping and reports use the column index).
/// </summary>
public sealed record ImportParsedSource(string Format, int ColumnCount, IReadOnlyList<string> Headers, IReadOnlyList<ImportSourceRecord> Records, ImportArchiveStatement? Archive);

/// <summary>Random access to the decrypted source (each read verifies and decrypts only the parts it covers).</summary>
public interface IImportSourceBytes
{
    long Length { get; }

    /// <summary>A stream over [offset, offset + length) of the plaintext source.</summary>
    Task<Stream> OpenAsync(long offset, long length, CancellationToken cancellationToken);
}
