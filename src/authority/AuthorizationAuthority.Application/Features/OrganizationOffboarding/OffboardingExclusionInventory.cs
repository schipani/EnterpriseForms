using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Application.Features.RecordChallenges;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.Exports;
using AuthorizationAuthority.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Exports;

namespace AuthorizationAuthority.Application.Features.OrganizationOffboarding;

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-255, review B1): the Authority-verified retained-version evidence of a published export (WP-D): how many current and
/// retained or removed-from-head document versions the package includes and withholds (six counts), and the SHA-256 of the Authority's
/// published document inventory (lower-case hex of <c>DocumentInventorySha256</c>). The withheld counts cover the same versions as the
/// publication's withheld list (current + retained + removed = the list's length, and the entries marked <c>RemovedFromHead</c> equal the
/// removed count); the included counts cover the package's document versions (current + retained + removed = the published document count). <see cref="AuthorityOffboardingExportEvidence"/>
/// checks both and fails closed on a difference. Absent (null), the export's fidelity is <c>Unverified</c> and nothing can be bound or destroyed.
/// </summary>
public sealed record OffboardingRetainedVersionEvidence(
    int IncludedCurrentVersionCount,
    int IncludedRetainedVersionCount,
    int WithheldCurrentVersionCount,
    int WithheldRetainedVersionCount,
    string PublishedDocumentInventorySha256,
    int IncludedRemovedFromHeadVersionCount,
    int WithheldRemovedFromHeadVersionCount);

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-255, review B1): the port through which the Authority's verified retained-version evidence of a publication reaches the
/// offboarding inventory. <see cref="StoreOffboardingRetainedVersionEvidence"/> implements it over <c>IExportAuthorizationStore.GetPublishedExportDocumentInventoryAsync</c>
/// (a publication without that evidence, from before WP-D, yields null: never zero, never verified).
/// </summary>
public interface IOffboardingRetainedVersionEvidence
{
    /// <summary>The Authority-verified retained-version evidence of the published export <paramref name="exportAuthorization"/>, or null when there is none.</summary>
    Task<OffboardingRetainedVersionEvidence?> GetAsync(IAuthorityScope scope, ExportAuthorization exportAuthorization, CancellationToken cancellationToken);
}

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-255, review B1): <see cref="IOffboardingRetainedVersionEvidence"/> over the Authority's own published document inventory
/// (<c>PublishedExportDocumentInventory</c>, read-only). A null inventory (export unknown, of another organization, unpublished or published
/// before WP-D) is null evidence: the export's fidelity stays Unverified and the case stops at the Export stage.
/// </summary>
public sealed class StoreOffboardingRetainedVersionEvidence : IOffboardingRetainedVersionEvidence
{
    public async Task<OffboardingRetainedVersionEvidence?> GetAsync(IAuthorityScope scope, ExportAuthorization exportAuthorization, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(exportAuthorization);
        var inventory = await scope.Exports.GetPublishedExportDocumentInventoryAsync(exportAuthorization.OrganizationId, exportAuthorization.ExportAuthorizationId, cancellationToken).ConfigureAwait(false);
        return inventory is null
            ? null
            : new OffboardingRetainedVersionEvidence(inventory.IncludedCurrentDocumentCount, inventory.IncludedRetainedDocumentCount, inventory.WithheldCurrentDocumentCount,
                inventory.WithheldRetainedDocumentCount, Convert.ToHexStringLower(inventory.DocumentInventorySha256), inventory.IncludedRemovedDocumentCount, inventory.WithheldRemovedDocumentCount);
    }
}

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
            included_current_version_count = RetainedVersions.IncludedCurrentVersionCount,
            included_retained_version_count = RetainedVersions.IncludedRetainedVersionCount,
            withheld_current_version_count = RetainedVersions.WithheldCurrentVersionCount,
            withheld_retained_version_count = RetainedVersions.WithheldRetainedVersionCount,
            included_removed_from_head_version_count = RetainedVersions.IncludedRemovedFromHeadVersionCount,
            withheld_removed_from_head_version_count = RetainedVersions.WithheldRemovedFromHeadVersionCount,
            published_document_inventory_sha256 = RetainedVersions.PublishedDocumentInventorySha256,
        },
    });

    public string Sha256Hex() => Convert.ToHexStringLower(CanonicalJson.Digest(ToCanonicalJson()));
}

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-255): the feature port to the Authority publication evidence of an export. The default implementation
/// (<see cref="AuthorityOffboardingExportEvidence"/>) reads the export authorization row and asks its <see cref="IOffboardingRetainedVersionEvidence"/>
/// hook for <see cref="OffboardingExportEvidence.RetainedVersions"/> (<see cref="StoreOffboardingRetainedVersionEvidence"/>, over WP-D's <c>GetPublishedExportDocumentInventoryAsync</c>).
/// Missing or inconsistent evidence throws (<c>OFFBOARDING_EXPORT_NOT_VERIFIED</c> or <c>OFFBOARDING_EXCLUSION_EVIDENCE_UNAVAILABLE</c>); it is
/// never returned as zero. Missing retained-version evidence is returned as null and the inventory says so (it is never verified by default).
/// Registered in the Authority's dependency injection and injected into <c>OrganizationOffboardingService</c> and <c>RetentionPurgeService</c>.
/// </summary>
public interface IOffboardingExportEvidence
{
    Task<OffboardingExportEvidence> GetAsync(IAuthorityScope scope, Guid organizationId, Guid exportJobId, CancellationToken cancellationToken);
}

