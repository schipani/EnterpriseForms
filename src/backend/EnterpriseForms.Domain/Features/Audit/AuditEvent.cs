namespace EnterpriseForms.Domain.Features.Audit;

public static class AuditActions
{
    public const string FormCreated = "FORM_CREATED";
    public const string FormDraftUpdated = "FORM_DRAFT_UPDATED";
    public const string FormVersionPublished = "FORM_VERSION_PUBLISHED";
    public const string FormRenamed = "FORM_RENAMED";
    public const string FormVersionBehaviorChanged = "FORM_VERSION_BEHAVIOR_CHANGED";

    /// <summary>C14 (WP-0 §3.4): a published version's translations or source language changed (codes and counts only, never text).</summary>
    public const string FormTranslationsPublished = "FORM_TRANSLATIONS_PUBLISHED";

    /// <summary>C14 (WP-0 §3.5): the form-name translation map changed (language codes and revision only, never text).</summary>
    public const string FormDefinitionTranslationsUpdated = "FORM_DEFINITION_TRANSLATIONS_UPDATED";
    public const string FieldConfigurationChanged = "FIELD_CONFIGURATION_CHANGED";

    /// <summary>C16 (OD-AI-7): the form was archived (no new records) or unarchived, through the Authority.</summary>
    public const string FormArchived = "FORM_ARCHIVED";
    public const string FormUnarchived = "FORM_UNARCHIVED";

    /// <summary>C16 (OD-AI-8): a field's lifecycle changed (Deprecated, Retired, or back to Available); values are never touched.</summary>
    public const string FieldDeprecated = "FIELD_DEPRECATED";
    public const string FieldRetired = "FIELD_RETIRED";
    public const string FieldReinstated = "FIELD_REINSTATED";
    public const string FieldOptionsChanged = "FIELD_OPTIONS_CHANGED";
    public const string OptionListChanged = "OPTION_LIST_CHANGED";

    /// <summary>Phase C16: an organization field concept was created or changed, or a field was mapped to or unmapped from one (codes, ids and revisions only).</summary>
    public const string FieldConceptChanged = "FIELD_CONCEPT_CHANGED";
    public const string FieldProtectionStrengthened = "FIELD_PROTECTION_STRENGTHENED";
    public const string FieldProtectionMigrationStarted = "FIELD_PROTECTION_MIGRATION_STARTED";
    public const string FieldValuesReprotected = "FIELD_VALUES_REPROTECTED";
    public const string FieldProtectionMigrationRecordFailed = "FIELD_PROTECTION_MIGRATION_RECORD_FAILED";
    public const string FieldProtectionMigrationCompleted = "FIELD_PROTECTION_MIGRATION_COMPLETED";
    public const string FieldProtectionMigrationFailed = "FIELD_PROTECTION_MIGRATION_FAILED";
    public const string FieldProtectionMigrationRetried = "FIELD_PROTECTION_MIGRATION_RETRIED";
    public const string FieldProtectionReconciliationRequested = "FIELD_PROTECTION_RECONCILIATION_REQUESTED";
    public const string FieldProtectionReconciliationAttested = "FIELD_PROTECTION_RECONCILIATION_ATTESTED";
    public const string FieldDeclassified = "FIELD_DECLASSIFIED";
    public const string FieldProtectionDowngraded = "FIELD_PROTECTION_DOWNGRADED";
    public const string FieldValuesDeprotected = "FIELD_VALUES_DEPROTECTED";
    public const string FieldProtectionDowngradeCancelled = "FIELD_PROTECTION_DOWNGRADE_CANCELLED";
    public const string OrganizationSecurityPolicyUpdated = "ORGANIZATION_SECURITY_POLICY_UPDATED";
    public const string FormAccessGranted = "FORM_ACCESS_GRANTED";
    public const string FormAccessRevoked = "FORM_ACCESS_REVOKED";
    public const string RecordCreated = "RECORD_CREATED";
    public const string RecordViewed = "RECORD_VIEWED";
    public const string RecordUpdated = "RECORD_UPDATED";
    public const string RecordSubmitted = "RECORD_SUBMITTED";
    public const string RecordReopened = "RECORD_REOPENED";
    public const string RecordArchived = "RECORD_ARCHIVED";
    public const string RecordUnarchived = "RECORD_UNARCHIVED";
    public const string RecordLifecycleDenied = "RECORD_LIFECYCLE_DENIED";
    public const string RecordVersionViewed = "RECORD_VERSION_VIEWED";
    public const string RecordVersionRestored = "RECORD_VERSION_RESTORED";
    public const string ChildRecordLinked = "CHILD_RECORD_LINKED";
    public const string ChildRecordUnlinked = "CHILD_RECORD_UNLINKED";
    public const string DocumentUploadStarted = "DOCUMENT_UPLOAD_STARTED";
    public const string DocumentProcessed = "DOCUMENT_PROCESSED";
    public const string DocumentRejected = "DOCUMENT_REJECTED";
    public const string DocumentReady = "DOCUMENT_READY";
    public const string DocumentDownloaded = "DOCUMENT_DOWNLOADED";
    public const string DocumentDownloadFailed = "DOCUMENT_DOWNLOAD_FAILED";
    public const string DocumentDownloadCompleted = "DOCUMENT_DOWNLOAD_COMPLETED";
    public const string DocumentRemoved = "DOCUMENT_REMOVED";
    public const string RecordAccessGranted = "RECORD_ACCESS_GRANTED";
    public const string RecordAccessRevoked = "RECORD_ACCESS_REVOKED";
    public const string RecordOwnershipTransferred = "RECORD_OWNERSHIP_TRANSFERRED";
    public const string AccessDenied = "ACCESS_DENIED";

