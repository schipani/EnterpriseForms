using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Retention;
using AuthorizationAuthority.Domain.Features.PlatformOperators;

namespace AuthorizationAuthority.Application.Features.OrganizationOffboarding;

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-255): the evidence an AuthorizeDisposition generation binds, and its revalidation at disposition execution. The
/// evidence is canonical JSON over the organization, the case, the bound export (job, authorization, verified manifest SHA-256), the
/// exclusion inventory digest and whether it destroys content without transfer, the legal-hold snapshot, the revocation (security command and
/// authorization revision) and the generation; its SHA-256 is signed in both approvers' statements and stored on the case and on each
/// approval. Before every case-backed disposition, at the disposition report and when the business worker asks for pending cases, the
/// Authority revalidates the bound evidence against its own current state (<see cref="MismatchAsync"/>: the stored inventory against its
/// digest, the export's re-fetched publication evidence against the digests it recorded, the recomputed evidence digest, the hold snapshot
/// and the bound approvals; the inventory itself is not recomputed from the registry); any difference fails closed.
/// </summary>
public static class OffboardingDispositionEvidence
{
    public const string Format = "DynamicForms/OffboardingDispositionEvidence/v1";

    /// <summary>Evidence states shown to operators.</summary>
    public const string NotBound = "NotBound";
    public const string Current = "Current";
    public const string Invalidated = "Invalidated";
    public const string RequiresReauthorization = "RequiresReauthorization";

    public static string Json(OrganizationOffboardingCase c, byte[] exclusionInventorySha256, bool destructionAcknowledgementRequired, int generation)
    {
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(exclusionInventorySha256);
        return CanonicalJson.Serialize(new
        {
            evidence_format = Format,
            organization_id = c.OrganizationId,
            organization_offboarding_case_id = c.OrganizationOffboardingCaseId,
            export_job_id = c.ExportJobId,
            export_authorization_id = c.ExportAuthorizationId,
            export_manifest_sha256 = c.ExportManifestSha256 is null ? null : Convert.ToHexStringLower(c.ExportManifestSha256),
            exclusion_inventory_sha256 = Convert.ToHexStringLower(exclusionInventorySha256),
            destruction_acknowledgement_required = destructionAcknowledgementRequired,
            legal_hold_snapshot_digest_hex = c.LegalHoldSnapshotDigestHex,
            legal_hold_snapshot_count = c.LegalHoldSnapshotCount,
            revocation_security_command_id = c.RevocationSecurityCommandId,
            revocation_authorization_revision = c.RevocationAuthorizationRevision,
            disposition_evidence_generation = generation,
        });
    }

    public static byte[] Digest(OrganizationOffboardingCase c, byte[] exclusionInventorySha256, bool destructionAcknowledgementRequired, int generation) =>
        CanonicalJson.Digest(Json(c, exclusionInventorySha256, destructionAcknowledgementRequired, generation));

    /// <summary>The evidence state of a case (for operators): not bound, current, invalidated, or a pre-C-255 authorization that must be repeated.</summary>
    public static string StateOf(OrganizationOffboardingCase c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return OffboardingStages.DispositionAuthorized(c) ? Current
            : c.DispositionAuthorizedOn is not null && c.DispositionEvidenceGeneration == 0 ? RequiresReauthorization
            : c.DispositionEvidenceGeneration > 0 ? Invalidated
            : NotBound;
    }

