using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.RecordChallenges;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Exports;

namespace AuthorizationAuthority.Application.Features.OrganizationOffboarding;

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-255): the retained-version evidence of a published export (WP-D, R1): how many retained document versions the
/// package includes and withholds, and the digest of the Authority's published document inventory. Null until WP-D's publication
/// evidence is wired in; the inventory then says <see cref="OffboardingExclusionInventory.RetainedVersionsPendingIntegration"/> and never
/// claims a count.
/// </summary>
public sealed record OffboardingRetainedVersionEvidence(int IncludedDocumentVersionCount, int WithheldDocumentVersionCount, string PublishedDocumentInventorySha256);

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-255): the Authority publication evidence of the export an offboarding case binds, as the exclusion inventory needs
/// it (identifiers, counts, levels and reasons; never content, file names or values). Every field comes from the Authority's own
/// export authorization row, never from the business database.
/// </summary>
public sealed record OffboardingExportEvidence(
    Guid ExportAuthorizationId,
    Guid ExportJobId,
    string ExportManifestSha256,
    DateTimeOffset PublishedOn,
    IReadOnlyList<Guid> ResolvedRecordIds,
    int PublishedRecordCount,
    int PublishedDocumentVersionCount,
    int ExcludedChallengedRecordCount,
    IReadOnlyList<ExportManifestWithheldDocumentV1> WithheldDocuments,
    OffboardingRetainedVersionEvidence? RetainedVersions)
{
    public const string Format = "DynamicForms/OffboardingExportEvidence/v1";

    /// <summary>The canonical evidence (fixed member order, sorted lists) whose SHA-256 the inventory binds as <c>export_evidence_sha256</c>.</summary>
    public string ToCanonicalJson() => CanonicalJson.Serialize(new
    {
        evidence_format = Format,
        export_authorization_id = ExportAuthorizationId,
        export_job_id = ExportJobId,
        export_manifest_sha256 = ExportManifestSha256,
        published_on = PublishedOn,
        resolved_record_ids = ResolvedRecordIds.Order().ToList(),
        published_record_count = PublishedRecordCount,
        published_document_version_count = PublishedDocumentVersionCount,
        excluded_challenged_record_count = ExcludedChallengedRecordCount,
        withheld_documents = OffboardingExclusionInventory.Sorted(WithheldDocuments),
        retained_versions = RetainedVersions is null ? null : new
        {
            included_document_version_count = RetainedVersions.IncludedDocumentVersionCount,
            withheld_document_version_count = RetainedVersions.WithheldDocumentVersionCount,
            published_document_inventory_sha256 = RetainedVersions.PublishedDocumentInventorySha256,
        },
    });

    public string Sha256Hex() => Convert.ToHexStringLower(CanonicalJson.Digest(ToCanonicalJson()));
}

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-255): the feature port to the Authority publication evidence of an export. The default implementation
/// (<see cref="AuthorityOffboardingExportEvidence"/>) reads the export authorization row; WP-D's
/// <c>GetPublishedExportDocumentInventoryAsync</c> supplies <see cref="OffboardingExportEvidence.RetainedVersions"/> at integration.
/// Missing or inconsistent evidence throws (<c>OFFBOARDING_EXPORT_NOT_VERIFIED</c> or <c>OFFBOARDING_EXCLUSION_EVIDENCE_UNAVAILABLE</c>); it is
/// never returned as zero.
/// </summary>
public interface IOffboardingExportEvidence
{
    Task<OffboardingExportEvidence> GetAsync(IAuthorityScope scope, Guid organizationId, Guid exportJobId, CancellationToken cancellationToken);
}

/// <summary>BL-DOCSEC-01 DS-2a: <see cref="IOffboardingExportEvidence"/> over the Authority's export authorization row.</summary>
public sealed class AuthorityOffboardingExportEvidence : IOffboardingExportEvidence
{
    public static readonly AuthorityOffboardingExportEvidence Instance = new();