    // Phase C15 (CLAUDE.md §4C.5): record access challenges. Business timeline only (codes, versions and times; never the secret);
    // the Authority holds the challenge state and its own audit evidence.
    public const string RecordChallengeEnabled = "RECORD_CHALLENGE_ENABLED";
    public const string RecordChallengeRotated = "RECORD_CHALLENGE_ROTATED";
    public const string RecordChallengeDisabled = "RECORD_CHALLENGE_DISABLED";
    public const string RecordUnlocksRevoked = "RECORD_UNLOCKS_REVOKED";
    public const string RecordUnlockSucceeded = "RECORD_UNLOCK_SUCCEEDED";
    public const string RecordUnlockFailed = "RECORD_UNLOCK_FAILED";

    // Phase C15 outstanding (OD-AI-1, OD-AI-5): record security policies and dual-control passphrase recovery. Identifiers, statuses,
    // policy values and revisions only (never a reason text or a passphrase).
    public const string RecordSecurityPolicyUpdated = "RECORD_SECURITY_POLICY_UPDATED";
    public const string OrganizationRecordSecurityPolicyUpdated = "ORGANIZATION_RECORD_SECURITY_POLICY_UPDATED";
    public const string RecordChallengeRecoveryRequested = "RECORD_CHALLENGE_RECOVERY_REQUESTED";
    public const string RecordChallengeRecoveryApproved = "RECORD_CHALLENGE_RECOVERY_APPROVED";
    public const string RecordChallengeRecoveryRejected = "RECORD_CHALLENGE_RECOVERY_REJECTED";
    public const string RecordChallengeRecoveryWithdrawn = "RECORD_CHALLENGE_RECOVERY_WITHDRAWN";
    public const string RecordChallengeRecoveryCompleted = "RECORD_CHALLENGE_RECOVERY_COMPLETED";