/// <summary>BL-DOCSEC-01 DS-2a: <see cref="IOffboardingExportEvidence"/> over the Authority's export authorization row and the retained-version hook.</summary>
public sealed class AuthorityOffboardingExportEvidence(IOffboardingRetainedVersionEvidence retainedVersions) : IOffboardingExportEvidence
{
    private readonly IOffboardingRetainedVersionEvidence retained = retainedVersions ?? throw new ArgumentNullException(nameof(retainedVersions));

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

        // Review B1: the retained-version counts and published_document_inventory_sha256 come from the Authority's published document inventory
        // (GetPublishedExportDocumentInventoryAsync). Null is never zero: the inventory then says NotVerified and binds nothing.
        var retainedVersions = await retained.GetAsync(scope, export, cancellationToken).ConfigureAwait(false);
        if (retainedVersions is not null && !Consistent(retainedVersions, export.PublishedDocumentCount, withheld))
        {
            throw Unavailable("the export's retained-version evidence does not match its published document and withheld counts");
        }

        return new OffboardingExportEvidence(export.ExportAuthorizationId, export.ExportJobId, Convert.ToHexStringLower(manifest), publishedOn, [.. ids.Order()],
            export.PublishedRecordCount, export.PublishedDocumentCount, export.ExcludedChallengedRecordCount, OffboardingExclusionInventory.Sorted(withheld), retainedVersions);
    }

    /// <summary>
    /// The retained-version evidence agrees with the publication: non-negative counts, a lower-case hex SHA-256 digest, included and withheld
    /// totals equal (current + retained + removed from head), and the withheld list's <c>RemovedFromHead</c> entries equal the removed count.
    /// </summary>
    private static bool Consistent(OffboardingRetainedVersionEvidence r, int publishedDocumentCount, List<ExportManifestWithheldDocumentV1> withheld) =>
        r.IncludedCurrentVersionCount >= 0 && r.IncludedRetainedVersionCount >= 0 && r.WithheldCurrentVersionCount >= 0 && r.WithheldRetainedVersionCount >= 0
        && r.IncludedRemovedFromHeadVersionCount >= 0 && r.WithheldRemovedFromHeadVersionCount >= 0
        && r.PublishedDocumentInventorySha256 is { Length: 64 } digest && digest.All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f')
        && r.IncludedCurrentVersionCount + r.IncludedRetainedVersionCount + r.IncludedRemovedFromHeadVersionCount == publishedDocumentCount
        && r.WithheldCurrentVersionCount + r.WithheldRetainedVersionCount + r.WithheldRemovedFromHeadVersionCount == withheld.Count
        && withheld.Count(w => w.HeadDisposition == ExportManifestJsonV1.HeadDispositionRemovedFromHead) == r.WithheldRemovedFromHeadVersionCount;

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
/// <item><b>VerificationPreview</b> (Verify and Freeze): computed from the organization's current records, documents and challenges: what
/// would be withheld or excluded if exported now. Returned to the approvers in the review (dry run) and in the case detail while the stage is
/// open, and its digest and counts are bound, labelled as a preview, in the Verify and Freeze statements (review B2). A preview authorizes no
/// destruction.</item>
/// <item><b>Binding</b> (Export; AuthorizeDisposition for a case exported before C-255): derived from the bound export's Authority publication
/// evidence (<see cref="IOffboardingExportEvidence"/>) and the frozen record registry: the withheld Protected document versions, the
/// challenged records the governance export excluded (each verified through <see cref="RecordChallengeGate"/> and their number equal to the
/// count the Authority bound at authorization), the retained-version counts, and the other exclusions. Shown to the Export approvers before
/// they approve; its digest is what both disposal approvers acknowledge.</item>
/// </list>
/// <para>Export fidelity: <c>Partial</c> when anything is withheld or excluded; otherwise <c>Unverified</c> while the retained-version evidence
/// is not Authority-verified; <c>Full</c> only when nothing is withheld or excluded and that evidence is verified. Content destroyed without
/// transfer by the disposition (withheld versions, excluded challenged records, value history of exported records, records the organization
/// deleted that are not purged yet) requires the acknowledgement whatever the fidelity.</para>
/// </summary>
public static class OffboardingExclusionInventory
{
    public const string Format = "DynamicForms/OffboardingExclusionInventory/v1";
    public const string BindingKind = "Binding";
    public const string PreviewKind = "VerificationPreview";
    public const string FullFidelity = "Full";
    public const string PartialFidelity = "Partial";
    public const string UnverifiedFidelity = "Unverified";

