using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Features.Exports.ArtifactFormat;
using EnterpriseForms.Application.Features.Exports.Download;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Integrity;
using EnterpriseForms.Integrity.Exports;

namespace EnterpriseForms.Application.Features.Imports.Sources;

/// <summary>What a same-organization archive must be bound to (§3.10): the organization, the importer (requester binding I-11) and the pins.</summary>
public sealed record ImportArchiveExpectations(
    Guid OrganizationId,
    Guid ImporterUserId,
    bool RequireRequesterBinding,
    AuthorityExportSigningKeys SigningKeys,
    IReadOnlyCollection<string> TrustedSealKeyFingerprints);

/// <summary>
/// Phase C13 WP2 (WP-0 §3.1, §3.10, §3.11): the hardened reader of a C12 <c>JsonArchive</c> (a ZIP of stored entries written by
/// <see cref="StoredZipWriter"/>). The checks are independent and run in this order; none implies the next:
/// <list type="number">
/// <item><b>Container.</b> Total size; End Of Central Directory at the very end with an empty comment, one disk, no ZIP64; the entry count;
/// each central entry stored (method 0, ratio 1.0), UTF-8 flagged and otherwise flag-free (no encryption, no data descriptor), no extra
/// fields or comments, not a symlink or directory, equal to its local header (name, sizes, CRC, method, flags, time); local data contiguous
/// from offset 0 to the central directory with no gap or overlap; names valid UTF-8, NFC, relative, without <c>..</c>, a backslash, a
/// drive or colon, a leading <c>/</c> or control characters, unique ignoring case, and of a known shape.</item>
/// <item><b>Authenticity.</b> <c>manifest.json</c> and <c>manifest.signature.json</c> exist; every JSON entry is size-bounded, CRC-checked,
/// refused when it is itself a ZIP and scanned before it is parsed; the ES256 statement verifies against the pinned Authority keys
/// (<see cref="ExportSealVerification.Verify"/>); its format is <c>JsonArchive</c>, its <c>manifestSha256</c> is the SHA-256 of the
/// manifest bytes, its organization and (when bound) requester are the expected ones.</item>
/// <item><b>Integrity.</b> The manifest (strict C12 parser) belongs to the statement; every other entry is listed in the manifest with an
/// equal size (and, for JSON entries, an equal SHA-256 recomputed when read), every listed entry exists and the entries are in the manifest's
/// order followed by <c>manifest.json</c> and <c>manifest.signature.json</c> (AC-C13-15: a reordered entry is refused) — all before any record is
/// produced. With <c>verifyDocumentBytes</c> (the dry run; AI review M4, AC-C13-15) every document entry is also streamed in bounded windows
/// and its SHA-256 compared with the signed manifest's before the source is accepted; the executor checks the bytes again when it streams
/// them from <see cref="ImportSourceDocumentVersion.DataOffset"/>.</item>
/// <item><b>Records.</b> Parent links come only from the signed manifest's <c>childFormRecordIds</c> (two parents, a cycle or a
/// self-reference are refused); records are ordered roots first in manifest order, each followed by its children (preorder).</item>
/// </list>
/// Trust follows from none of this: owners, shares, classification and authorization evidence in the archive are ignored, and the declared
/// document content type is never used. A refusal names an entry index or row number, never a name or a value.
/// </summary>
public static partial class ArchiveImportReader
{
    public const string CompleteProjection = "Complete";

    public const string PartialProjection = "Partial";

    private const uint LocalHeaderSignature = 0x04034b50;
    private const uint CentralHeaderSignature = 0x02014b50;
    private const uint EndOfCentralDirectorySignature = 0x06054b50;
    private const int EndOfCentralDirectoryLength = 22;
    private const int CentralHeaderLength = 46;
    private const int LocalHeaderLength = 30;
    private const ushort Utf8Flag = 1 << 11;
    private const int MaximumNameBytes = 1024;
    private const string RecordsPrefix = "records/";
    private const string LayoutsPrefix = "layouts/";
    private const string DocumentsPrefix = "documents/";
    private const string JsonSuffix = ".json";
    private const int DocumentVerificationWindowBytes = 4 * 1024 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>The strict C12 <see cref="ExportJson"/> binding, additionally refusing duplicate properties, missing members and disallowed nulls.</summary>
    private static readonly JsonSerializerOptions StrictEntryOptions = new(ExportJson.Options)
    {
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = 16,
    };

    private enum EntryKind
    {
        Manifest,
        Signature,
        Record,
        Layout,
        Document,

        // Phase C17 (MigrationPackage / FullTenantAuthorized): accepted only by ReadMigrationPackageAsync.
        Definition,
        DefinitionVersion,
        Identities,
        History,
    }

    private sealed record ZipEntry(int Index, string Name, EntryKind Kind, uint Crc32, long Size, long HeaderOffset, long DataOffset, Guid? EntityId, int? VersionNumber);

