namespace EnterpriseForms.Application.Features.Organizations.Retention.Ports;

// Phase C16 (OD-AI-9, OD-AI-17): the retention purge engine's application-level port. The retention worker calls it for an approved purge
// run (two-person rule already satisfied); organization offboarding (C17) calls it at Organization scope after its own independently
// approved Freeze/Export stages. The engine always observes legal holds current at execution, never disposes immutable security
// evidence (Authority journal, archive, ledger receipts, audit archive), is idempotent per DispositionOperationId (a re-run resumes and
// never double-counts) and returns per-category disposition results. It never decides authorization; callers have already done so.

/// <summary>Why a disposition is executed (the basis is recorded on the run and every disposition item).</summary>
public static class RetentionDispositionBases
{
    /// <summary>An approved retention purge run: only items past their organization-configured retention period are eligible.</summary>
    public const string RetentionPolicy = "RetentionPolicy";

    /// <summary>Organization offboarding: every disposable item of the organization is eligible (deadlines come from offboarding configuration).</summary>
    public const string OrganizationOffboarding = "OrganizationOffboarding";
}

/// <summary>Disposition scopes.</summary>
public static class RetentionDispositionScopes
{
    public const string Organization = "Organization";
    public const string Form = "Form";
    public const string Record = "Record";
}

/// <summary>Retention categories (stable identifiers; displayed through translation keys).</summary>
public static class RetentionCategories
{
    public const string DeletedRecords = "DeletedRecords";
    public const string ArchivedRecords = "ArchivedRecords";
    public const string SoftDeletedAttachmentVersions = "SoftDeletedAttachmentVersions";
    public const string ImportJobMetadata = "ImportJobMetadata";
    public const string ExportJobMetadata = "ExportJobMetadata";
    public const string ResolvedAccessRequests = "ResolvedAccessRequests";
    public const string PreEncryptionPlaintextHistory = "PreEncryptionPlaintextHistory";
    public const string ImmutableSecurityEvidence = "ImmutableSecurityEvidence";

    // C17-M4: business data classes disposed only by organization offboarding (organization scope), after the categories above.
    public const string ImportedRecordProvenance = "ImportedRecordProvenance";
    public const string MigrationImportJobs = "MigrationImportJobs";
    public const string FormDefinitions = "FormDefinitions";
    public const string OrganizationSettings = "OrganizationSettings";
    public const string DirectoryPersonalData = "DirectoryPersonalData";
    public const string DirectoryIdentifiers = "DirectoryIdentifiers";
    public const string RetentionPoliciesAndReleasedHolds = "RetentionPoliciesAndReleasedHolds";

    // C17 re-review R-6: operational rows offboarding deletes (duplicate-detection keys, abandonment checks, Authority command operations)
    // and classes it keeps and reports for manual review (the tenant row, security incidents with their notes, the retention purge
    // proposals, approvals, runs and items that are this disposition's own evidence).
    public const string OperationalRecords = "OperationalRecords";
    public const string OrganizationRecord = "OrganizationRecord";
    public const string SecurityIncidents = "SecurityIncidents";
    public const string RetentionAdministration = "RetentionAdministration";

    /// <summary>C17-M4: the offboarding-only classes, in disposal order (dependents before what they reference).</summary>
    public static readonly IReadOnlyList<string> OffboardingClasses =
    [
        ImportedRecordProvenance, MigrationImportJobs, FormDefinitions, OrganizationSettings, DirectoryPersonalData, DirectoryIdentifiers, OperationalRecords,
        RetentionPoliciesAndReleasedHolds, OrganizationRecord, SecurityIncidents, RetentionAdministration,
    ];

    /// <summary>C17 re-review R-6: offboarding classes that are kept and only reported (reason code per class).</summary>
    public static readonly IReadOnlyDictionary<string, string> ReportedOnlyClasses = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [OrganizationRecord] = "TENANT_ROW_ANCHORS_RETAINED_ROWS",
        [SecurityIncidents] = "SECURITY_INCIDENTS_AND_NOTES_NOT_DISPOSED",
        [RetentionAdministration] = "DISPOSITION_EVIDENCE_KEPT",
    };

    public static readonly IReadOnlyList<string> All =
    [
        DeletedRecords, ArchivedRecords, SoftDeletedAttachmentVersions, ImportJobMetadata, ExportJobMetadata, ResolvedAccessRequests,
        PreEncryptionPlaintextHistory, ImmutableSecurityEvidence,
    ];

    /// <summary>Categories an organization may configure a retention period for (immutable evidence is never configurable).</summary>
    public static readonly IReadOnlyList<string> Configurable =
    [
        DeletedRecords, ArchivedRecords, SoftDeletedAttachmentVersions, ImportJobMetadata, ExportJobMetadata, ResolvedAccessRequests,
        PreEncryptionPlaintextHistory,
    ];
}

/// <summary>Per-item disposition outcomes (PB-13 disposition report vocabulary).</summary>
public static class RetentionDispositionOutcomes
{
    public const string Deleted = "Deleted";
    public const string RetainedByLegalHold = "RetainedByLegalHold";
    public const string RetainedByImmutableAuditPolicy = "RetainedByImmutableAuditPolicy";
    public const string ExceptionRequiresManualReview = "ExceptionRequiresManualReview";
}

/// <summary>A disposition request. <paramref name="DispositionOperationId"/> is the idempotency identity (a purge run id or an offboarding operation id).</summary>
public sealed record RetentionDispositionRequest(
    Guid TenantId,
    Guid DispositionOperationId,
    string DispositionBasis,
    string ScopeName,
    Guid? FormDefinitionId,
    Guid? FormRecordId,
    IReadOnlyList<string>? CategoryNames,
    Guid? RequestedByUserId)
{
    /// <summary>
    /// C17 re-review R-8: the export job bound to an offboarding case. Its package stays retrievable by the case owners until it expires, so
    /// the run never treats its metadata as disposable (the Authority's receipt lists it).
    /// </summary>
    public Guid? RetainedExportJobId { get; init; }
}

/// <summary>Counts per category and outcome (never identifiers or content).</summary>
public sealed record RetentionCategoryDisposition(
    string CategoryName,
    int DeletedCount,
    int RetainedByLegalHoldCount,
    int RetainedByImmutableAuditPolicyCount,
    int ExceptionRequiresManualReviewCount);

/// <summary>The result of one execution. <paramref name="IsComplete"/> false means a resumable remainder exists (call again with the same operation id).</summary>
public sealed record RetentionDispositionResult(
    Guid DispositionOperationId,
    bool IsComplete,
    IReadOnlyList<RetentionCategoryDisposition> Categories);

/// <summary>The retention purge engine.</summary>
public interface IRetentionDispositionService
{
    /// <summary>Disposes the eligible items of the scope, observing current legal holds; idempotent and resumable per operation id.</summary>
    Task<RetentionDispositionResult> DisposeAsync(RetentionDispositionRequest request, CancellationToken cancellationToken);
}