    /// <summary>Retained-version evidence states: verified by the Authority, not verified (missing or not wired: never zero), or not part of a preview.</summary>
    public const string RetainedVersionsAuthorityVerified = "AuthorityVerified";
    public const string RetainedVersionsNotVerified = "NotVerified";
    public const string RetainedVersionsNotEvaluatedInPreview = "NotEvaluatedInPreview";

    /// <summary>The other-exclusion classes that exist today (C-255 "other exclusions permitted by existing governance").</summary>
    public const string QuarantinedRecords = "QuarantinedRecords";
    public const string UnexportableDocuments = "UnexportableDocuments";
    public const string OrganizationDeletedRecords = "OrganizationDeletedRecords";
    public const string RegistrationsWithoutContent = "RegistrationsWithoutContent";

    /// <summary>
    /// Review M2: the earlier accepted content revisions (field and record value history) of the exported records. A full-tenant export carries
    /// current values only (record history is a MigrationPackage feature), so the disposition destroys this history without transfer.
    /// </summary>
    public const string RecordValueHistory = "RecordValueHistory";

    /// <summary>
    /// The inventory enumerates at most this many records (the governance export ceiling); beyond it the Authority refuses with
    /// <c>OFFBOARDING_INVENTORY_LIMIT_EXCEEDED</c> (intended fail-closed behaviour: never truncated). The preview reads one manifest's leaves
    /// per exportable record, sequentially, under the organization lock (bounded by this ceiling).
    /// </summary>
    public const int MaximumPreviewRecords = 10000;

    private static readonly string[] CandidateStates = [ResourceLifecycleStates.Active, ResourceLifecycleStates.Quarantined];