    public async Task<OffboardingExportEvidence> GetAsync(IAuthorityScope scope, Guid organizationId, Guid exportJobId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var export = await scope.Exports.FindByJobAsync(organizationId, exportJobId, cancellationToken).ConfigureAwait(false);
        if (export is null || export.OrganizationId != organizationId || export.ExportIntentName != ExportIntents.FullTenantAuthorized || export.ExportScopeKindName != ExportScopeKinds.Organization
            || export.PublishedOn is not { } publishedOn || export.AuthorizationRevokedOn is not null || export.PublishedManifestSha256 is not { Length: 32 } manifest)
        {
            throw new AuthorityException(AuthorityErrorCodes.OffboardingExportNotVerified, 409, false, "the bound export is not a published, unrevoked Organization-scope full-tenant export of this organization");
        }

        if (!export.DocumentsIncluded || !export.RelatedRecordsIncluded)
        {
            throw Unavailable("the bound export does not include documents and related records, so it cannot be a preservation of the organization");
        }

        List<ExportResolvedRecord> resolved;
        List<ExportManifestWithheldDocumentV1> withheld;
        try
        {
            resolved = JsonSerializer.Deserialize<List<ExportResolvedRecord>>(export.ResolvedRecordsJson, CanonicalJson.Options) ?? throw Unavailable("the export's resolved record set is missing");
            withheld = export.PublishedWithheldDocumentsJson is { } json
                ? JsonSerializer.Deserialize<List<ExportManifestWithheldDocumentV1>>(json, CanonicalJson.Options) ?? throw Unavailable("the export's withheld document list is missing")
                : [];
        }
        catch (JsonException)
        {
            throw Unavailable("the export's publication evidence is not readable");
        }

        // Missing evidence is never zero: a count without its list (or a list that disagrees with its count) fails closed.
        if (export.PublishedWithheldDocumentCount < 0 || export.ExcludedChallengedRecordCount < 0 || export.PublishedDocumentCount < 0
            || (export.PublishedWithheldDocumentCount > 0 && export.PublishedWithheldDocumentsJson is null)
            || withheld.Count != export.PublishedWithheldDocumentCount
            || resolved.Count != export.ResolvedRecordCount || export.PublishedRecordCount != resolved.Count
            || resolved.Select(r => r.FormRecordId).Distinct().Count() != resolved.Count
            || withheld.Any(w => w is null || w.VersionNumber < 1 || w.RegistrationRevision < 1 || w.DocumentSecurityLevel != DocumentSecurityLevels.Protected
                                 || w.WithheldReasonCode != ExportManifestJsonV1.WithheldReasonPinRequired)
            || withheld.Select(w => (w.FormRecordId, w.FileAttachmentId, w.VersionNumber)).Distinct().Count() != withheld.Count)
        {
            throw Unavailable("the export's publication evidence is inconsistent");
        }

        var ids = resolved.Select(r => r.FormRecordId).ToHashSet();
        if (withheld.Any(w => !ids.Contains(w.FormRecordId)))
        {
            throw Unavailable("a withheld document belongs to a record outside the exported set");
        }

        // WP-D (R1) integration point: the retained-version counts and published_document_inventory_sha256 come from
        // GetPublishedExportDocumentInventoryAsync once that store method exists. Until then they are not claimed (null, never zero).
        return new OffboardingExportEvidence(export.ExportAuthorizationId, export.ExportJobId, Convert.ToHexStringLower(manifest), publishedOn, [.. ids.Order()],
            export.PublishedRecordCount, export.PublishedDocumentCount, export.ExcludedChallengedRecordCount, OffboardingExclusionInventory.Sorted(withheld), null);
    }