    /// <summary>
    /// The case's stored binding inventory, verified against its own digest and against the bound export's current Authority publication
    /// evidence. Throws <c>OFFBOARDING_EXCLUSION_INVENTORY_CHANGED</c> on any difference (<c>OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED</c>
    /// when the difference is that the Authority no longer verifies the retained versions it verified at binding), <c>OFFBOARDING_EXPORT_NOT_VERIFIED</c> when the bound
    /// export was revoked or is no longer published, and <c>OFFBOARDING_EXCLUSION_EVIDENCE_UNAVAILABLE</c> when evidence is missing or the
    /// stored inventory lacks members (round-2 re-review m1).
    /// </summary>
    public static async Task<OffboardingInventorySummary> RequireBoundInventoryCurrentAsync(IAuthorityScope scope, OrganizationOffboardingCase c, IOffboardingExportEvidence exportEvidence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(c);
        ArgumentNullException.ThrowIfNull(exportEvidence);
        if (c.ExclusionInventoryJson is not { } json || c.ExclusionInventorySha256 is not { Length: 32 } sha || c.ExportJobId is not { } jobId || c.ExportManifestSha256 is not { Length: 32 } manifest)
        {
            throw AuthorityOffboardingExportEvidence.Unavailable("the case has no bound exclusion inventory");
        }

        if (!CanonicalJson.Digest(json).AsSpan().SequenceEqual(sha))
        {
            throw Changed("the stored exclusion inventory does not match its digest");
        }

        OffboardingInventorySummary summary;
        try
        {
            summary = OffboardingExclusionInventory.Summarize(json);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw AuthorityOffboardingExportEvidence.Unavailable("the stored exclusion inventory is not readable");
        }

        // Round-2 re-review m1: a stored inventory missing members never authorizes or executes anything (fail closed, never read as zero).
        OffboardingExclusionInventory.RequireComplete(summary);
        if (summary.InventoryKind != OffboardingExclusionInventory.BindingKind || summary.DestructionAcknowledgementRequired != c.DestructionAcknowledgementRequired)
        {
            throw Changed("the stored exclusion inventory is not the case's binding inventory");
        }

        var evidence = await exportEvidence.GetAsync(scope, c.OrganizationId, jobId, cancellationToken).ConfigureAwait(false);
        if (evidence.ExportAuthorizationId != c.ExportAuthorizationId || evidence.ExportManifestSha256 != Convert.ToHexStringLower(manifest))
        {
            throw Changed("the bound export's publication evidence differs from the evidence the exclusion inventory was derived from");
        }

        if (evidence.RetainedVersions is null && summary.RetainedVersionEvidence == OffboardingExclusionInventory.RetainedVersionsAuthorityVerified)
        {
            // Re-review (execution mismatch code): the inventory was bound on verified retained versions the Authority no longer verifies;
            // named as such rather than as a generic inventory change.
            RequireRetainedVersionsVerified(summary with { RetainedVersionEvidence = OffboardingExclusionInventory.RetainedVersionsNotVerified });
        }

        if (!string.Equals(evidence.Sha256Hex(), summary.ExportEvidenceSha256, StringComparison.Ordinal))
        {
            throw Changed("the bound export's publication evidence differs from the evidence the exclusion inventory was derived from");
        }

        return summary;
    }