    // C11 WP1 (WP-0 Section 6): access requests. Business timeline only; the grant evidence stays RECORD_ACCESS_GRANTED and the Authority journal.
    public const string AccessRequestSubmitted = "ACCESS_REQUEST_SUBMITTED";
    public const string AccessRequestCancelled = "ACCESS_REQUEST_CANCELLED";
    public const string AccessRequestDeclined = "ACCESS_REQUEST_DECLINED";
    public const string AccessRequestFulfilled = "ACCESS_REQUEST_FULFILLED";
    public const string FieldSearchApproved = "FIELD_SEARCH_APPROVED";
    public const string SecurityAdministratorAppointed = "SECURITY_ADMINISTRATOR_APPOINTED";
    public const string SecurityAdministratorRemoved = "SECURITY_ADMINISTRATOR_REMOVED";

    // C8 M4 (AC-8.1): Security Auditor appointment and removal. Metadata is the reason code only (never the note); the Authority journal is the evidence.
    public const string SecurityAuditorAppointed = "SECURITY_AUDITOR_APPOINTED";
    public const string SecurityAuditorRemoved = "SECURITY_AUDITOR_REMOVED";

    // C8 M2 (AC-7): membership and organization roles. The Authority journal is the independent evidence; these are the business timeline.
    public const string OrganizationRoleGranted = "ORGANIZATION_ROLE_GRANTED";
    public const string OrganizationRoleRevoked = "ORGANIZATION_ROLE_REVOKED";
    public const string OrganizationOwnerChangeProposed = "ORGANIZATION_OWNER_CHANGE_PROPOSED";
    public const string MembershipDisabled = "MEMBERSHIP_DISABLED";
    public const string MembershipEnabled = "MEMBERSHIP_ENABLED";
    public const string MembershipRequested = "MEMBERSHIP_REQUESTED";
    public const string MembershipRequestCancelled = "MEMBERSHIP_REQUEST_CANCELLED";
    public const string MembershipRequestReplaced = "MEMBERSHIP_REQUEST_REPLACED";
    public const string UserProfileUpdated = "USER_PROFILE_UPDATED";
    public const string FieldSearchWithdrawn = "FIELD_SEARCH_WITHDRAWN";
    public const string FieldSearchersChanged = "FIELD_SEARCHERS_CHANGED";

    /// <summary>Phase C12 WP1: who may export the form's records changed (counts only; the Authority command is the evidence).</summary>
    public const string RecordExportersChanged = "RECORD_EXPORTERS_CHANGED";

    // Phase C12 WP2/WP3 (WP-0 §3.10): export jobs. Identifiers, counts, codes and digests only (no values, file names or predicates).
    public const string ExportRequested = "EXPORT_REQUESTED";
    public const string ExportRefused = "EXPORT_REFUSED";
    public const string ExportRecordIncluded = "EXPORT_RECORD_INCLUDED";
    public const string ExportGenerated = "EXPORT_GENERATED";
    public const string ExportInvalidated = "EXPORT_INVALIDATED";
    public const string ExportCancelled = "EXPORT_CANCELLED";
    public const string ExportFailed = "EXPORT_FAILED";
    public const string ExportDownloadStarted = "EXPORT_DOWNLOAD_STARTED";
    public const string ExportDownloaded = "EXPORT_DOWNLOADED";
    public const string ExportDownloadFailed = "EXPORT_DOWNLOAD_FAILED";
    public const string ExportExpired = "EXPORT_EXPIRED";

    // Phase C17 (OD-AI-15): data-governance grants of the governance export intents. Identifiers and codes only (never the reason text).
    public const string DataGovernanceGrantRequested = "DATA_GOVERNANCE_GRANT_REQUESTED";
    public const string DataGovernanceGrantApproved = "DATA_GOVERNANCE_GRANT_APPROVED";
    public const string DataGovernanceGrantTargetApproved = "DATA_GOVERNANCE_GRANT_TARGET_APPROVED";
    public const string DataGovernanceGrantRejected = "DATA_GOVERNANCE_GRANT_REJECTED";
    public const string DataGovernanceGrantWithdrawn = "DATA_GOVERNANCE_GRANT_WITHDRAWN";
    public const string DataGovernanceGrantRevoked = "DATA_GOVERNANCE_GRANT_REVOKED";
    /// <summary>Phase C13 (OD-C13-2 A): who may import records into the form changed (counts only; the Authority command is the evidence).</summary>
    public const string RecordImportersChanged = "RECORD_IMPORTERS_CHANGED";