    internal static AuthorityException Unavailable(string detail) => new(AuthorityErrorCodes.OffboardingExclusionEvidenceUnavailable, 409, false, detail);
}

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-255): the Authority-verified exclusion inventory of an offboarding case: what the portable export includes, what it
/// withholds or excludes, and what the disposition would destroy without transfer. Counts, classifications and identifiers (record, file
/// attachment and version ids) only: never content, file names, PINs or field values.
/// <para>
/// Canonicalization: the inventory is canonical JSON (<see cref="CanonicalJson"/>: snake_case members in the declared order, every list sorted
/// by identifier, no timestamps other than the export's publication time, UTF-8); the <b>exclusion inventory digest</b> is the lower-case hex
/// SHA-256 of those bytes. The test vector is pinned in <c>OrganizationOffboardingTests.DS2aTheExclusionInventoryAndDispositionEvidenceDigestsAreCanonical</c>.
/// </para>
/// <list type="bullet">
/// <item><b>VerificationPreview</b> (Verify and Freeze, before the freeze): computed from the organization's current records, documents and
/// challenges: what would be withheld or excluded if exported now. A preview: it authorizes nothing.</item>
/// <item><b>Binding</b> (Export; AuthorizeDisposition for a case exported before C-255): derived from the bound export's Authority publication
/// evidence (<see cref="IOffboardingExportEvidence"/>) and the frozen record registry: the withheld Protected document versions, the
/// challenged records the governance export excluded (their count must equal the count the Authority bound at authorization), and the
/// other exclusions. Its digest is what both disposal approvers acknowledge.</item>
/// </list>
/// </summary>
public static class OffboardingExclusionInventory
{
    public const string Format = "DynamicForms/OffboardingExclusionInventory/v1";
    public const string BindingKind = "Binding";
    public const string PreviewKind = "VerificationPreview";
    public const string FullFidelity = "Full";
    public const string PartialFidelity = "Partial";
    public const string RetainedVersionsPendingIntegration = "PendingIntegration";
    public const string RetainedVersionsAuthorityVerified = "AuthorityVerified";

    /// <summary>The other-exclusion classes that exist today (C-255 "other exclusions permitted by existing governance").</summary>
    public const string QuarantinedRecords = "QuarantinedRecords";
    public const string UnexportableDocuments = "UnexportableDocuments";
    public const string OrganizationDeletedRecords = "OrganizationDeletedRecords";
    public const string RegistrationsWithoutContent = "RegistrationsWithoutContent";

    /// <summary>A preview enumerates at most this many records (the governance export ceiling); beyond it the preview fails closed.</summary>
    public const int MaximumPreviewRecords = 10000;

    private static readonly string[] CandidateStates = [ResourceLifecycleStates.Active, ResourceLifecycleStates.Quarantined];

    /// <summary>A computed inventory: canonical JSON, its digest and the summary the statements and views use.</summary>
    public sealed record Computed(string Json, byte[] Sha256, OffboardingInventorySummary Summary)
    {
        public string Sha256Hex => Convert.ToHexStringLower(Sha256);
    }

    private sealed record WithheldItem(Guid form_record_id, Guid file_attachment_id, int version_number, string document_security_level, long registration_revision, string withheld_reason_code);

    private sealed record OtherExclusion(string exclusion_class, int record_count, int document_version_count, string treatment, bool destroyed_without_transfer, List<Guid> form_record_ids);

    internal static List<ExportManifestWithheldDocumentV1> Sorted(IEnumerable<ExportManifestWithheldDocumentV1> withheld) =>
        [.. withheld.OrderBy(w => w.FormRecordId).ThenBy(w => w.FileAttachmentId).ThenBy(w => w.VersionNumber)];