    /// <summary>A computed inventory: canonical JSON, its digest and the summary the statements and views use.</summary>
    public sealed record Computed(string Json, byte[] Sha256, OffboardingInventorySummary Summary)
    {
        public string Sha256Hex => Convert.ToHexStringLower(Sha256);
    }

    private sealed record WithheldItem(Guid form_record_id, Guid file_attachment_id, int version_number, string document_security_level, long registration_revision, string withheld_reason_code);

    private sealed record OtherExclusion(string exclusion_class, int record_count, int document_version_count, int superseded_revision_count, string treatment, bool destroyed_without_transfer,
        int destroyed_item_count, List<Guid> form_record_ids);

    private sealed record Registry(List<AuthorityResource> Candidates, List<Guid> Deleted, int WithoutContent, Dictionary<Guid, RecordContentHead> Heads);

    internal static List<ExportManifestWithheldDocumentV1> Sorted(IEnumerable<ExportManifestWithheldDocumentV1> withheld) =>
        [.. withheld.OrderBy(w => w.FormRecordId).ThenBy(w => w.FileAttachmentId).ThenBy(w => w.VersionNumber)];

    /// <summary>The binding inventory of <paramref name="evidence"/> for the case (fails closed on any inconsistency with the registry).</summary>
    public static async Task<Computed> BindingAsync(IAuthorityScope scope, Guid organizationId, Guid caseId, OffboardingExportEvidence evidence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(evidence);
        var registry = await RegistryAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        var resolved = evidence.ResolvedRecordIds.ToHashSet();
        var candidateIds = registry.Candidates.Select(c => c.ResourceEntityId).ToList();
        var candidateSet = candidateIds.ToHashSet(); // re-review N6: membership in a set, not a list scan per resolved record
        if (resolved.Any(id => !candidateSet.Contains(id)))
        {
            throw AuthorityOffboardingExportEvidence.Unavailable("the export resolved a record that is not an exportable record of the organization");
        }

        // The governance export left out exactly the challenged records among its candidates (writes are frozen since it was authorized):
        // the excluded set is derived from the registry, must have the size the Authority bound at authorization, and (review M5) every id in
        // it, and no other candidate, must be locked by the record-challenge gate on the bulk path. Any difference fails closed.
        var excluded = candidateIds.Where(id => !resolved.Contains(id)).Order().ToList();
        if (excluded.Count != evidence.ExcludedChallengedRecordCount)
        {
            throw AuthorityOffboardingExportEvidence.Unavailable("the records the export excluded do not match the challenged records the Authority counted when it authorized the export");
        }

        var locked = await LockedAsync(scope, organizationId, candidateIds, cancellationToken).ConfigureAwait(false);
        if (!locked.SetEquals(excluded))
        {
            throw AuthorityOffboardingExportEvidence.Unavailable("the records the export excluded are not exactly the records the record-challenge gate locks");
        }

        var withheld = evidence.WithheldDocuments.Select(w => new WithheldItem(w.FormRecordId, w.FileAttachmentId, w.VersionNumber, w.DocumentSecurityLevel, w.RegistrationRevision, w.WithheldReasonCode)).ToList();
        var others = new List<OtherExclusion>
        {
            History([.. resolved], registry.Heads),
            Deleted(registry.Deleted),
            new(RegistrationsWithoutContent, registry.WithoutContent, 0, 0, "NoAcceptedContent", false, 0, []),
        };
        var retainedState = evidence.RetainedVersions is null ? RetainedVersionsNotVerified : RetainedVersionsAuthorityVerified;
        return Build(BindingKind, organizationId, caseId, evidence, evidence.PublishedRecordCount, evidence.PublishedDocumentVersionCount, withheld, excluded, others, evidence.RetainedVersions, retainedState);
    }