    // Phase C13 WP2/WP3 (WP-0 §3.12): import jobs. Identifiers, counts, codes and digests only (no values, headers or file names).
    public const string ImportSubmitted = "IMPORT_SUBMITTED";
    public const string ImportSourceUploaded = "IMPORT_SOURCE_UPLOADED";
    public const string ImportSourceRejected = "IMPORT_SOURCE_REJECTED";
    public const string ImportDryRunCompleted = "IMPORT_DRY_RUN_COMPLETED";
    public const string ImportDuplicatesResolved = "IMPORT_DUPLICATES_RESOLVED";
    public const string ImportApproved = "IMPORT_APPROVED";
    public const string ImportSessionRebound = "IMPORT_SESSION_REBOUND";
    public const string ImportResumed = "IMPORT_RESUMED";
    public const string ImportRetried = "IMPORT_RETRIED";
    public const string ImportPaused = "IMPORT_PAUSED";
    public const string ImportStale = "IMPORT_STALE";
    public const string ImportDocumentRejected = "IMPORT_DOCUMENT_REJECTED";
    public const string ImportCompleted = "IMPORT_COMPLETED";
    public const string ImportPartiallyCompleted = "IMPORT_PARTIALLY_COMPLETED";
    public const string ImportFailed = "IMPORT_FAILED";
    public const string ImportCancelled = "IMPORT_CANCELLED";
    public const string ImportQuarantined = "IMPORT_QUARANTINED";
    public const string ImportExpired = "IMPORT_EXPIRED";
    public const string ImportArtifactsErased = "IMPORT_ARTIFACTS_ERASED";

    /// <summary>WP-0 §3.14: a job that ended without readable Authority evidence had its outcomes and counts derived from that evidence later.</summary>
    public const string ImportOutcomesReconciled = "IMPORT_OUTCOMES_RECONCILED";
    /// <summary>C-221: an ended import's outcomes or duplicate ledger stay unreconciled (escalation schedule) or its reconciliation stopped.</summary>
    public const string ImportReconciliationUnresolved = "IMPORT_RECONCILIATION_UNRESOLVED";

    /// <summary>Phase C16 (R4, R14): a Security Administrator or Organization Owner requested, decided or withdrew a two-person import operator approval.</summary>
    public const string ImportOperatorApprovalRequested = "IMPORT_OPERATOR_APPROVAL_REQUESTED";
    public const string ImportOperatorApprovalApproved = "IMPORT_OPERATOR_APPROVAL_APPROVED";
    public const string ImportOperatorApprovalRejected = "IMPORT_OPERATOR_APPROVAL_REJECTED";
    public const string ImportOperatorApprovalWithdrawn = "IMPORT_OPERATOR_APPROVAL_WITHDRAWN";

    /// <summary>Phase C16 (R4): an approved operator release of an ended import's held source keys was executed from the Authority's evidence.</summary>
    public const string ImportSourceKeysReleased = "IMPORT_SOURCE_KEYS_RELEASED";

    /// <summary>Phase C16 (R14): an approved rotation created the organization's next duplicate-ledger MAC key version (versions only, never key material).</summary>
    public const string ImportMacKeyRotated = "IMPORT_MAC_KEY_ROTATED";

    /// <summary>Phase C16 (OD-AI-10): the Authority abandoned a record registration that never received accepted content.</summary>
    public const string RecordRegistrationAbandoned = "RECORD_REGISTRATION_ABANDONED";
    public const string ImportReportDownloaded = "IMPORT_REPORT_DOWNLOADED";