    public static async Task<ImportParsedSource> ReadAsync(
        IImportSourceBytes source,
        ImportArchiveExpectations expected,
        ImportSourceLimits limits,
        Func<ReadOnlyMemory<byte>, CancellationToken, Task> scanJsonEntry,
        CancellationToken cancellationToken,
        bool verifyDocumentBytes = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(scanJsonEntry);

        // 1. Container.
        var entries = await ReadContainerAsync(source, limits, migration: false, cancellationToken).ConfigureAwait(false);
        var manifestEntry = entries.SingleOrDefault(e => e.Kind == EntryKind.Manifest) ?? throw Invalid("the archive has no manifest.json");
        var signatureEntry = entries.SingleOrDefault(e => e.Kind == EntryKind.Signature) ?? throw Invalid("the archive has no manifest.signature.json");

        // 2. Authenticity.
        var manifestBytes = await ReadJsonEntryAsync(source, manifestEntry, limits, scanJsonEntry, cancellationToken).ConfigureAwait(false);
        var signatureBytes = await ReadJsonEntryAsync(source, signatureEntry, limits, scanJsonEntry, cancellationToken).ConfigureAwait(false);
        var statement = VerifyStatement(signatureBytes, manifestBytes, expected, signatureEntry.Index);

        // 3. Integrity (the manifest is now authentic: its SHA-256 is the signed one).
        ExportManifestV1 manifest;
        try
        {
            manifest = ExportManifestJsonV1.Parse(manifestBytes);
        }
        catch (IntegrityFormatException)
        {
            throw Invalid("manifest.json is not a well-formed export manifest", manifestEntry.Index);
        }

        CheckManifestBinding(manifest, statement, manifestEntry.Index);
        var listed = CheckEntryList(manifest.Entries, entries);

        // Every JSON entry other than a record (the layouts) is read, size- and SHA-checked and scanned, although its content is not used.
        foreach (var layout in entries.Where(e => e.Kind == EntryKind.Layout))
        {
            var bytes = await ReadJsonEntryAsync(source, layout, limits, scanJsonEntry, cancellationToken).ConfigureAwait(false);
            CheckSha256(bytes, listed[layout.Name], layout.Index);
        }

        // 4. Records.
        var order = RecordOrder(manifest.Records, entries, limits);
        var manifestRecords = manifest.Records.ToDictionary(r => r.FormRecordId);
        var manifestDocuments = new Dictionary<(Guid, int), ExportManifestDocumentV1>();
        foreach (var document in manifest.Documents)
        {
            if (!manifestDocuments.TryAdd((document.FileAttachmentId, document.VersionNumber), document))
            {
                throw Invalid("the manifest lists a document version twice");
            }
        }

        // BL-DOCSEC-01 DS-2a review M1: the signed manifest's withheld document versions (shape checked by the strict parser), per record.
        var withheldByRecord = (manifest.WithheldDocuments ?? []).GroupBy(w => w.FormRecordId).ToDictionary(g => g.Key, g => g.Count());
        var byName = entries.ToDictionary(e => e.Name, StringComparer.Ordinal);
        var claimedDocuments = new HashSet<string>(StringComparer.Ordinal);
        var rowOf = new Dictionary<Guid, int>();
        var result = new List<ImportSourceRecord>(order.Count);
        var totalDocuments = 0;
        foreach (var (recordId, parentId) in order)
        {
            var rowNumber = result.Count + 1;
            rowOf[recordId] = rowNumber;
            var zip = byName[ExportEntryNames.Record(recordId)];
            var bytes = await ReadJsonEntryAsync(source, zip, limits, scanJsonEntry, cancellationToken).ConfigureAwait(false);
            CheckSha256(bytes, listed[zip.Name], zip.Index);
            ExportRecordEntryV1 entry;
            try
            {
                entry = JsonSerializer.Deserialize<ExportRecordEntryV1>(bytes, StrictEntryOptions) ?? throw Invalid("a record entry is empty", zip.Index, rowNumber);
            }
            catch (JsonException)
            {
                throw Invalid("a record entry is not a well-formed export record", zip.Index, rowNumber);
            }

            var record = BuildRecord(entry, manifestRecords[recordId], manifestDocuments, byName, listed, claimedDocuments, limits, zip.Index, rowNumber, parentId is { } p ? rowOf[p] : null,
                withheldByRecord.GetValueOrDefault(recordId));
            totalDocuments += record.Documents.Count;
            if (totalDocuments > limits.MaximumDocumentEntries)
            {
                throw Limit("the archive exceeds the maximum number of document versions", rowNumber);
            }

            result.Add(record);
        }

        if (entries.Any(e => e.Kind == EntryKind.Document && !claimedDocuments.Contains(e.Name)) || claimedDocuments.Count != manifestDocuments.Count)
        {
            throw Invalid("a document entry is not referenced by its record");
        }

        // Integrity of the document bytes (§3.10 step 2: an equal SHA-256 and size for every entry, before any row): streamed, one window held.
        if (verifyDocumentBytes)
        {
            foreach (var document in result.SelectMany(r => r.Documents))
            {
                if (!await ImportDocumentTransfer.MatchesAsync(source, document.DataOffset, document.ByteLength, document.Sha256Hex, DocumentVerificationWindowBytes, cancellationToken).ConfigureAwait(false))
                {
                    throw Invalid("a document entry does not match its SHA-256 in the signed manifest", document.EntryIndex);
                }
            }
        }

        return new ImportParsedSource(ImportSourceFormats.JsonArchive, 0, [], result,
            new ImportArchiveStatement(statement.OrganizationId, statement.ExportJobId, statement.ExportAuthorizationId, statement.RequestedByUserId, statement.ManifestSha256, statement.PublishedOn,
                manifest.WithheldDocuments?.Count ?? 0));
    }

