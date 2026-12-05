using System.Security.Cryptography;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;

namespace AuthorizationAuthority.Application.Features.DocumentSecurity;

/// <summary>
/// BL-DOCSEC-01 DS-1 (§4.3): the operator-plane activation of Phase 2 for one organization. Under the organization lock (so no content
/// commit interleaves) it records the cut-over content-integrity revision and writes the once-only legacy set: every attachment of a
/// current accepted head that has no registration. The activation is journalled on the audit stream with the complete legacy list and
/// its SHA-256 digest. A second call answers the recorded activation and writes nothing. There is no deactivation.
/// </summary>
public sealed class DocumentSecurityEnforcementService(IAuthorityStore store, TimeProvider clock)
{
    public const string ActivatedEvent = "DocumentSecurityEnforcementActivated";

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

        var now = clock.GetUtcNow();
        var registered = (await scope.DocumentSecurity.GetOrganizationRegistrationsAsync(organizationId, cancellationToken).ConfigureAwait(false)).Select(r => r.FileAttachmentId).ToHashSet();
        var legacy = (await scope.DocumentSecurity.GetCurrentAttachmentLeavesAsync(organizationId, cancellationToken).ConfigureAwait(false))
            .Where(a => !registered.Contains(a.FileAttachmentId))
            .GroupBy(a => a.FileAttachmentId).Select(g => g.OrderBy(a => a.FormRecordId).First())
            .OrderBy(a => a.FileAttachmentId).ToList();
        var cutOver = state.ContentIntegrityRevision;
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

        scope.DocumentSecurity.AddLegacyAttachments(legacy.Select(a => new DocumentSecurityLegacyAttachment
        {
            DocumentSecurityLegacyAttachmentId = Guid.CreateVersion7(),
            OrganizationId = organizationId,
            FormRecordId = a.FormRecordId,
            FileAttachmentId = a.FileAttachmentId,
            CutOverContentRevision = cutOver,
            LegacyRecordedOn = now,
        }));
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
