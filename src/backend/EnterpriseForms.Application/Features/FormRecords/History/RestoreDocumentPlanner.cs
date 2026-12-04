using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.FormDefinitions;

namespace EnterpriseForms.Application.Features.FormRecords.History;

/// <summary>
/// Phase C16 FR-C6-05: which documents of a verified earlier version can be restored, and how (CLAUDE.md §4A: a restore re-links a prior
/// attachment version; it never rolls back other data and never deletes a document).
/// <list type="bullet">
/// <item><b>Replaced:</b> the document exists now in another version. The version's bytes become the NEXT version of the same document
/// (version numbers only grow; earlier versions are untouched). The Authority accepts exactly the next version of a current attachment.</item>
/// <item><b>Readded:</b> the document was removed since. It is restored as a NEW document (fresh identity, version 1, identity rule I-R),
/// so no share edge of the removed document can ever cover it.</item>
/// <item><b>Unchanged:</b> the same version is current; nothing to do. Documents that exist only now are never removed by a restore.</item>
/// </list>
/// A document is restorable only when its version scanned clean (CLAUDE.md §4A: only Ready/clean content is ever used), its field is still a
/// document collection of the edit layout, and the field's current upload policy accepts its type and size (and, for a re-added document,
/// the number of documents). Share scope is the Authority's: a restore is an owner write (complete Edit read), and a new version or new
/// document is not covered by any existing share binding unless the Authority's own rules say so. Nothing here reads bytes or writes.
/// </summary>
public static class RestoreDocumentPlanner
{
    public static class Changes
    {
        public const string Unchanged = "Unchanged";
        public const string Replaced = "Replaced";
        public const string Readded = "Readded";
    }

    public static class BlockedCodes
    {
        public const string NotScannedClean = "DOCUMENT_NOT_SCANNED_CLEAN";
        public const string FieldNotInForm = "DOCUMENT_FIELD_NOT_IN_FORM";
        public const string FileTooLarge = "FILE_TOO_LARGE";
        public const string ContentTypeNotAllowed = "CONTENT_TYPE_NOT_ALLOWED";
        public const string FileCountExceeded = "FILE_COUNT_EXCEEDED";

        /// <summary>C16-AIR-14: the Authority recorded the disposal of this version's content by retention.</summary>
        public const string DisposedByRetention = "DOCUMENT_DISPOSED_BY_RETENTION";
    }

    /// <summary>One selected, restorable document: the verified source version and the identity and version number it is restored as.</summary>
    public sealed record DocumentRestore(FileAttachmentVersion Source, Guid TargetFileAttachmentId, int TargetVersionNumber, bool Readded);

    /// <summary><c>BlockedSelections</c>: selected documents that cannot be restored (the restore is refused while any is selected).</summary>
    public sealed record DocumentPlan(IReadOnlyList<RestoreDocumentChangeResponse> Documents, IReadOnlyList<DocumentRestore> Restores, IReadOnlyList<RestoreDocumentChangeResponse> BlockedSelections)
    {
        /// <summary>Refuses the restore while a selected document cannot be restored (422 RESTORE_DOCUMENT_NOT_RESTORABLE, the documents' ids as keys).</summary>
        public void RequireRestorable()
        {
            if (BlockedSelections.Count > 0)
            {
                throw new BusinessException("RESTORE_DOCUMENT_NOT_RESTORABLE", 422, "a selected document of this version cannot be restored (" + BlockedSelections[0].BlockedCode + ")")
                {
                    FieldKeys = BlockedSelections.Select(d => d.FileAttachmentId.ToString("D")).ToList(), // the preview lists each document's blocked code
                };
            }
        }
    }

