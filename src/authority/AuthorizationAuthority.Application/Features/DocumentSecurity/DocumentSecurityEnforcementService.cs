using System.Security.Cryptography;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;

namespace AuthorizationAuthority.Application.Features.DocumentSecurity;

/// <summary>
/// BL-DOCSEC-01 DS-1 (§4.3): the operator-plane activation of Phase 2 for one organization. Under the organization lock (so no content
/// commit interleaves) it records the cut-over content-integrity revision and writes the once-only legacy set: every attachment id present
/// in ANY of the organization's accepted manifests (current or historic, so a document deleted or replaced before the cut-over keeps its
/// Secured meaning for its historic versions) that has no registration. The activation is journalled on the audit stream with the complete
/// legacy list and its SHA-256 digest. It is refused (counts only) while current attachments lack accepted version evidence (pre-C10
/// heads), because after the cut-over those could never be replaced or restored in place. A second call answers the recorded activation
/// and writes nothing. There is no deactivation; the database refuses any later growth of the legacy set.
/// </summary>
public sealed class DocumentSecurityEnforcementService(IAuthorityStore store, TimeProvider clock)
{
    public const string ActivatedEvent = "DocumentSecurityEnforcementActivated";

    /// <summary>Pairs read per keyset page while the legacy set is built (bounded reads, deterministic order).</summary>
    public const int LegacyPageSize = 1000;