    // Phase C17 (OD-AI-15/16): migration imports. Identifiers, counts, codes and digests only (no values, claims or file names).
    public const string MigrationImportSubmitted = "MIGRATION_IMPORT_SUBMITTED";
    public const string MigrationImportVerified = "MIGRATION_IMPORT_VERIFIED";
    public const string MigrationImportMappingApproved = "MIGRATION_IMPORT_MAPPING_APPROVED";
    public const string MigrationImportCompleted = "MIGRATION_IMPORT_COMPLETED";
    public const string MigrationImportPartiallyCompleted = "MIGRATION_IMPORT_PARTIALLY_COMPLETED";
    public const string MigrationImportFailed = "MIGRATION_IMPORT_FAILED";
    public const string MigrationImportCancelled = "MIGRATION_IMPORT_CANCELLED";

    /// <summary>Content revisions committed by a migration import through the normal path; the original actor and time are provenance only.</summary>
    public const string RecordRevisionImported = "RECORD_REVISION_IMPORTED";
    public const string FormVersionAuthorityRegistered = "FORM_VERSION_AUTHORITY_REGISTERED";
    public const string FormVersionAuthorityRegistrationFailed = "FORM_VERSION_AUTHORITY_REGISTRATION_FAILED";

    /// <summary>C-188 BF-1: a publication staged with the Authority was withdrawn because the business never committed it.</summary>
    public const string FormVersionAuthorityPublicationAbandoned = "FORM_VERSION_AUTHORITY_PUBLICATION_ABANDONED";

    // Phase C8 M1 (F-C7-03 and D8-8): organization logo and display-only team rename.
    public const string OrganizationLogoUploaded = "ORGANIZATION_LOGO_UPLOADED";
    public const string OrganizationLogoReplaced = "ORGANIZATION_LOGO_REPLACED";
    public const string TeamRenamed = "TEAM_RENAMED";

    // Phase C8 M3: regional defaults and personal presentation preferences (never authorization, encryption or stored data).
    public const string OrganizationSettingsUpdated = "ORGANIZATION_SETTINGS_UPDATED";
    public const string UserPreferencesUpdated = "USER_PREFERENCES_UPDATED";

    // Phase C16 (OD-AI-9, PG-067): retention policies, legal holds and the two-person purge workflow. Categories, ids, counts and states only;
    // hold, proposal and decision reasons are administrative text and are withheld from the audit metadata; never record values.
    public const string RetentionPolicyUpdated = "RETENTION_POLICY_UPDATED";
    public const string LegalHoldPlaced = "LEGAL_HOLD_PLACED";
    public const string LegalHoldReleased = "LEGAL_HOLD_RELEASED";
    public const string RetentionPurgeProposed = "RETENTION_PURGE_PROPOSED";
    public const string RetentionPurgeApproved = "RETENTION_PURGE_APPROVED";
    public const string RetentionPurgeRejected = "RETENTION_PURGE_REJECTED";
    public const string RetentionPurgeWithdrawn = "RETENTION_PURGE_WITHDRAWN";
    public const string RetentionPurgeCompleted = "RETENTION_PURGE_COMPLETED";

    // Phase C14b (WP-0 §3.8): organization catalogue availability, list defaults, list dependencies and affinity overrides (OrganizationOwner
    // commands, Authority-anchored). Codes, ids, counts and head revisions only; the owner's reason text is withheld; never record values.
    // Refused changes are recorded with the same action and a refusal outcome.
    public const string OrganizationCatalogOptionDisabled = "ORGANIZATION_CATALOG_OPTION_DISABLED";
    public const string OrganizationCatalogOptionEnabled = "ORGANIZATION_CATALOG_OPTION_ENABLED";
    public const string OrganizationOptionPolicyUpdated = "ORGANIZATION_OPTION_POLICY_UPDATED";
    public const string OrganizationListDefaultChanged = "ORGANIZATION_LIST_DEFAULT_CHANGED";
    public const string OrganizationListDependencyUpdated = "ORGANIZATION_LIST_DEPENDENCY_UPDATED";
    public const string OrganizationOptionAffinityUpdated = "ORGANIZATION_OPTION_AFFINITY_UPDATED";