    /// <summary>The binding inventory of <paramref name="evidence"/> for the case (fails closed on any inconsistency with the registry).</summary>
    public static async Task<Computed> BindingAsync(IAuthorityScope scope, Guid organizationId, Guid caseId, OffboardingExportEvidence evidence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(evidence);
        var (candidates, deleted, withoutContent) = await RegistryAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        var resolved = evidence.ResolvedRecordIds.ToHashSet();

        // The governance export left out exactly the challenged records among its candidates (writes are frozen since it was authorized):
        // the excluded set is derived from the registry and must have the size the Authority bound at authorization, otherwise fail closed.
        var excluded = candidates.Select(c => c.ResourceEntityId).Where(id => !resolved.Contains(id)).Order().ToList();
        if (excluded.Count != evidence.ExcludedChallengedRecordCount)
        {
            throw AuthorityOffboardingExportEvidence.Unavailable("the records the export excluded do not match the challenged records the Authority counted when it authorized the export");
        }

        var withheld = evidence.WithheldDocuments.Select(w => new WithheldItem(w.FormRecordId, w.FileAttachmentId, w.VersionNumber, w.DocumentSecurityLevel, w.RegistrationRevision, w.WithheldReasonCode)).ToList();
        var others = new List<OtherExclusion>
        {
            new(OrganizationDeletedRecords, deleted.Count, 0, "DeletedByTheOrganizationBeforeOffboarding", false, deleted),
            new(RegistrationsWithoutContent, withoutContent, 0, "NoAcceptedContent", false, []),
        };
        return Build(BindingKind, organizationId, caseId, evidence, evidence.PublishedRecordCount, evidence.PublishedDocumentVersionCount, withheld, excluded, others, evidence.RetainedVersions);
    }