    public async Task<DocumentSecurityEnforcementActivation> ActivateAsync(Guid organizationId, ActivateDocumentSecurityEnforcementRequest request, string operatorName, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ChangeReason) || request.ChangeReason.Length > 500)
        {
            throw AuthorityException.Invalid("change_reason must be 1..500 characters");
        }

        if (string.IsNullOrWhiteSpace(operatorName) || operatorName.Length > 200)
        {
            throw AuthorityException.Invalid("the operator name is missing");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        var row = await scope.DocumentSecurity.FindPolicyAsync(organizationId, cancellationToken).ConfigureAwait(false);
        if (DocumentSecurityGoverningEntry.EnforcementActive(row))
        {
            var recorded = await scope.DocumentSecurity.GetOrganizationLegacyAttachmentsAsync(organizationId, cancellationToken).ConfigureAwait(false);
            return new DocumentSecurityEnforcementActivation(organizationId, row!.EnforcementPhaseName, row.EnforcementCutOverContentRevision!.Value, recorded.Count,
                Convert.ToHexStringLower(LegacySetDigest(recorded.Select(l => (l.FormRecordId, l.FileAttachmentId)))), row.EnforcementActivatedOn!.Value, AlreadyActive: true);
        }

        // Readiness (counts only): a current attachment without accepted version evidence could take no replacement or in-place restore
        // intent after the cut-over. An accepted change of its record (carrying its documents) records the evidence.
        var (unversionedAttachments, unversionedRecords) = await scope.DocumentSecurity.CountCurrentAttachmentsWithoutVersionEvidenceAsync(organizationId, cancellationToken).ConfigureAwait(false);
        if (unversionedAttachments > 0)
        {
            throw new AuthorityException(DocumentSecurityErrorCodes.EnforcementNotReady, 409, false,
                $"{unversionedAttachments} current attachment(s) on {unversionedRecords} record(s) were accepted without attachment version evidence; accept a change of each such record before activating enforcement");
        }

        var now = clock.GetUtcNow();
        var registered = (await scope.DocumentSecurity.GetOrganizationRegistrationsAsync(organizationId, cancellationToken).ConfigureAwait(false)).Select(r => r.FileAttachmentId).ToHashSet();
        var legacy = new List<(Guid FormRecordId, Guid FileAttachmentId)>();
        (Guid FileAttachmentId, Guid FormRecordId)? after = null;
        Guid? previousAttachment = null;
        while (true)
        {
            var page = await scope.DocumentSecurity.GetAcceptedAttachmentLeavesPageAsync(organizationId, after, LegacyPageSize, cancellationToken).ConfigureAwait(false);
            foreach (var pair in page)
            {
                // Pairs arrive ordered by attachment then record: the first record of an attachment is kept (an attachment id belongs to one record).
                if (pair.FileAttachmentId != previousAttachment && !registered.Contains(pair.FileAttachmentId))
                {
                    legacy.Add(pair);
                }

                previousAttachment = pair.FileAttachmentId;
            }

            if (page.Count < LegacyPageSize)
            {
                break;
            }

            after = (page[^1].FileAttachmentId, page[^1].FormRecordId);
        }

        legacy = [.. legacy.OrderBy(a => a.FileAttachmentId)];
        var cutOver = state.ContentIntegrityRevision;

        // The legacy set is written (and flushed) BEFORE the policy row becomes Enforced: the database refuses any legacy row for an
        // organization whose policy is already Enforced (guard_document_security_legacy_attachment_insert), so the set can never grow
        // after its activation, even through a hostile or defective later insert.
        scope.DocumentSecurity.AddLegacyAttachments(legacy.Select(a => new DocumentSecurityLegacyAttachment
        {
            DocumentSecurityLegacyAttachmentId = Guid.CreateVersion7(),
            OrganizationId = organizationId,
            FormRecordId = a.FormRecordId,
            FileAttachmentId = a.FileAttachmentId,
            CutOverContentRevision = cutOver,
            LegacyRecordedOn = now,
        }));
        await scope.FlushAsync(cancellationToken).ConfigureAwait(false);

        var isNew = row is null;
        row ??= new OrganizationDocumentSecurityPolicy
        {
            OrganizationDocumentSecurityPolicyId = Guid.CreateVersion7(),
            OrganizationId = organizationId,
            PermittedDocumentSecurityLevels = DocumentSecurityRules.Serialize(DocumentSecurityOrganizationPolicy.Default.PermittedLevels),
            MinimumDocumentSecurityLevel = DocumentSecurityOrganizationPolicy.Default.MinimumLevel,
            DocumentSecurityPolicyRevision = 0,
            PolicyUpdatedOn = now,
        };
        row.EnforcementPhaseName = DocumentSecurityEnforcementPhaseNames.Enforced;
        row.EnforcementCutOverContentRevision = cutOver;
        row.EnforcementActivatedOn = now;
        row.EnforcementActivatedByOperatorName = operatorName;
        if (isNew)
        {
            scope.DocumentSecurity.AddPolicy(row);
        }

        var digest = LegacySetDigest(legacy);
        // Complete body (§5.8): the cut-over, the full legacy list and its digest, so the set can be rebuilt and checked.
        AuditJournal.Append(scope, state, ActivatedEvent, new
        {
            organization_id = organizationId,
            enforcement_phase_name = row.EnforcementPhaseName,
            cut_over_content_integrity_revision = cutOver,
            legacy_attachment_count = legacy.Count,
            legacy_attachment_set_digest_hex = Convert.ToHexStringLower(digest),
            legacy_attachments = legacy.Select(a => new { form_record_id = a.FormRecordId, file_attachment_id = a.FileAttachmentId }).ToList(),
            operator_name = operatorName,
            change_reason = request.ChangeReason,
            activated_on = now,
            correlation_id = correlationId,
        }, clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new DocumentSecurityEnforcementActivation(organizationId, row.EnforcementPhaseName, cutOver, legacy.Count, Convert.ToHexStringLower(digest), now, AlreadyActive: false);
    }

    /// <summary>SHA-256 of the canonical JSON list of (record, attachment) pairs, ordered by attachment id.</summary>
    public static byte[] LegacySetDigest(IEnumerable<(Guid FormRecordId, Guid FileAttachmentId)> legacy) =>
        SHA256.HashData(CanonicalJson.SerializeBytes(legacy.OrderBy(a => a.FileAttachmentId).Select(a => new { form_record_id = a.FormRecordId, file_attachment_id = a.FileAttachmentId }).ToList()));
}