    // Phase C8 (C8-M1-01, D8-17): reconciler failures and operator actions. Service actor; the initiator is in metadata only.
    public const string TeamMembershipReconciliationFailed = "TEAM_MEMBERSHIP_RECONCILIATION_FAILED";
    public const string TeamMembershipProjectionDrift = "TEAM_MEMBERSHIP_PROJECTION_DRIFT";
    public const string TeamMembershipOperationRechecked = "TEAM_MEMBERSHIP_OPERATION_RECHECKED";
    public const string TeamMembershipOperationReviewed = "TEAM_MEMBERSHIP_OPERATION_REVIEWED";

    // Security monitoring (PG-056): incident triage store. Detection is recorded with the observing request's actor;
    // investigation changes with the investigator. Never record content, values, file names or keys.
    public const string SecurityIncidentDetected = "SECURITY_INCIDENT_DETECTED";
    public const string SecurityIncidentViewed = "SECURITY_INCIDENT_VIEWED";
    public const string SecurityIncidentStatusChanged = "SECURITY_INCIDENT_STATUS_CHANGED";
    public const string SecurityIncidentAssigned = "SECURITY_INCIDENT_ASSIGNED";
    public const string SecurityIncidentNoteAdded = "SECURITY_INCIDENT_NOTE_ADDED";

    // E0-4: an encrypted field value or document could not be decrypted (authentication failure, key mismatch or key
    // unavailability); the request failed closed. Reason code and identifiers only — never plaintext, keys, wrapped keys or ciphertext.
    public const string DecryptionFailed = "DECRYPTION_FAILED";

    // C8 M4-2 (AC-8.3, PG-054/PG-055): business-reported delivery outcome of an audit read the Authority authorized and recorded
    // (AuditAccessAuthorized). Metadata: deliveryOutcome, Authority journal revision, access kind and filter digest only.
    public const string AuditEventsViewed = "AUDIT_EVENTS_VIEWED";
    public const string AuditEventViewed = "AUDIT_EVENT_VIEWED";

    // C10 review N-3 (CLAUDE.md §4D: read operations are captured and access to audit is itself audited): a record's ownership history
    // (owner or Security Auditor) and a member's owned-record listing (Security Administrator) were served. Identifiers and counts only.
    public const string RecordOwnershipHistoryViewed = "RECORD_OWNERSHIP_HISTORY_VIEWED";
    public const string MemberOwnedRecordsViewed = "MEMBER_OWNED_RECORDS_VIEWED";
}

/// <summary>
/// Queryable local audit projection (ADR-SEC-2026-10-16-01: a projection, not the trusted journal). Append-only for the
/// runtime role; never carries protected values, secrets or search terms.
/// </summary>
public sealed class AuditEvent
{
    public Guid AuditEventId { get; set; }

    public Guid TenantId { get; set; }

    public long AuditSequence { get; set; }

    public DateTimeOffset EventOccurredOn { get; set; }

    public string EventCategory { get; set; } = string.Empty;

    public string EventAction { get; set; } = string.Empty;

    public string EventOutcome { get; set; } = "Success";

    public Guid? ActorUserId { get; set; }

    public string ActorType { get; set; } = "User";

    public Guid? FormDefinitionId { get; set; }

    public Guid? FormRecordId { get; set; }

    public Guid? FieldDefinitionId { get; set; }

    public Guid? FileAttachmentId { get; set; }

    public string? TargetEntityType { get; set; }

    public Guid? TargetEntityId { get; set; }

    public Guid CorrelationIdentifier { get; set; }

    public string EventDescription { get; set; } = string.Empty;

    public string EventMetadataJson { get; set; } = "{}";

    public int EventSchemaVersion { get; set; } = 1;
}
