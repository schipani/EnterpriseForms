using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Integrity.Exports;

namespace EnterpriseForms.Application.Features.Exports.Generation;

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-254; proposal §5.5, §10.3, OD-DS-11b, OD-DS-11c): which refused export release decisions withhold a document
/// (listed in the signed manifest, never decrypted; WP-D review M2: its stored ciphertext is only checked against its verified row's size and digest) rather than fail the export. Only the Authority's
/// <c>DOCUMENT_SECURITY_WITHHELD</c> refusal of a registered Protected document, about exactly the document version being exported, is a
/// withholding; every other refusal keeps the fail-closed invalidation. The Authority re-verifies each listed item at publication, so a
/// hostile business database cannot turn a releasable document into a withheld one.
/// </summary>
public static class ExportDocumentWithholding
{
    public static bool Withholds(DocumentContentReleaseDecision release, Guid formRecordId, Guid fileAttachmentId, int versionNumber, bool retainedVersion)
    {
        ArgumentNullException.ThrowIfNull(release);
        return !release.Released
               && release.RefusalReasonCode == DocumentSecurityErrorCodes.WithheldFromExport
               && release.DocumentSecurityLevel == DocumentSecurityLevels.Protected
               && release.RegistrationRevision is >= 1
               && release.Covers(formRecordId, fileAttachmentId, versionNumber, retainedVersion);
    }

    /// <summary>The manifest entry of a withheld document version (only for a decision <see cref="Withholds"/> accepted).</summary>
    public static ExportManifestWithheldDocumentV1 Entry(DocumentContentReleaseDecision release, Guid formRecordId, Guid fileAttachmentId, int versionNumber)
    {
        ArgumentNullException.ThrowIfNull(release);
        return new ExportManifestWithheldDocumentV1(formRecordId, fileAttachmentId, versionNumber, release.DocumentSecurityLevel!, release.RegistrationRevision!.Value, ExportManifestJsonV1.WithheldReasonPinRequired);
    }
}