    /// <summary>
    /// The Verify/Freeze preview: the organization's exportable records now, the records a challenge would exclude, the quarantined records and
    /// unexportable documents that would block publication, and the Protected document versions a governance export would withhold.
    /// </summary>
    public static async Task<Computed> PreviewAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid caseId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        var (candidates, deleted, withoutContent) = await RegistryAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false);
        if (candidates.Count > MaximumPreviewRecords)
        {
            throw AuthorityOffboardingExportEvidence.Unavailable($"the organization has more than {MaximumPreviewRecords} records; the inventory preview cannot enumerate them");
        }

        var ids = candidates.Select(c => c.ResourceEntityId).ToList();
        var challenged = ids.Count == 0 ? new HashSet<Guid>() : (await RecordChallengeGate.LockedRecordsAsync(scope, state, Guid.Empty, null, ids, now, cancellationToken).ConfigureAwait(false)).ToHashSet();
        var heads = (await scope.GetContentHeadsAsync(state.OrganizationId, ids, cancellationToken).ConfigureAwait(false)).ToDictionary(h => h.FormRecordId);
        var quarantined = candidates.Where(c => !challenged.Contains(c.ResourceEntityId)
                                                && (c.ResourceLifecycleState == ResourceLifecycleStates.Quarantined || heads[c.ResourceEntityId].ContentHeadQuarantined))
            .Select(c => c.ResourceEntityId).Order().ToList();
        var exportable = candidates.Select(c => c.ResourceEntityId).Where(id => !challenged.Contains(id) && !quarantined.Contains(id)).ToList();

        // The current document versions of the exportable records (their manifests' attachment leaves), classified by the one level resolver.
        var versions = new List<(Guid Record, Guid Attachment, int Version)>();
        foreach (var id in exportable)
        {
            if (heads[id].CurrentRecordManifestCommitId is not { } commit)
            {
                throw AuthorityOffboardingExportEvidence.Unavailable("a record with accepted content has no manifest");
            }

            foreach (var leaf in (await scope.GetManifestLeavesAsync(commit, cancellationToken).ConfigureAwait(false)).Where(l => l.ManifestItemKindCode == (byte)ManifestItemKind.Attachment))
            {
                // C-255: a legacy leaf without a version number is never given an inferred one; the inventory fails closed instead.
                versions.Add((id, leaf.ManifestItemId, leaf.AttachmentVersionNumber ?? throw AuthorityOffboardingExportEvidence.Unavailable("a document of the organization has no recorded version number")));
            }
        }

        var levels = versions.Count == 0 ? [] : await ContentService.AttachmentLevelsAsync(scope, state.OrganizationId, [.. versions.Select(v => v.Attachment).Distinct()], cancellationToken).ConfigureAwait(false);
        var withheld = versions.Where(v => levels[v.Attachment] is { RegistrationMissing: false, DocumentSecurityLevel: DocumentSecurityLevels.Protected })
            .Select(v => new WithheldItem(v.Record, v.Attachment, v.Version, DocumentSecurityLevels.Protected, levels[v.Attachment].RegistrationRevision, ExportManifestJsonV1.WithheldReasonPinRequired)).ToList();
        var unexportable = versions.Where(v => levels[v.Attachment] is { RegistrationMissing: true } or { DocumentSecurityLevel: DocumentSecurityLevels.Sealed }).ToList();
        var included = versions.Count - withheld.Count - unexportable.Count;
        var others = new List<OtherExclusion>
        {
            new(QuarantinedRecords, quarantined.Count, 0, "BlocksExportPublication", false, quarantined),
            new(UnexportableDocuments, unexportable.Select(v => v.Record).Distinct().Count(), unexportable.Count, "BlocksExportPublication", false, [.. unexportable.Select(v => v.Record).Distinct().Order()]),
            new(OrganizationDeletedRecords, deleted.Count, 0, "DeletedByTheOrganizationBeforeOffboarding", false, deleted),
            new(RegistrationsWithoutContent, withoutContent, 0, "NoAcceptedContent", false, []),
        };
        return Build(PreviewKind, state.OrganizationId, caseId, null, exportable.Count, included, withheld, [.. challenged.Order()], others, null);
    }

    /// <summary>
    /// The organization's record registry as the governance export sees it: candidates (Active or Quarantined, with a form and accepted content,
    /// purged or not), records the organization deleted that still have accepted content, and registrations without accepted content.
    /// </summary>
    private static async Task<(List<AuthorityResource> Candidates, List<Guid> Deleted, int WithoutContent)> RegistryAsync(IAuthorityScope scope, Guid organizationId, CancellationToken cancellationToken)
    {
        var records = await scope.GetResourcesByTypeAsync(organizationId, [ResourceTypeNames.FormRecord],
            [ResourceLifecycleStates.Active, ResourceLifecycleStates.Quarantined, ResourceLifecycleStates.Revoked, ResourceLifecycleStates.Registered], cancellationToken).ConfigureAwait(false);
        var heads = (await scope.GetContentHeadsAsync(organizationId, records.Select(r => r.ResourceEntityId).ToList(), cancellationToken).ConfigureAwait(false)).ToDictionary(h => h.FormRecordId);
        bool HasContent(AuthorityResource r) => heads.GetValueOrDefault(r.ResourceEntityId) is { CommittedContentRevision: > 0, CommittedOperationId: not null };
        var candidates = records.Where(r => CandidateStates.Contains(r.ResourceLifecycleState) && r.ParentResourceEntityId is not null && HasContent(r))
            .DistinctBy(r => r.ResourceEntityId).OrderBy(r => r.ResourceEntityId).ToList();
        var deleted = records.Where(r => r.ResourceLifecycleState == ResourceLifecycleStates.Revoked && HasContent(r)).Select(r => r.ResourceEntityId).Distinct().Order().ToList();
        var withoutContent = records.Where(r => !HasContent(r)).Select(r => r.ResourceEntityId).Distinct().Count();
        return (candidates, deleted, withoutContent);
    }

    private static Computed Build(string kind, Guid organizationId, Guid caseId, OffboardingExportEvidence? evidence, int includedRecords, int includedDocumentVersions, List<WithheldItem> withheld,
        List<Guid> excludedChallenged, List<OtherExclusion> others, OffboardingRetainedVersionEvidence? retained)
    {
        withheld = [.. withheld.OrderBy(w => w.form_record_id).ThenBy(w => w.file_attachment_id).ThenBy(w => w.version_number)];
        var destroyed = withheld.Count + excludedChallenged.Count + others.Where(o => o.destroyed_without_transfer).Sum(o => o.record_count + o.document_version_count);
        var acknowledgementRequired = destroyed > 0;
        var fidelity = withheld.Count > 0 || excludedChallenged.Count > 0 ? PartialFidelity : FullFidelity;
        var json = CanonicalJson.Serialize(new
        {
            inventory_format = Format,
            inventory_kind = kind,
            organization_id = organizationId,
            organization_offboarding_case_id = caseId,
            export = evidence is null ? null : new
            {
                export_job_id = evidence.ExportJobId,
                export_authorization_id = evidence.ExportAuthorizationId,
                export_manifest_sha256 = evidence.ExportManifestSha256,
                export_published_on = evidence.PublishedOn,
                export_evidence_sha256 = evidence.Sha256Hex(),
            },
            export_fidelity = fidelity,
            included = new { record_count = includedRecords, document_version_count = includedDocumentVersions },
            retained_versions = new
            {
                evidence_state = retained is null ? RetainedVersionsPendingIntegration : RetainedVersionsAuthorityVerified,
                included_retained_version_count = retained?.IncludedDocumentVersionCount,
                withheld_retained_version_count = retained?.WithheldDocumentVersionCount,
                published_document_inventory_sha256 = retained?.PublishedDocumentInventorySha256,
            },
            withheld_protected_documents = new
            {
                document_count = withheld.Select(w => w.file_attachment_id).Distinct().Count(),
                document_version_count = withheld.Count,
                record_count = withheld.Select(w => w.form_record_id).Distinct().Count(),
                versions = withheld,
            },
            excluded_challenged_records = new { record_count = excludedChallenged.Count, form_record_ids = excludedChallenged },
            other_exclusions = others,
            destroyed_without_transfer = new
            {
                withheld_protected_document_version_count = withheld.Count,
                excluded_challenged_record_count = excludedChallenged.Count,
                other_item_count = destroyed - withheld.Count - excludedChallenged.Count,
                total_item_count = destroyed,
            },
            destruction_acknowledgement_required = acknowledgementRequired,
        });
        var summary = Summarize(json);
        return new Computed(json, CanonicalJson.Digest(json), summary);
    }

    /// <summary>The summary of a stored inventory (counts and classifications only), for statements, receipts and views.</summary>
    public static OffboardingInventorySummary Summarize(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        int Count(string member, string property) => root.GetProperty(member).GetProperty(property).GetInt32();
        int Other(string exclusionClass) => root.GetProperty("other_exclusions").EnumerateArray()
            .Where(o => o.GetProperty("exclusion_class").GetString() == exclusionClass).Select(o => o.GetProperty("record_count").GetInt32()).FirstOrDefault();
        int OtherVersions(string exclusionClass) => root.GetProperty("other_exclusions").EnumerateArray()
            .Where(o => o.GetProperty("exclusion_class").GetString() == exclusionClass).Select(o => o.GetProperty("document_version_count").GetInt32()).FirstOrDefault();
        return new OffboardingInventorySummary(
            root.GetProperty("inventory_kind").GetString()!,
            root.GetProperty("export_fidelity").GetString()!,
            Count("included", "record_count"),
            Count("included", "document_version_count"),
            Count("withheld_protected_documents", "document_count"),
            Count("withheld_protected_documents", "document_version_count"),
            Count("excluded_challenged_records", "record_count"),
            Other(QuarantinedRecords),
            OtherVersions(UnexportableDocuments),
            Other(OrganizationDeletedRecords),
            Count("destroyed_without_transfer", "total_item_count"),
            root.GetProperty("destruction_acknowledgement_required").GetBoolean(),
            root.GetProperty("retained_versions").GetProperty("evidence_state").GetString()!,
            root.GetProperty("export").ValueKind == JsonValueKind.Null ? null : root.GetProperty("export").GetProperty("export_evidence_sha256").GetString());
    }
}

/// <summary>BL-DOCSEC-01 DS-2a: the counts and classifications of an exclusion inventory (no identifiers).</summary>
public sealed record OffboardingInventorySummary(
    string InventoryKind,
    string ExportFidelity,
    int IncludedRecordCount,
    int IncludedDocumentVersionCount,
    int WithheldProtectedDocumentCount,
    int WithheldProtectedDocumentVersionCount,
    int ExcludedChallengedRecordCount,
    int QuarantinedRecordCount,
    int UnexportableDocumentVersionCount,
    int OrganizationDeletedRecordCount,
    int DestroyedWithoutTransferCount,
    bool DestructionAcknowledgementRequired,
    string RetainedVersionEvidence,
    string? ExportEvidenceSha256);