    // ---------------------------------------------------------------- container

    private static async Task<List<ZipEntry>> ReadContainerAsync(IImportSourceBytes source, ImportSourceLimits limits, bool migration, CancellationToken cancellationToken)
    {
        var length = source.Length;
        if (length > limits.MaximumArchiveBytes)
        {
            throw Limit("the archive exceeds the maximum archive size");
        }

        if (length < EndOfCentralDirectoryLength)
        {
            throw Invalid("the archive is too short to be a ZIP");
        }

        var end = await ReadBytesAsync(source, length - EndOfCentralDirectoryLength, EndOfCentralDirectoryLength, cancellationToken).ConfigureAwait(false);
        var count = BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(10));
        var centralSize = BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(12));
        var centralOffset = BinaryPrimitives.ReadUInt32LittleEndian(end.AsSpan(16));
        if (BinaryPrimitives.ReadUInt32LittleEndian(end) != EndOfCentralDirectorySignature
            || BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(4)) != 0 || BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(6)) != 0
            || BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(8)) != count || BinaryPrimitives.ReadUInt16LittleEndian(end.AsSpan(20)) != 0)
        {
            throw Invalid("the end of central directory is not at the end of the archive, spans disks or has a comment");
        }

        if (count == ushort.MaxValue || centralSize == uint.MaxValue || centralOffset == uint.MaxValue)
        {
            throw Invalid("ZIP64 archives are not accepted");
        }

        if (count > limits.MaximumArchiveEntries)
        {
            throw Limit("the archive exceeds the maximum number of entries");
        }

        if ((long)centralOffset + centralSize != length - EndOfCentralDirectoryLength || centralSize > (long)count * (CentralHeaderLength + MaximumNameBytes))
        {
            throw Invalid("the central directory does not end where the end record begins");
        }

        var central = await ReadBytesAsync(source, centralOffset, (int)centralSize, cancellationToken).ConfigureAwait(false);
        var entries = new List<ZipEntry>(count);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var position = 0;
        long expectedOffset = 0;
        for (var index = 0; index < count; index++)
        {
            if (position + CentralHeaderLength > central.Length)
            {
                throw Invalid("the central directory is truncated", index);
            }

            var (signature, madeBy, needed, flags, method, time, date, crc, compressed, uncompressed, nameLength, extraLength, commentLength, diskStart, external, localOffset) = CentralHeader(central, position);
            if (signature != CentralHeaderSignature)
            {
                throw Invalid("a central directory header is malformed", index);
            }

            if (flags != Utf8Flag)
            {
                throw Invalid("an entry is encrypted, uses a data descriptor or other flags, or does not declare a UTF-8 name", index);
            }

            if (method != 0 || compressed != uncompressed)
            {
                throw Invalid("an entry is not stored (only uncompressed entries are accepted)", index);
            }

            if (uncompressed == uint.MaxValue || extraLength != 0 || commentLength != 0 || diskStart != 0)
            {
                throw Invalid("an entry has extra fields, a comment, a ZIP64 size or another disk", index);
            }

            if (IsLinkOrDirectory(madeBy, external))
            {
                throw Invalid("an entry is a symbolic link, a directory or not a regular file", index);
            }

            if (nameLength is 0 or > MaximumNameBytes || position + CentralHeaderLength + nameLength > central.Length)
            {
                throw Invalid("an entry name is empty, too long or truncated", index);
            }

            var nameBytes = central.AsSpan(position + CentralHeaderLength, nameLength).ToArray();
            var name = EntryName(nameBytes, index);
            if (!names.Add(name))
            {
                throw Invalid("two entry names are equal ignoring case", index);
            }

            var (kind, entityId, version) = Classify(name, index, migration);
            if (localOffset != expectedOffset)
            {
                throw Invalid("local entry data is not contiguous (a gap or an overlap)", index);
            }

            // The local header must equal its central entry.
            var local = await ReadBytesAsync(source, localOffset, LocalHeaderLength + nameLength, cancellationToken).ConfigureAwait(false);
            if (BinaryPrimitives.ReadUInt32LittleEndian(local) != LocalHeaderSignature
                || BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(4)) != needed
                || BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(6)) != flags
                || BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(8)) != method
                || BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(10)) != time
                || BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(12)) != date
                || BinaryPrimitives.ReadUInt32LittleEndian(local.AsSpan(14)) != crc
                || BinaryPrimitives.ReadUInt32LittleEndian(local.AsSpan(18)) != compressed
                || BinaryPrimitives.ReadUInt32LittleEndian(local.AsSpan(22)) != uncompressed
                || BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(26)) != nameLength
                || BinaryPrimitives.ReadUInt16LittleEndian(local.AsSpan(28)) != 0
                || !local.AsSpan(LocalHeaderLength).SequenceEqual(nameBytes))
            {
                throw Invalid("a local header differs from its central directory entry", index);
            }

            var dataOffset = (long)localOffset + LocalHeaderLength + nameLength;
            expectedOffset = dataOffset + uncompressed;
            if (expectedOffset > centralOffset)
            {
                throw Invalid("local entry data overlaps the central directory", index);
            }

            entries.Add(new ZipEntry(index, name, kind, crc, uncompressed, localOffset, dataOffset, entityId, version));
            position += CentralHeaderLength + nameLength;
        }

        if (position != central.Length || expectedOffset != centralOffset)
        {
            throw Invalid("the central directory or the local data has a gap or trailing bytes");
        }

        return entries;
    }

    private static (uint Signature, ushort MadeBy, ushort Needed, ushort Flags, ushort Method, ushort Time, ushort Date, uint Crc, uint Compressed, uint Uncompressed,
        ushort NameLength, ushort ExtraLength, ushort CommentLength, ushort DiskStart, uint External, uint LocalOffset) CentralHeader(byte[] central, int position)
    {
        var header = central.AsSpan(position);
        return (BinaryPrimitives.ReadUInt32LittleEndian(header), BinaryPrimitives.ReadUInt16LittleEndian(header[4..]), BinaryPrimitives.ReadUInt16LittleEndian(header[6..]),
            BinaryPrimitives.ReadUInt16LittleEndian(header[8..]), BinaryPrimitives.ReadUInt16LittleEndian(header[10..]), BinaryPrimitives.ReadUInt16LittleEndian(header[12..]),
            BinaryPrimitives.ReadUInt16LittleEndian(header[14..]), BinaryPrimitives.ReadUInt32LittleEndian(header[16..]), BinaryPrimitives.ReadUInt32LittleEndian(header[20..]),
            BinaryPrimitives.ReadUInt32LittleEndian(header[24..]), BinaryPrimitives.ReadUInt16LittleEndian(header[28..]), BinaryPrimitives.ReadUInt16LittleEndian(header[30..]),
            BinaryPrimitives.ReadUInt16LittleEndian(header[32..]), BinaryPrimitives.ReadUInt16LittleEndian(header[34..]), BinaryPrimitives.ReadUInt32LittleEndian(header[38..]),
            BinaryPrimitives.ReadUInt32LittleEndian(header[42..]));
    }

    /// <summary>A Unix symlink, directory or other non-regular mode (external attributes, high word), or an MS-DOS directory or volume attribute.</summary>
    private static bool IsLinkOrDirectory(ushort madeBy, uint external)
    {
        const uint TypeMask = 0xF000;
        var mode = external >> 16;
        var type = mode & TypeMask;
        if (type is not 0 and not 0x8000)
        {
            return true; // 0xA000 symlink, 0x4000 directory and every other non-regular file type
        }

        // MS-DOS attributes: 0x10 directory, 0x08 volume label (a Unix host carries its mode in the high word instead).
        return (madeBy >> 8) != 3 && (external & 0x18) != 0;
    }

    private static string EntryName(ReadOnlySpan<byte> bytes, int index)
    {
        string name;
        try
        {
            name = StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw Invalid("an entry name is not valid UTF-8", index);
        }

        if (!name.IsNormalized(NormalizationForm.FormC))
        {
            throw Invalid("an entry name is not NFC", index);
        }

        if (ExportEntryNames.IsUnsafeEntryName(name))
        {
            throw Invalid("an entry name is absolute, contains a traversal segment, a backslash, a drive or colon, or a control character", index);
        }

        return name;
    }

    private static (EntryKind Kind, Guid? EntityId, int? VersionNumber) Classify(string name, int index, bool migration)
    {
        if (migration && ClassifyMigration(name) is { } governance)
        {
            return governance;
        }

        if (name == ExportEntryNames.Manifest)
        {
            return (EntryKind.Manifest, null, null);
        }

        if (name == ExportEntryNames.ManifestSignature)
        {
            return (EntryKind.Signature, null, null);
        }

        if (CanonicalIdIn(name, RecordsPrefix) is { } recordId)
        {
            return (EntryKind.Record, recordId, null);
        }

        if (CanonicalIdIn(name, LayoutsPrefix) is { } layoutId)
        {
            return (EntryKind.Layout, layoutId, null);
        }

        var segments = name.Split('/');
        if (segments.Length == 4 && segments[0] + "/" == DocumentsPrefix && Guid.TryParseExact(segments[1], "D", out var attachmentId) && attachmentId.ToString("D") == segments[1]
            && int.TryParse(segments[2], NumberStyles.None, CultureInfo.InvariantCulture, out var version) && version >= 1 && version.ToString(CultureInfo.InvariantCulture) == segments[2])
        {
            return (EntryKind.Document, attachmentId, version);
        }

        throw Invalid("an entry name has an unknown shape", index);
    }

    private static Guid? CanonicalIdIn(string name, string prefix)
    {
        if (!name.StartsWith(prefix, StringComparison.Ordinal) || !name.EndsWith(JsonSuffix, StringComparison.Ordinal))
        {
            return null;
        }

        var text = name[prefix.Length..^JsonSuffix.Length];
        return Guid.TryParseExact(text, "D", out var id) && id.ToString("D") == text ? id : null;
    }

    private static async Task<byte[]> ReadJsonEntryAsync(IImportSourceBytes source, ZipEntry entry, ImportSourceLimits limits, Func<ReadOnlyMemory<byte>, CancellationToken, Task> scan, CancellationToken cancellationToken)
    {
        if (entry.Size > Math.Min(limits.MaximumArchiveJsonEntryBytes, Array.MaxLength))
        {
            throw Limit("a JSON entry of the archive exceeds the maximum entry size", entryIndex: entry.Index);
        }

        if (entry.Size == 0)
        {
            throw Invalid("a JSON entry of the archive is empty", entry.Index);
        }

        var bytes = await ReadBytesAsync(source, entry.DataOffset, (int)entry.Size, cancellationToken).ConfigureAwait(false);
        var crc = Crc32Accumulator.Create();
        crc.Append(bytes);
        if (crc.Value != entry.Crc32)
        {
            throw Invalid("a JSON entry fails its CRC-32", entry.Index);
        }

        if (bytes.Length >= 2 && bytes[0] == (byte)'P' && bytes[1] == (byte)'K')
        {
            throw Invalid("a JSON entry is itself an archive (nested archives are refused)", entry.Index);
        }

        await scan(bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    private static async Task<byte[]> ReadBytesAsync(IImportSourceBytes source, long offset, int length, CancellationToken cancellationToken)
    {
        var buffer = new byte[length];
        try
        {
            var stream = await source.OpenAsync(offset, length, cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                await stream.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (EndOfStreamException)
        {
            throw Invalid("the archive ends before a declared region");
        }

        return buffer;
    }

    // ---------------------------------------------------------------- authenticity

    private static ExportManifestStatementV1 VerifyStatement(byte[] signatureBytes, byte[] manifestBytes, ImportArchiveExpectations expected, int signatureIndex)
    {
        var statement = VerifySignedStatement(signatureBytes, manifestBytes, expected.SigningKeys, expected.TrustedSealKeyFingerprints, signatureIndex);
        if (statement.Format != ExportFormats.JsonArchive)
        {
            throw Invalid("the signed statement is not for a JSON archive", signatureIndex);
        }

        if (statement.OrganizationId != expected.OrganizationId)
        {
            throw new ImportSourceException(ImportSourceErrorCodes.ArchiveOrganizationMismatch, "the archive was exported from another organization");
        }

        if (expected.RequireRequesterBinding && statement.RequestedByUserId != expected.ImporterUserId)
        {
            throw new ImportSourceException(ImportSourceErrorCodes.ArchiveRequesterMismatch, "the archive was exported by another user");
        }

        return statement;
    }

    /// <summary>The ES256 statement verified against the pinned Authority keys, its parsed copy consistent with it, covering exactly these manifest bytes.</summary>
    private static ExportManifestStatementV1 VerifySignedStatement(byte[] signatureBytes, byte[] manifestBytes, AuthorityExportSigningKeys signingKeys, IReadOnlyCollection<string> trustedFingerprints, int signatureIndex)
    {
        ExportManifestSignatureDocument document;
        try
        {
            document = JsonSerializer.Deserialize<ExportManifestSignatureDocument>(signatureBytes, StrictEntryOptions) ?? throw ArchiveSignatureRefused(signatureIndex);
        }
        catch (JsonException)
        {
            throw ArchiveSignatureRefused(signatureIndex);
        }

        if (document.StatementCopyIsAuthoritative)
        {
            throw ArchiveSignatureRefused(signatureIndex);
        }

        ExportManifestStatementV1 statement;
        try
        {
            statement = ExportSealVerification.Verify(signingKeys, trustedFingerprints,
                new AuthorityExportPublication(document.Statement.ManifestSha256, document.Statement.RecordSetDigest, document.Statement.ArtifactPartsDigest, document.Statement.ContentSha256, [],
                    document.StatementBase64, document.SignatureBase64, document.Algorithm, document.SigningKeyName, document.SigningKeyVersion, document.Statement.PublishedOn, document.Statement.PublishedOn));
        }
        catch (ExportSealVerificationException)
        {
            throw ArchiveSignatureRefused(signatureIndex);
        }

        // The parsed copy is not authoritative, but a copy that disagrees with the signed statement is not a C12 signature document.
        var copy = document.Statement;
        if (copy.Domain != ExportManifestSealV1.Domain || copy.OrganizationId != statement.OrganizationId || copy.ExportJobId != statement.ExportJobId
            || copy.ExportAuthorizationId != statement.ExportAuthorizationId || copy.RequestedByUserId != statement.RequestedByUserId || copy.RecordSetDigest != statement.RecordSetDigest
            || copy.ManifestSha256 != statement.ManifestSha256 || copy.ContentSha256 != statement.ContentSha256 || copy.ArtifactPartsDigest != statement.ArtifactPartsDigest
            || copy.Intent != statement.Intent || copy.Format != statement.Format)
        {
            throw ArchiveSignatureRefused(signatureIndex);
        }

        if (statement.ManifestSha256 != Convert.ToHexStringLower(SHA256.HashData(manifestBytes)))
        {
            throw new ImportSourceException(ImportSourceErrorCodes.ArchiveSignatureInvalid, "the signed statement does not cover this manifest", entryIndex: signatureIndex);
        }

        return statement;
    }

    private static void CheckManifestBinding(ExportManifestV1 manifest, ExportManifestStatementV1 statement, int index)
    {
        string recordSetDigest;
        try
        {
            recordSetDigest = ExportManifestSealV1.RecordSetDigest(manifest.Records.Select(r => new ExportRecordLineV1(r.FormRecordId, r.FormDefinitionId, r.CommittedOperationId)));
        }
        catch (IntegrityFormatException)
        {
            throw Invalid("the manifest lists a record twice", index);
        }

        if (!ExportManifestJsonV1.IsSupportedSchemaVersion(manifest.SchemaVersion) || manifest.OrganizationId != statement.OrganizationId || manifest.ExportJobId != statement.ExportJobId
            || manifest.ExportAuthorizationId != statement.ExportAuthorizationId || manifest.RequestedByUserId != statement.RequestedByUserId
            || manifest.Format != ExportFormats.JsonArchive || manifest.Lossy || manifest.CsvContentSha256 is not null
            || manifest.RecordSetDigest != statement.RecordSetDigest || recordSetDigest != statement.RecordSetDigest)
        {
            throw Invalid("the manifest does not belong to the signed statement", index);
        }
    }

    // ---------------------------------------------------------------- integrity

    /// <summary>Every entry except the manifest and its signature is listed with its size, and every listed entry exists; returns the listing by name.</summary>
    private static Dictionary<string, ExportManifestEntryV1> CheckEntryList(IReadOnlyList<ExportManifestEntryV1> manifestEntries, List<ZipEntry> entries)
    {
        var listed = new Dictionary<string, ExportManifestEntryV1>(StringComparer.Ordinal);
        var ignoringCase = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in manifestEntries)
        {
            if (!listed.TryAdd(item.EntryName, item) || !ignoringCase.Add(item.EntryName))
            {
                throw Invalid("the manifest lists an entry twice");
            }

            if (!ExportManifestSealV1.IsDigestHex(item.Sha256) || item.ByteLength < 0)
            {
                throw Invalid("the manifest lists an entry with an invalid digest or size");
            }
        }

        var present = 0;
        foreach (var entry in entries.Where(e => e.Kind is not EntryKind.Manifest and not EntryKind.Signature))
        {
            if (!listed.TryGetValue(entry.Name, out var item))
            {
                throw Invalid("the archive contains an entry the manifest does not list", entry.Index);
            }

            if (item.ByteLength != entry.Size)
            {
                throw Invalid("an entry's size differs from the manifest", entry.Index);
            }

            present++;
        }

        if (present != listed.Count)
        {
            throw Invalid("the manifest lists an entry the archive does not contain");
        }

        // AC-C13-15 ("a missing, extra or reordered entry … refused before any row"): the signed manifest binds the entry order too. C12
        // (ExportDownloadHandlers) writes the listed entries in the manifest's order, then manifest.json, then manifest.signature.json; an
        // archive rebuilt in any other order (even with consistent headers, CRCs and contiguous data) is refused.
        var expectedOrder = manifestEntries.Select(e => e.EntryName).Append(ExportEntryNames.Manifest).Append(ExportEntryNames.ManifestSignature).ToList();
        var actualOrder = entries.OrderBy(e => e.Index).ToList();

        // Fifth AI review (defence in depth for c7da237d): the two lists have the same length too, so the positional comparison below covers
        // every expected entry (the checks above already imply it: each listed entry is present once, and the manifest and its signature are
        // found earlier).
        if (actualOrder.Count != expectedOrder.Count)
        {
            throw Invalid("the archive's entries are not in the signed manifest's order");
        }

        for (var position = 0; position < actualOrder.Count; position++)
        {
            if (position >= expectedOrder.Count || !string.Equals(actualOrder[position].Name, expectedOrder[position], StringComparison.Ordinal))
            {
                throw Invalid("the archive's entries are not in the signed manifest's order", actualOrder[position].Index);
            }
        }

        return listed;
    }

    private static void CheckSha256(byte[] bytes, ExportManifestEntryV1 listed, int index)
    {
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != listed.Sha256)
        {
            throw Invalid("an entry's SHA-256 differs from the manifest", index);
        }
    }

    /// <summary>Records in preorder with their signed parent: roots in manifest order, each followed by its children in the manifest's order.</summary>
    private static List<(Guid RecordId, Guid? ParentId)> RecordOrder(IReadOnlyList<ExportManifestRecordV1> manifestRecords, List<ZipEntry> entries, ImportSourceLimits limits)
    {
        if (manifestRecords.Count > limits.MaximumItems)
        {
            throw Limit("the archive exceeds the maximum number of records");
        }

        var records = new Dictionary<Guid, ExportManifestRecordV1>();
        foreach (var record in manifestRecords)
        {
            if (!records.TryAdd(record.FormRecordId, record))
            {
                throw Invalid("the manifest lists a record twice");
            }
        }

        var recordEntries = entries.Where(e => e.Kind == EntryKind.Record).ToList();
        if (recordEntries.Count != records.Count || recordEntries.Any(e => !records.ContainsKey(e.EntityId!.Value)))
        {
            throw Invalid("the record entries and the manifest's records differ");
        }

        var parents = new Dictionary<Guid, Guid>();
        foreach (var record in manifestRecords)
        {
            foreach (var child in record.ChildFormRecordIds)
            {
                if (child == record.FormRecordId)
                {
                    throw Invalid("a record is listed as its own child");
                }

                if (!records.ContainsKey(child))
                {
                    throw Invalid("a child link names a record the archive does not contain");
                }

                if (!parents.TryAdd(child, record.FormRecordId))
                {
                    throw Invalid("a record is listed under two parents");
                }
            }
        }

        var order = new List<(Guid, Guid?)>(records.Count);
        var visited = new HashSet<Guid>();
        foreach (var root in manifestRecords.Where(r => !parents.ContainsKey(r.FormRecordId)))
        {
            var stack = new Stack<(Guid Id, Guid? Parent, int Depth)>();
            stack.Push((root.FormRecordId, null, 1));
            while (stack.Count > 0)
            {
                var (id, parent, depth) = stack.Pop();
                if (depth > limits.MaximumTreeDepth)
                {
                    throw Limit("a record is nested deeper than the maximum tree depth");
                }

                if (!visited.Add(id))
                {
                    throw Invalid("the child links contain a cycle");
                }

                order.Add((id, parent));
                var children = records[id].ChildFormRecordIds;
                for (var i = children.Count - 1; i >= 0; i--)
                {
                    stack.Push((children[i], id, depth + 1));
                }
            }
        }

        if (order.Count != records.Count)
        {
            throw Invalid("the child links contain a cycle");
        }

        return order;
    }

    // ---------------------------------------------------------------- records

    private static ImportSourceRecord BuildRecord(
        ExportRecordEntryV1 entry,
        ExportManifestRecordV1 listed,
        Dictionary<(Guid, int), ExportManifestDocumentV1> manifestDocuments,
        Dictionary<string, ZipEntry> byName,
        Dictionary<string, ExportManifestEntryV1> listedEntries,
        HashSet<string> claimedDocuments,
        ImportSourceLimits limits,
        int index,
        int rowNumber,
        int? parentRow,
        int withheldDocumentCount)
    {
        if (entry.SchemaVersion != 1 || entry.FormRecordId != listed.FormRecordId || entry.FormDefinitionId != listed.FormDefinitionId || entry.FormVersionId != listed.FormVersionId
            || entry.ContentRevision != listed.ContentRevision || entry.CommittedOperationId != listed.CommittedOperationId || !entry.ChildFormRecordIds.SequenceEqual(listed.ChildFormRecordIds)
            || entry.Projection is not (CompleteProjection or PartialProjection))
        {
            throw Invalid("a record entry does not match its manifest record", index, rowNumber);
        }

        // BL-DOCSEC-01 DS-2a review m2/M1: the record entry's withheld count is the signed manifest's (both absent when nothing was withheld).
        if (entry.WithheldDocumentCount != withheldDocumentCount)
        {
            throw Invalid("a record entry's withheld document count does not match the manifest", index, rowNumber);
        }

        if (!entry.Values.Select(v => v.ItemId).ToHashSet().SetEquals(listed.Items.Select(i => i.ItemId)))
        {
            throw Invalid("a record entry's values do not match the manifest's items", index, rowNumber);
        }

        var values = Aggregate(entry.Values.Where(v => v.FormRecordGroupId is null), index, rowNumber);
        var groups = entry.Values.Where(v => v.FormRecordGroupId is not null).GroupBy(v => v.FormRecordGroupId!.Value)
            .Select(g => new ImportSourceGroupEntry(null, g.Key.ToString("D"), Aggregate(g, index, rowNumber))).ToList();
        if (values.Count + groups.Sum(g => g.Values.Count) > limits.MaximumFieldsPerRow)
        {
            throw Limit("a record exceeds the maximum number of values", rowNumber);
        }

        // Documents: each version listed by the manifest for this record, in increasing version order per attachment.
        var documents = new List<ImportSourceDocumentVersion>();
        var lastVersion = new Dictionary<Guid, int>();
        foreach (var document in entry.Documents)
        {
            var expectedName = DocumentsPrefix + document.FileAttachmentId.ToString("D") + "/" + document.VersionNumber.ToString(CultureInfo.InvariantCulture) + "/";
            if (!document.EntryName.StartsWith(expectedName, StringComparison.Ordinal) || !byName.TryGetValue(document.EntryName, out var zip) || zip.Kind != EntryKind.Document
                || !manifestDocuments.TryGetValue((document.FileAttachmentId, document.VersionNumber), out var manifestDocument) || manifestDocument.FormRecordId != entry.FormRecordId
                || manifestDocument.ByteLength != document.ByteLength || manifestDocument.Sha256 != document.Sha256
                || listedEntries[zip.Name].Sha256 != document.Sha256 || zip.Size != document.ByteLength || !claimedDocuments.Add(zip.Name))
            {
                throw Invalid("a record's document does not match the manifest", index, rowNumber);
            }

            if (lastVersion.TryGetValue(document.FileAttachmentId, out var previous) && document.VersionNumber <= previous)
            {
                throw Invalid("a document's versions are not in increasing order", index, rowNumber);
            }

            lastVersion[document.FileAttachmentId] = document.VersionNumber;
            if (lastVersion.Count > limits.MaximumDocumentsPerRecord)
            {
                throw Limit("a record exceeds the maximum number of documents", rowNumber);
            }

            if (document.ByteLength < 1)
            {
                throw Invalid("a document version is empty", zip.Index, rowNumber);
            }

            if (document.ByteLength > limits.MaximumDocumentBytes)
            {
                throw Limit("a document version exceeds the maximum document size", rowNumber);
            }

            documents.Add(new ImportSourceDocumentVersion(document.FileAttachmentId, document.VersionNumber, document.FieldDefinitionId, zip.Index, document.Sha256, document.ByteLength, zip.DataOffset,
                document.EntryName[expectedName.Length..], document.ContentType));
        }

        var manifestReferences = listed.Documents.Select(d => (d.FileAttachmentId, d.VersionNumber)).ToHashSet();
        if (manifestReferences.Count != listed.Documents.Count || !manifestReferences.SetEquals(entry.Documents.Select(d => (d.FileAttachmentId, d.VersionNumber))) || entry.Documents.Count != manifestReferences.Count)
        {
            throw Invalid("a record's documents do not match the manifest record", index, rowNumber);
        }

        return new ImportSourceRecord(rowNumber, entry.FormRecordId.ToString("D"), entry.FormDefinitionId, parentRow, null, values, groups, documents, [], entry.Projection != CompleteProjection,
            withheldDocumentCount);
    }

    /// <summary>One value per field in first-appearance order: option rows aggregate into a list of option ids; a scalar appears once.</summary>
    private static List<ImportSourceValue> Aggregate(IEnumerable<ExportRecordValueV1> rows, int index, int rowNumber)
    {
        var order = new List<Guid>();
        var options = new Dictionary<Guid, List<string>>();
        var scalars = new Dictionary<Guid, ImportSourceValue>();
        foreach (var row in rows)
        {
            var key = row.FieldDefinitionId.ToString("D");
            if (row.FieldOptionId is { } option)
            {
                if (scalars.ContainsKey(row.FieldDefinitionId))
                {
                    throw Invalid("a field carries both an option and a scalar value", index, rowNumber);
                }

                if (!options.TryGetValue(row.FieldDefinitionId, out var list))
                {
                    options[row.FieldDefinitionId] = list = [];
                    order.Add(row.FieldDefinitionId);
                }

                var id = option.ToString("D");
                if (list.Contains(id, StringComparer.Ordinal))
                {
                    throw Invalid("an option is selected twice", index, rowNumber);
                }

                list.Add(id);
                continue;
            }

            if (options.ContainsKey(row.FieldDefinitionId) || scalars.ContainsKey(row.FieldDefinitionId))
            {
                throw Invalid("a field carries more than one value in one occurrence", index, rowNumber);
            }

            scalars[row.FieldDefinitionId] = row.Value.ValueKind switch
            {
                JsonValueKind.String => new ImportSourceValue(key, ImportSourceValueKind.Text, row.Value.GetString()),
                JsonValueKind.Number => new ImportSourceValue(key, ImportSourceValueKind.Text, row.Value.GetRawText()),
                JsonValueKind.True => new ImportSourceValue(key, ImportSourceValueKind.Text, "true"),
                JsonValueKind.False => new ImportSourceValue(key, ImportSourceValueKind.Text, "false"),
                JsonValueKind.Null => new ImportSourceValue(key, ImportSourceValueKind.Null, null),
                _ => throw Invalid("a value is neither a scalar nor null", index, rowNumber),
            };
            order.Add(row.FieldDefinitionId);
        }

        return order.Select(f => options.TryGetValue(f, out var list)
            ? new ImportSourceValue(f.ToString("D"), ImportSourceValueKind.List, null, list)
            : scalars[f]).ToList();
    }

    private static ImportSourceException Invalid(string detail, int? entryIndex = null, int? rowNumber = null) =>
        new(ImportSourceErrorCodes.ArchiveInvalid, detail, rowNumber, null, entryIndex);

    private static ImportSourceException Limit(string detail, int? rowNumber = null, int? entryIndex = null) => new(ImportSourceErrorCodes.LimitExceeded, detail, rowNumber, null, entryIndex);

    private static ImportSourceException ArchiveSignatureRefused(int entryIndex) =>
        new(ImportSourceErrorCodes.ArchiveSignatureInvalid, "the archive signature does not verify against the pinned export keys", entryIndex: entryIndex);
}