    /// <summary>
    /// The Verify/Freeze preview: the organization's exportable records now, the records a challenge would exclude, the quarantined records and
    /// unexportable documents that would block publication, the Protected document versions a governance export would withhold, the value
    /// history and deleted records the disposition would destroy. Retained versions are not evaluated in a preview.
    /// </summary>
    public static async Task<Computed> PreviewAsync(IAuthorityScope scope, OrganizationAuthorizationState state, Guid caseId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        var registry = await RegistryAsync(scope, state.OrganizationId, cancellationToken).ConfigureAwait(false);
        var ids = registry.Candidates.Select(c => c.ResourceEntityId).ToList();
        var challenged = ids.Count == 0 ? new HashSet<Guid>() : (await RecordChallengeGate.LockedRecordsAsync(scope, state, Guid.Empty, null, ids, now, cancellationToken).ConfigureAwait(false)).ToHashSet();
        var heads = registry.Heads;
        var quarantined = registry.Candidates.Where(c => !challenged.Contains(c.ResourceEntityId)
                                                && (c.ResourceLifecycleState == ResourceLifecycleStates.Quarantined || heads[c.ResourceEntityId].ContentHeadQuarantined))
            .Select(c => c.ResourceEntityId).Order().ToList();
        var exportable = registry.Candidates.Select(c => c.ResourceEntityId).Where(id => !challenged.Contains(id) && !quarantined.Contains(id)).ToList();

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
            new(QuarantinedRecords, quarantined.Count, 0, 0, "BlocksExportPublication", false, 0, quarantined),
            new(UnexportableDocuments, unexportable.Select(v => v.Record).Distinct().Count(), unexportable.Count, 0, "BlocksExportPublication", false, 0, [.. unexportable.Select(v => v.Record).Distinct().Order()]),
            History(exportable, heads),
            Deleted(registry.Deleted),
            new(RegistrationsWithoutContent, registry.WithoutContent, 0, 0, "NoAcceptedContent", false, 0, []),
        };
        return Build(PreviewKind, state.OrganizationId, caseId, null, exportable.Count, included, withheld, [.. challenged.Order()], others, null, RetainedVersionsNotEvaluatedInPreview);
    }

    /// <summary>The candidates the record-challenge gate locks on the bulk path (no session: every protected record is locked).</summary>
    private static async Task<HashSet<Guid>> LockedAsync(IAuthorityScope scope, Guid organizationId, List<Guid> candidateIds, CancellationToken cancellationToken) =>
        candidateIds.Count == 0
            ? []
            : (await RecordChallengeGate.LockedRecordsAsync(scope, new OrganizationAuthorizationState { OrganizationId = organizationId }, Guid.Empty, null, candidateIds, DateTimeOffset.MinValue, cancellationToken)
                .ConfigureAwait(false)).ToHashSet();

    /// <summary>
    /// Review M2: the earlier accepted revisions of <paramref name="records"/> (content revision R has R − 1 earlier ones), from the Authority's
    /// content heads; a purged head has none left. Destroyed without transfer: a full-tenant export carries current values only.
    /// </summary>
    private static OtherExclusion History(IEnumerable<Guid> records, Dictionary<Guid, RecordContentHead> heads)
    {
        var withHistory = records.Select(id => heads[id]).Where(h => h.ContentHeadPurgedOn is null && h.CommittedContentRevision > 1).ToList();
        var revisions = checked((int)withHistory.Sum(h => h.CommittedContentRevision - 1));
        return new(RecordValueHistory, withHistory.Count, 0, revisions, "CurrentValuesOnlyInTheExport", revisions > 0, revisions, [.. withHistory.Select(h => h.FormRecordId).Order()]);
    }

    /// <summary>
    /// Review M3: records the organization deleted that still have accepted, not purged content. The disposition's DeletedRecords category
    /// purges them (the retention engine selects every non-archived record), and the governance export never carries them: destroyed without
    /// transfer. Purged ones are gone already and are not listed.
    /// </summary>
    private static OtherExclusion Deleted(List<Guid> deleted) =>
        new(OrganizationDeletedRecords, deleted.Count, 0, 0, "DeletedByTheOrganizationBeforeOffboarding", deleted.Count > 0, deleted.Count, deleted);

    /// <summary>
    /// The organization's record registry as the governance export sees it: candidates (Active or Quarantined, with a form and accepted content,
    /// purged or not), records the organization deleted that still have accepted content not purged yet, registrations without accepted
    /// content, and the content heads. More than <see cref="MaximumPreviewRecords"/> candidates refuse (<c>OFFBOARDING_INVENTORY_LIMIT_EXCEEDED</c>).
    /// </summary>
    private static async Task<Registry> RegistryAsync(IAuthorityScope scope, Guid organizationId, CancellationToken cancellationToken)
    {
        var records = await scope.GetResourcesByTypeAsync(organizationId, [ResourceTypeNames.FormRecord],
            [ResourceLifecycleStates.Active, ResourceLifecycleStates.Quarantined, ResourceLifecycleStates.Revoked, ResourceLifecycleStates.Registered], cancellationToken).ConfigureAwait(false);
        var heads = (await scope.GetContentHeadsAsync(organizationId, records.Select(r => r.ResourceEntityId).Distinct().ToList(), cancellationToken).ConfigureAwait(false)).ToDictionary(h => h.FormRecordId);
        bool HasContent(AuthorityResource r) => heads.GetValueOrDefault(r.ResourceEntityId) is { CommittedContentRevision: > 0, CommittedOperationId: not null };
        var candidates = records.Where(r => CandidateStates.Contains(r.ResourceLifecycleState) && r.ParentResourceEntityId is not null && HasContent(r))
            .DistinctBy(r => r.ResourceEntityId).OrderBy(r => r.ResourceEntityId).ToList();
        if (candidates.Count > MaximumPreviewRecords)
        {
            throw LimitExceeded();
        }

        var deleted = records.Where(r => r.ResourceLifecycleState == ResourceLifecycleStates.Revoked && HasContent(r) && heads[r.ResourceEntityId].ContentHeadPurgedOn is null)
            .Select(r => r.ResourceEntityId).Distinct().Order().ToList();
        var withoutContent = records.Where(r => !HasContent(r)).Select(r => r.ResourceEntityId).Distinct().Count();
        return new Registry(candidates, deleted, withoutContent, heads);
    }

    private static AuthorityException LimitExceeded() => new(AuthorityErrorCodes.OffboardingInventoryLimitExceeded, 409, false,
        $"the organization has more than {MaximumPreviewRecords} records; the offboarding inventory is never truncated: escalate to platform engineering");

    private static Computed Build(string kind, Guid organizationId, Guid caseId, OffboardingExportEvidence? evidence, int includedRecords, int includedDocumentVersions, List<WithheldItem> withheld,
        List<Guid> excludedChallenged, List<OtherExclusion> others, OffboardingRetainedVersionEvidence? retained, string retainedState)
    {
        withheld = [.. withheld.OrderBy(w => w.form_record_id).ThenBy(w => w.file_attachment_id).ThenBy(w => w.version_number)];
        // Withheld retained versions are in the withheld list already (counted once); the other classes contribute their destroyed items.
        var otherDestroyed = others.Where(o => o.destroyed_without_transfer).Sum(o => o.destroyed_item_count);
        var destroyed = withheld.Count + excludedChallenged.Count + otherDestroyed;
        var acknowledgementRequired = destroyed > 0;
        var fidelity = withheld.Count > 0 || excludedChallenged.Count > 0 ? PartialFidelity
            : retainedState != RetainedVersionsAuthorityVerified ? UnverifiedFidelity
            : FullFidelity;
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
                evidence_state = retainedState,
                included_retained_version_count = retained?.IncludedRetainedVersionCount,
                withheld_retained_version_count = retained?.WithheldRetainedVersionCount,
                destroyed_without_transfer_retained_version_count = retained?.WithheldRetainedVersionCount,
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
                other_item_count = otherDestroyed,
                total_item_count = destroyed,
            },
            destruction_acknowledgement_required = acknowledgementRequired,
        });
        var summary = Summarize(json);
        return new Computed(json, CanonicalJson.Digest(json), summary);
    }

    /// <summary>
    /// The summary of a stored inventory (counts and classifications only), for statements, receipts and views. Re-review N9: every member is
    /// read tolerantly, because an inventory stored by an earlier build may lack members added since (value history, retained-version
    /// destruction counts, treatments), so a stored inventory never yields a server error in a view. Round-2 re-review m1: a member that is
    /// missing (or of the wrong kind) is never read as an optimistic value. It is named in <see cref="OffboardingInventorySummary.MissingMembers"/>,
    /// a missing classification reads as the conservative one (fidelity <c>Unverified</c>, retained versions <c>NotVerified</c>), and an
    /// incomplete summary is never a full-fidelity preservation. A missing count is shown as zero in a view only; every decision path
    /// (Revoke, AuthorizeDisposition, the execution-time revalidation and Complete) refuses an incomplete stored inventory with
    /// <c>OFFBOARDING_EXCLUSION_EVIDENCE_UNAVAILABLE</c> (<see cref="RequireComplete"/>). The stored JSON is still bound by its digest; this only reads it.
    /// </summary>
    public static OffboardingInventorySummary Summarize(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var missing = new List<string>();
        static JsonElement? Member(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;
        static int? Number(JsonElement element, string property) => Member(element, property) is { ValueKind: JsonValueKind.Number } n && n.TryGetInt32(out var v) ? v : null;
        static string? Text(JsonElement element, string property) => Member(element, property) is { ValueKind: JsonValueKind.String } t ? t.GetString() : null;
        string? RequiredText(JsonElement element, string path, string property)
        {
            var text = Text(element, property);
            if (text is null)
            {
                missing.Add(path + property);
            }

            return text;
        }

        int Count(string member, string property)
        {
            if (Member(root, member) is { } m && Number(m, property) is { } value)
            {
                return value;
            }

            missing.Add(member + "." + property);
            return 0;
        }

        JsonElement? OtherOf(string exclusionClass)
        {
            if (Member(root, "other_exclusions") is not { ValueKind: JsonValueKind.Array } others)
            {
                return null;
            }

            foreach (var o in others.EnumerateArray())
            {
                if (Text(o, "exclusion_class") == exclusionClass)
                {
                    return o.Clone();
                }
            }

            return null;
        }

        // Absent when the class is not part of this kind of inventory (the preview-only classes of a binding inventory): zero, not missing.
        int Other(string exclusionClass, string property, bool required)
        {
            if (OtherOf(exclusionClass) is { } o && Number(o, property) is { } value)
            {
                return value;
            }

            if (required)
            {
                missing.Add("other_exclusions[" + exclusionClass + "]." + property);
            }

            return 0;
        }

        var kind = RequiredText(root, string.Empty, "inventory_kind") ?? string.Empty;
        var preview = kind == PreviewKind;
        var retained = Member(root, "retained_versions") ?? default;
        var retainedState = RequiredText(retained, "retained_versions.", "evidence_state") ?? RetainedVersionsNotVerified;
        int? RetainedCount(string property)
        {
            var value = Number(retained, property);
            if (value is null && retainedState == RetainedVersionsAuthorityVerified)
            {
                missing.Add("retained_versions." + property);
            }

            return value;
        }

        var destroyed = Count("destroyed_without_transfer", "total_item_count");
        bool acknowledgementRequired;
        if (Member(root, "destruction_acknowledgement_required") is { ValueKind: JsonValueKind.True or JsonValueKind.False } required)
        {
            acknowledgementRequired = required.GetBoolean();
        }
        else
        {
            missing.Add("destruction_acknowledgement_required");
            acknowledgementRequired = true; // conservative: never "nothing to acknowledge" without the member
        }

        string? exportEvidence = null;
        if (!preview)
        {
            exportEvidence = Member(root, "export") is { } export ? Text(export, "export_evidence_sha256") : null;
            if (exportEvidence is null)
            {
                missing.Add("export.export_evidence_sha256");
            }
        }

        return new OffboardingInventorySummary(
            kind,
            RequiredText(root, string.Empty, "export_fidelity") ?? UnverifiedFidelity,
            Count("included", "record_count"),
            Count("included", "document_version_count"),
            Count("withheld_protected_documents", "document_count"),
            Count("withheld_protected_documents", "document_version_count"),
            Count("excluded_challenged_records", "record_count"),
            Other(QuarantinedRecords, "record_count", preview),
            Other(UnexportableDocuments, "document_version_count", preview),
            Other(OrganizationDeletedRecords, "record_count", true),
            destroyed,
            acknowledgementRequired,
            retainedState,
            exportEvidence,
            RetainedCount("included_retained_version_count"),
            RetainedCount("withheld_retained_version_count"),
            Other(RecordValueHistory, "record_count", true),
            Other(RecordValueHistory, "superseded_revision_count", true),
            missing);
    }

    /// <summary>
    /// Round-2 re-review m1: a decision never proceeds on a stored inventory that lacks members (an inventory written by an earlier build, or
    /// altered): <c>OFFBOARDING_EXCLUSION_EVIDENCE_UNAVAILABLE</c> (fail closed). Only the views read an incomplete inventory.
    /// </summary>
    public static void RequireComplete(OffboardingInventorySummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        if (!summary.Complete)
        {
            throw AuthorityOffboardingExportEvidence.Unavailable("the stored exclusion inventory lacks members a decision needs: " + string.Join(", ", summary.MissingMembers!));
        }
    }
}