    /// <summary>
    /// Null when a case-backed disposition may run now; otherwise the reason it must not (a stable code of
    /// <see cref="OffboardingEvidenceInvalidationCodes"/>; <c>OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED</c> when the bound inventory's
    /// retained-version evidence is not Authority-verified, recorded in the invalidation column as the mismatch code): no evidence (an authorization from before C-255), invalidated evidence, a changed
    /// inventory, export, revocation or hold snapshot, or fewer than two distinct operators' consumed approvals bound to this evidence (with
    /// an acknowledgement of this inventory digest from each when content is destroyed without transfer).
    /// </summary>
    public static async Task<string?> MismatchAsync(IAuthorityScope scope, OrganizationOffboardingCase c, IOffboardingExportEvidence exportEvidence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(c);
        if (c.DispositionEvidenceSha256 is null || c.DispositionEvidenceGeneration == 0)
        {
            return OffboardingEvidenceInvalidationCodes.LegacyAuthorization;
        }

        if (!OffboardingStages.DispositionAuthorized(c) || c.DestructionAcknowledgementRequired is not { } required || c.ExclusionInventorySha256 is not { } inventorySha)
        {
            return OffboardingEvidenceInvalidationCodes.EvidenceMismatch;
        }

        try
        {
            // Review B1: an inventory whose retained-version evidence the Authority did not verify never authorizes a destruction.
            RequireRetainedVersionsVerified(await RequireBoundInventoryCurrentAsync(scope, c, exportEvidence, cancellationToken).ConfigureAwait(false));
        }
        catch (AuthorityException e)
        {
            // Re-review: the unverified retained-version evidence keeps its own reason (the case's failure code, journal and alert name it).
            return e.ErrorCode == AuthorityErrorCodes.OffboardingRetainedVersionEvidenceUnverified
                ? OffboardingEvidenceInvalidationCodes.RetainedVersionEvidenceUnverified
                : OffboardingEvidenceInvalidationCodes.EvidenceMismatch;
        }

        if (!Digest(c, inventorySha, required, c.DispositionEvidenceGeneration).AsSpan().SequenceEqual(c.DispositionEvidenceSha256))
        {
            return OffboardingEvidenceInvalidationCodes.EvidenceMismatch;
        }

        var holds = await scope.Retention.GetLegalHoldsAsync(c.OrganizationId, activeOnly: true, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(RetentionPurgeService.LegalHoldSnapshotDigest(holds), c.LegalHoldSnapshotDigestHex, StringComparison.Ordinal))
        {
            return OffboardingEvidenceInvalidationCodes.EvidenceMismatch;
        }

        var bound = await BoundApprovalsAsync(scope, c, cancellationToken).ConfigureAwait(false);
        if (bound.Select(a => a.PlatformOperatorId).Distinct().Count() < 2
            || (required && bound.Any(a => !a.DestructionAcknowledged || a.AcknowledgedExclusionInventorySha256 is null || !a.AcknowledgedExclusionInventorySha256.AsSpan().SequenceEqual(inventorySha))))
        {
            return OffboardingEvidenceInvalidationCodes.EvidenceMismatch;
        }

        return null;
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a (C-255, review B1): refuses an inventory whose retained-version evidence is not Authority-verified
    /// (<c>OFFBOARDING_RETAINED_VERSION_EVIDENCE_UNVERIFIED</c>): its fidelity is Unverified, and destroying what it may have left out is never
    /// authorized or executed.
    /// </summary>
    public static void RequireRetainedVersionsVerified(OffboardingInventorySummary inventory)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        if (inventory.RetainedVersionEvidence != OffboardingExclusionInventory.RetainedVersionsAuthorityVerified)
        {
            throw new AuthorityException(AuthorityErrorCodes.OffboardingRetainedVersionEvidenceUnverified, 409, false,
                "the Authority has not verified the retained document versions of the bound export; nothing it may have left out can be destroyed");
        }
    }

    /// <summary>The consumed AuthorizeDisposition approvals of the current schema bound to the case's current disposition evidence.</summary>
    public static async Task<List<OrganizationOffboardingApproval>> BoundApprovalsAsync(IAuthorityScope scope, OrganizationOffboardingCase c, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(c);
        if (c.DispositionEvidenceSha256 is not { } evidence)
        {
            return [];
        }

        return [.. (await scope.OrganizationOffboarding.GetApprovalsAsync(c.OrganizationOffboardingCaseId, cancellationToken).ConfigureAwait(false))
            .Where(a => a.OffboardingStageName == OffboardingStages.AuthorizeDisposition && a.ApprovalStateName == OnboardingApprovalStates.Consumed
                        && a.ApprovalStatementSchemaVersion == OffboardingStatementSchemas.Current && a.BoundDispositionEvidenceSha256 is not null
                        && a.BoundDispositionEvidenceSha256.AsSpan().SequenceEqual(evidence))
            .OrderBy(a => a.ApprovalRecordedOn)];
    }

    internal static AuthorityException Changed(string detail) => new(AuthorityErrorCodes.OffboardingExclusionInventoryChanged, 409, false, detail);
}