    /// <param name="current">The attachment rows of the verified current head.</param>
    /// <param name="source">The attachment rows of the verified earlier version.</param>
    /// <param name="selectedDocumentIds">Documents to restore (ids of the version's documents); null = none (C6 behaviour).</param>
    /// <param name="newIdentity">Identity of a re-added document (a fresh UUID v7 in production).</param>
    public static DocumentPlan Plan(IReadOnlyList<FileAttachmentVersion> current, IReadOnlyList<FileAttachmentVersion> source, FormLayout layout, IReadOnlyList<FieldDefinition> fields,
        IReadOnlyCollection<Guid>? selectedDocumentIds, Func<Guid>? newIdentity = null, IReadOnlyCollection<(Guid FileAttachmentId, int VersionNumber)>? retentionDisposedVersions = null)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(fields);
        newIdentity ??= Guid.CreateVersion7;
        var selected = selectedDocumentIds?.ToHashSet() ?? [];
        var unknown = selected.Where(id => source.All(s => s.FileAttachmentId != id)).ToList();
        if (unknown.Count > 0)
        {
            throw new BusinessException("RESTORE_SELECTION_INVALID", 422, "the selection names documents that are not part of this version") { FieldKeys = unknown.Select(id => id.ToString("D")).ToList() };
        }

        var fieldKeys = fields.ToDictionary(f => f.FieldDefinitionId, f => f.FieldKey);
        var currentById = current.ToDictionary(a => a.FileAttachmentId);
        var countByField = current.GroupBy(a => a.FieldDefinitionId).ToDictionary(g => g.Key, g => g.Count());
        var documents = new List<RestoreDocumentChangeResponse>();
        var restores = new List<DocumentRestore>();
        var blockedSelections = new List<RestoreDocumentChangeResponse>();
        foreach (var version in source.OrderBy(a => a.FieldDefinitionId).ThenBy(a => a.UploadedOn).ThenBy(a => a.FileAttachmentId))
        {
            var now = currentById.GetValueOrDefault(version.FileAttachmentId);
            var change = now is null ? Changes.Readded : now.VersionNumber == version.VersionNumber ? Changes.Unchanged : Changes.Replaced;
            string? blocked = null;
            if (change != Changes.Unchanged)
            {
                var policy = layout.Elements.FirstOrDefault(e => e.Kind == LayoutElementKinds.DocumentCollection && e.FieldDefinitionId == version.FieldDefinitionId)?.Upload;
                blocked = retentionDisposedVersions is not null && retentionDisposedVersions.Contains((version.FileAttachmentId, version.VersionNumber)) ? BlockedCodes.DisposedByRetention
                    : !string.Equals(version.ScanVerdict, ScanVerdicts.Clean, StringComparison.Ordinal) ? BlockedCodes.NotScannedClean
                    : policy is null ? BlockedCodes.FieldNotInForm
                    : version.PlaintextSizeBytes > policy.MaxFileSizeBytes ? BlockedCodes.FileTooLarge
                    : !policy.AllowedContentTypes.Contains(version.DetectedContentType.ToLowerInvariant(), StringComparer.Ordinal) ? BlockedCodes.ContentTypeNotAllowed
                    : change == Changes.Readded && countByField.GetValueOrDefault(version.FieldDefinitionId) >= policy.MaxFiles && selected.Contains(version.FileAttachmentId) ? BlockedCodes.FileCountExceeded
                    : null;
            }

            var row = new RestoreDocumentChangeResponse(version.FileAttachmentId, fieldKeys.GetValueOrDefault(version.FieldDefinitionId, version.FieldDefinitionId.ToString("D")), version.OriginalFileName,
                now?.VersionNumber, version.VersionNumber, change, change != Changes.Unchanged && blocked is null, blocked);
            documents.Add(row);
            if (!selected.Contains(version.FileAttachmentId) || change == Changes.Unchanged)
            {
                continue;
            }

            if (blocked is not null)
            {
                blockedSelections.Add(row);
                continue;
            }

            if (change == Changes.Readded)
            {
                countByField[version.FieldDefinitionId] = countByField.GetValueOrDefault(version.FieldDefinitionId) + 1;
                restores.Add(new DocumentRestore(version, newIdentity(), 1, true));
            }
            else
            {
                restores.Add(new DocumentRestore(version, version.FileAttachmentId, now!.VersionNumber + 1, false));
            }
        }

        return new DocumentPlan(documents, restores, blockedSelections);
    }
}