/// <summary>
/// BL-DOCSEC-01 DS-2a: the counts and classifications of an exclusion inventory (no identifiers). Re-review N2: <see cref="FullFidelityPreservation"/>
/// is true only when the export fidelity is <c>Full</c> and nothing is destroyed without transfer (value history or deleted-record content
/// destroyed makes it false); round-2 re-review m1: also only when the retained-version evidence is <c>AuthorityVerified</c> and the summary
/// is <see cref="Complete"/> (no member missing, in particular the destroyed-without-transfer count). Every place that claims preservation
/// (receipt, statements, view) uses it. <see cref="MissingMembers"/> names the members the stored inventory lacks (empty when complete).
/// </summary>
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
    string? ExportEvidenceSha256,
    int? IncludedRetainedVersionCount = null,
    int? WithheldRetainedVersionCount = null,
    int RecordValueHistoryRecordCount = 0,
    int RecordValueHistoryRevisionCount = 0,
    IReadOnlyList<string>? MissingMembers = null)
{
    /// <summary>Whether every member the summary reads was present in the inventory (round-2 re-review m1).</summary>
    public bool Complete => MissingMembers is null || MissingMembers.Count == 0;

    public bool FullFidelityPreservation => Complete && IsFullFidelityPreservation(ExportFidelity, RetainedVersionEvidence, DestroyedWithoutTransferCount);

    /// <summary>
    /// The coordinator's rule (re-review N2, round-2 m1): <c>Full</c> fidelity, retained-version evidence <c>AuthorityVerified</c> and zero
    /// items destroyed without transfer (a missing count is null and never satisfies it).
    /// </summary>
    public static bool IsFullFidelityPreservation(string? exportFidelity, string? retainedVersionEvidence, int? destroyedWithoutTransferCount) =>
        exportFidelity == OffboardingExclusionInventory.FullFidelity && retainedVersionEvidence == OffboardingExclusionInventory.RetainedVersionsAuthorityVerified
        && destroyedWithoutTransferCount == 0;
}
