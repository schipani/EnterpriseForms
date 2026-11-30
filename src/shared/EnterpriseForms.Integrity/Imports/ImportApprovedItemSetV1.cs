using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace EnterpriseForms.Integrity.Imports;

/// <summary>One document version line of an approved item (§3.8 "Bound entries").</summary>
public readonly record struct ImportApprovedDocumentLineV1(int AttachmentOrdinal, int DocumentVersionNumber, Guid FileFieldDefinitionId, string ManifestSha256, long DocumentSizeBytes);

/// <summary>One approved item line (§3.4): the tuple the Authority binds and the dry-run digest covers through the item-set digest.</summary>
public sealed record ImportApprovedItemLineV1(
    int ItemOrdinal,
    int RowNumber,
    string ItemPath,
    string? ParentItemPath,
    Guid FormDefinitionId,
    Guid FormVersionId,
    Guid FormRecordId,
    Guid? FormRelationshipDefinitionId,
    string ItemCandidateDigest,
    IReadOnlyList<ImportApprovedDocumentLineV1> Documents);

/// <summary>
/// Phase C13 WP1 (WP-0 §3.4, §3.5 "the approved item set digest, from the sorted item tuples"): the canonical digest of an approved item
/// set, computed identically by the Authority (bound at ApproveImport and returned by CheckImport) and by the business (inside its
/// dry-run digest). Format (UTF-8, lines joined by LF, SHA-256, lower-case hex):
/// <list type="bullet">
/// <item>line 1: <c>DynamicForms/ImportApprovedItems/v1</c>;</item>
/// <item>one line per item in ordinal order (ordinals contiguous from 0):
/// <c>ordinal:row:itemPath:parentPath|-:formId:formVersionId:recordId:relationshipId|-:candidateDigest:documents</c>, where
/// <c>documents</c> is <c>attachmentOrdinal.version.fileFieldId.sha256.size</c> entries joined by <c>,</c> in (attachment, version)
/// order, or <c>-</c>.</item>
/// </list>
/// Item paths match <see cref="ItemPathPattern"/>, so no separator can occur inside a field; ids are lower-case <c>D</c> format.
/// </summary>
public static partial class ImportApprovedItemSetV1
{
    public const string Domain = "DynamicForms/ImportApprovedItems/v1";

    /// <summary>Structural item paths only (never source values): a letter or digit, then letters, digits and <c>. _ ~ / -</c>, at most 256.</summary>
    public const string ItemPathPattern = "^[A-Za-z0-9][A-Za-z0-9._~/-]{0,255}$";

    [GeneratedRegex(ItemPathPattern, RegexOptions.CultureInvariant)]
    private static partial Regex ItemPath();

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex DigestHex();

    public static bool IsItemPath(string? value) => value is not null && ItemPath().IsMatch(value);

    public static bool IsDigestHex(string? value) => value is not null && DigestHex().IsMatch(value);

    /// <summary>SHA-256 (lower-case hex) over the item lines; throws <see cref="IntegrityFormatException"/> on a malformed set.</summary>
    public static string Digest(IEnumerable<ImportApprovedItemLineV1> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        var ordered = items.OrderBy(i => i.ItemOrdinal).ToList();
        var builder = new StringBuilder(Domain);
        for (var i = 0; i < ordered.Count; i++)
        {
            var item = ordered[i];
            if (item.ItemOrdinal != i || item.RowNumber < 1 || !IsItemPath(item.ItemPath) || (item.ParentItemPath is not null && !IsItemPath(item.ParentItemPath))
                || item.FormDefinitionId == Guid.Empty || item.FormVersionId == Guid.Empty || item.FormRecordId == Guid.Empty || item.FormRelationshipDefinitionId == Guid.Empty
                || !IsDigestHex(item.ItemCandidateDigest) || item.Documents is null)
            {
                throw Invalid("an approved item line is malformed (ordinals contiguous from 0, row numbers from 1, structural paths, ids, lower-case SHA-256 digests)");
            }

            var documents = item.Documents.Count == 0
                ? "-"
                : string.Join(',', item.Documents.OrderBy(d => d.AttachmentOrdinal).ThenBy(d => d.DocumentVersionNumber).Select(d =>
                    IsDigestHex(d.ManifestSha256) && d.AttachmentOrdinal >= 0 && d.DocumentVersionNumber >= 1 && d.DocumentSizeBytes >= 1 && d.FileFieldDefinitionId != Guid.Empty
                        ? string.Create(CultureInfo.InvariantCulture, $"{d.AttachmentOrdinal}.{d.DocumentVersionNumber}.{d.FileFieldDefinitionId:D}.{d.ManifestSha256}.{d.DocumentSizeBytes}")
                        : throw Invalid("a document line is malformed")));
            builder.Append('\n').Append(string.Create(CultureInfo.InvariantCulture,
                $"{item.ItemOrdinal}:{item.RowNumber}:{item.ItemPath}:{item.ParentItemPath ?? "-"}:{item.FormDefinitionId:D}:{item.FormVersionId:D}:{item.FormRecordId:D}:{(item.FormRelationshipDefinitionId is { } relationship ? relationship.ToString("D") : "-")}:{item.ItemCandidateDigest}:{documents}"));
        }

        if (ordered.Count == 0)
        {
            throw Invalid("an approved item set has at least one item");
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())));
    }

    private static IntegrityFormatException Invalid(string detail) => new(IntegrityFormatErrorCode.TypeMismatch, "import approved item set: " + detail);
}
