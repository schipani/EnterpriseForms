/**
 * Generated contract types for the business API plus a typed client whose only transport is the app-shell request
 * coordinator (packages/work-queue, ADR-PB-006/007). No raw fetch lives here.
 */
import type { ApiOperation, IRequestCoordinator, OperationLane } from "@enterpriseforms/work-queue";
import type { components } from "./generated/enterprise-forms-v1";

export type { components as EnterpriseFormsV1Components, paths as EnterpriseFormsV1Paths } from "./generated/enterprise-forms-v1";

export const API_V1_PREFIX = "/api/v1" as const;

/** My Records query (C-29). `continuationToken` is an opaque cursor from a previous page of the same filters and sort. */
export type RecordListQuery = {
  formDefinitionId?: string;
  recordStatus?: string;
  includeChildren?: boolean;
  includeArchived?: boolean;
  /** Exact record id or short reference (REC-XXXXXXXX); combined with the other filters. */
  q?: string;
  sortBy?: "modifiedOn" | "createdOn" | "formName" | "recordStatus";
  sortDirection?: "asc" | "desc";
  pageSize?: number;
  continuationToken?: string;
};

type S = components["schemas"];

export type SessionResponse = S["SessionResponse"];
export type BootstrapResponse = S["BootstrapResponse"];
export type BrandingResponse = S["BrandingResponse"];
export type FormNameTranslationsResponse = S["FormNameTranslationsResponse"];
export type ReplaceFormNameTranslationsRequest = S["ReplaceFormNameTranslationsRequest"];
export type UpdateBrandingRequest = S["UpdateBrandingRequest"];
export type UiPreferenceResponse = S["UiPreferenceResponse"];
export type UpdateUiPreferenceRequest = S["UpdateUiPreferenceRequest"];
export type OrganizationSettingsResponse = S["OrganizationSettingsResponse"];
export type UpdateOrganizationSettingsRequest = S["UpdateOrganizationSettingsRequest"];
/** Phase C16 (PG-067): retention, legal holds and the two-person purge workflow. */
export type RetentionOverviewResponse = S["RetentionOverviewResponse"];
export type RetentionPolicyResponse = S["RetentionPolicyResponse"];
export type LegalHoldResponse = S["LegalHoldResponse"];
export type RetentionPurgeProposalResponse = S["RetentionPurgeProposalResponse"];
export type RetentionPurgeRunResponse = S["RetentionPurgeRunResponse"];
export type RetentionRunReportResponse = S["RetentionRunReportResponse"];
export type RetentionAuthorityScopeResponse = S["RetentionAuthorityScopeResponse"];
export type RetentionEligibilityResponse = S["RetentionEligibilityResponse"];
export type UpdateRetentionPolicyRequest = S["UpdateRetentionPolicyRequest"];
export type PlaceLegalHoldRequest = S["PlaceLegalHoldRequest"];
export type ReleaseLegalHoldRequest = S["ReleaseLegalHoldRequest"];
export type RetentionEligibilityRequest = S["RetentionEligibilityRequest"];
export type ProposeRetentionPurgeRequest = S["ProposeRetentionPurgeRequest"];
export type DecideRetentionPurgeRequest = S["DecideRetentionPurgeRequest"];
// C17: organization offboarding, migration imports and data-governance grants.
export type OrganizationOffboardingCaseResponse = S["OrganizationOffboardingCaseResponse"];
export type OrganizationOffboardingStatusResponse = S["OrganizationOffboardingStatusResponse"];
export type OrganizationOffboardingReceiptClassResponse = S["OrganizationOffboardingReceiptClassResponse"];
export type OrganizationOffboardingReceiptResponse = S["OrganizationOffboardingReceiptResponse"];
export type OrganizationOffboardingAttestationResponse = S["OrganizationOffboardingAttestationResponse"];
export type RequestOrganizationOffboardingRequest = S["RequestOrganizationOffboardingRequest"];
export type WithdrawOrganizationOffboardingRequest = S["WithdrawOrganizationOffboardingRequest"];
export type MigrationImportJobResponse = S["MigrationImportJobResponse"];
export type MigrationImportJobPageResponse = S["MigrationImportJobPageResponse"];
export type MigrationImportIssueResponse = S["MigrationImportIssueResponse"];
export type MigrationIdentityClaimResponse = S["MigrationIdentityClaimResponse"];
export type MigrationIdentityMappingResponse = S["MigrationIdentityMappingResponse"];
export type MigrationIdentityMappingEntry = S["MigrationIdentityMappingEntry"];
export type UpdateMigrationIdentityMappingRequest = S["UpdateMigrationIdentityMappingRequest"];
export type ApproveMigrationImportRequest = S["ApproveMigrationImportRequest"];
export type CompleteMigrationPackageRequest = S["CompleteMigrationPackageRequest"];
export type DataGovernanceGrantResponse = S["DataGovernanceGrantResponse"];
export type DataGovernanceGrantListResponse = S["DataGovernanceGrantListResponse"];
export type CreateDataGovernanceGrantRequest = S["CreateDataGovernanceGrantRequest"];
export type DecideDataGovernanceGrantRequest = S["DecideDataGovernanceGrantRequest"];
export type UserPreferencesResponse = S["UserPreferencesResponse"];
export type UpdateUserPreferencesRequest = S["UpdateUserPreferencesRequest"];
export type CountryCatalogResponse = S["CountryCatalogResponse"];
export type TimeZoneCatalogResponse = S["TimeZoneCatalogResponse"];
export type TimeZoneCatalogEntry = S["TimeZoneCatalogEntry"];
export type LanguageCatalogResponse = S["LanguageCatalogResponse"];
export type DateFormatCatalogResponse = S["DateFormatCatalogResponse"];
export type NumberFormatCatalogResponse = S["NumberFormatCatalogResponse"];
/** Phase C14b: one effective option of a picker lookup and a page of them (WP-0 §3.5). */
export type CatalogOptionResponse = S["CatalogOptionResponse"];
export type CatalogOptionsResponse = S["CatalogOptionsResponse"];
/** Phase C14b: the query of every picker lookup (`includeUnavailable` only for record search pickers, OD-C14b-5). */
export type CatalogLookupQuery = { languageCode?: string | undefined; includeUnavailable?: boolean | undefined; cursor?: string | undefined; pageSize?: number | undefined };
export type DevelopmentPersonaResponse = S["DevelopmentPersonaResponse"];
export type DashboardResponse = S["DashboardResponse"];
export type DashboardCountResponse = S["DashboardCountResponse"];
export type DashboardRecordStatisticsResponse = S["DashboardRecordStatisticsResponse"];
export type DashboardUploadStatisticsResponse = S["DashboardUploadStatisticsResponse"];
export type DashboardUploadPageResponse = S["DashboardUploadPageResponse"];
export type DashboardUploadItemResponse = S["DashboardUploadItemResponse"];
export type DashboardActivityPageResponse = S["DashboardActivityPageResponse"];
export type DashboardFormPageResponse = S["DashboardFormPageResponse"];
export type SecurityIncidentPageResponse = S["SecurityIncidentPageResponse"];
export type SecurityIncidentListItemResponse = S["SecurityIncidentListItemResponse"];
export type SecurityIncidentSummaryResponse = S["SecurityIncidentSummaryResponse"];
export type SecurityIncidentDetailResponse = S["SecurityIncidentDetailResponse"];
export type UpdateSecurityIncidentRequest = S["UpdateSecurityIncidentRequest"];
export type AddSecurityIncidentNoteRequest = S["AddSecurityIncidentNoteRequest"];
export type AuditEventResponse = S["AuditEventResponse"];
export type RecordActivityResponse = S["RecordActivityResponse"];
export type FormDefinitionSummaryResponse = S["FormDefinitionSummaryResponse"];
export type FormDefinitionDetailResponse = S["FormDefinitionDetailResponse"];
export type FieldDefinitionResponse = S["FieldDefinitionResponse"];
export type FieldOptionResponse = S["FieldOptionResponse"];
export type FormVersionResponse = S["FormVersionResponse"];
export type FormAuthorityRegistrationResponse = S["FormAuthorityRegistrationResponse"];
export type FormDraftResponse = S["FormDraftResponse"];
export type RelationshipDefinitionResponse = S["RelationshipDefinitionResponse"];
export type CreateFormDefinitionV2Request = S["CreateFormDefinitionV2Request"];
export type AddFieldDefinitionRequest = S["AddFieldDefinitionRequest"];
export type RenameFormDefinitionRequest = S["RenameFormDefinitionRequest"];
export type ChangeVersionBehaviorRequest = S["ChangeVersionBehaviorRequest"];
export type VersionBehaviorImpactResponse = S["VersionBehaviorImpactResponse"];
export type PublishImpactResponse = S["PublishImpactResponse"];
export type VersionComparisonResponse = S["VersionComparisonResponse"];
export type LayoutComparisonResponse = S["LayoutComparisonResponse"];
export type LayoutChangeResponse = S["LayoutChangeResponse"];
export type LayoutChangeDetailResponse = S["LayoutChangeDetailResponse"];
export type PublishImpactNoticeResponse = S["PublishImpactNoticeResponse"];
/** Phase C9: which published layout a form's records are viewed and edited with. */
export type VersionBehavior = "Historical" | "Latest" | "Hybrid";
/** Phase C9: a record projection read for display (`view`) or for the editor (`edit`). */
export type RecordLayoutPurpose = "view" | "edit";
export type GroupDefinitionResponse = S["GroupDefinitionResponse"];
export type CreateGroupDefinitionRequest = S["CreateGroupDefinitionRequest"];
/** Phase C16: moves a field into or out of a repeating section's group. */
export type ChangeFieldGroupRequest = S["ChangeFieldGroupRequest"];
export type UpdateFieldDefinitionRequest = S["UpdateFieldDefinitionRequest"];
export type FieldProtectionResponse = S["FieldProtectionResponse"];
export type FieldSearchConfigurationResponse = S["FieldSearchConfigurationResponse"];
export type FieldSearchStatusResponse = S["FieldSearchStatusResponse"];
export type ApproveFieldSearchRequest = S["ApproveFieldSearchRequest"];
export type WithdrawFieldSearchRequest = S["WithdrawFieldSearchRequest"];
export type UpdateFieldSearchersRequest = S["UpdateFieldSearchersRequest"];
export type UpdateRecordExportersRequest = S["UpdateRecordExportersRequest"];
export type RecordExportersResponse = S["RecordExportersResponse"];
/** Phase C12 (WP-0 §3.2–§3.9): personal export jobs. Codes are the server's (AuthorizedProjection only; JsonArchive or Csv; Form or RecordList). */
export type ExportScopeRequest = S["ExportScopeRequest"];
export type CreateExportRequest = S["CreateExportRequest"];
export type ExportPreviewResponse = S["ExportPreviewResponse"];
export type ExportPreviewField = S["ExportPreviewField"];
export type ExportJobResponse = S["ExportJobResponse"];
export type ExportJobPageResponse = S["ExportJobPageResponse"];
export type AdvanceExportRequest = S["AdvanceExportRequest"];
export type ExportDownloadAuthorizationResponse = S["ExportDownloadAuthorizationResponse"];
export type ExportManifestSignatureDocument = S["ExportManifestSignatureDocument"];
export type ExportSigningKeysResponse = S["ExportSigningKeysResponse"];
export type ExportSigningKeyResponse = S["ExportSigningKeyResponse"];
export type ExportFormat = "JsonArchive" | "Csv";
export type ExportScopeKind = "Form" | "RecordList";
/** Phase C13 (WP-0 §3.2–§3.12): personal import jobs. Every permission, approval binding, registration and evidence decision is the Authority's. */
export type CreateImportRequest = S["CreateImportRequest"];
export type ImportJobResponse = S["ImportJobResponse"];
export type ImportJobPageResponse = S["ImportJobPageResponse"];
export type ImportSourceChunkReceiptResponse = S["ImportSourceChunkReceiptResponse"];
export type CompleteImportSourceRequest = S["CompleteImportSourceRequest"];
export type ImportColumnMapping = S["ImportColumnMapping"];
export type ImportParsingPresets = S["ImportParsingPresets"];
export type UpdateImportMappingRequest = S["UpdateImportMappingRequest"];
export type ImportSavedMappingResponse = S["ImportSavedMappingResponse"];
export type ImportDuplicateChoice = S["ImportDuplicateChoice"];
export type ResolveImportDuplicatesRequest = S["ResolveImportDuplicatesRequest"];
export type ApproveImportRequest = S["ApproveImportRequest"];
export type RebindImportRequest = S["RebindImportRequest"];
export type ImportRowIssueResponse = S["ImportRowIssueResponse"];
export type ImportCollisionGroupResponse = S["ImportCollisionGroupResponse"];
export type RecordImportersResponse = S["RecordImportersResponse"];
export type UpdateRecordImportersRequest = S["UpdateRecordImportersRequest"];
/** Server codes (WP-0 §3.1, §3.12). */
export type ImportSourceFormat = "Csv" | "Json" | "JsonArchive";
export type ImportReportKind = "DryRun" | "Execution";
export type FieldSearchAdministrationResponse = S["FieldSearchAdministrationResponse"];
export type FieldSearchAdministrationFormResponse = S["FieldSearchAdministrationFormResponse"];
export type SecurityAdministratorsResponse = S["SecurityAdministratorsResponse"];
export type OwnerRecoveryNoticeResponse = S["OwnerRecoveryNoticeResponse"];
export type OwnerRecoveryNoticeCaseResponse = S["OwnerRecoveryNoticeCaseResponse"];
export type OwnerRecoveryNoticeSubjectResponse = S["OwnerRecoveryNoticeSubjectResponse"];
export type OwnerRecoveryObjectionRequest = S["OwnerRecoveryObjectionRequest"];
export type OwnerRecoveryObjectionResponse = S["OwnerRecoveryObjectionResponse"];
export type SecurityAdministratorResponse = S["SecurityAdministratorResponse"];
export type AppointSecurityAdministratorRequest = S["AppointSecurityAdministratorRequest"];
export type RemoveSecurityAdministratorRequest = S["RemoveSecurityAdministratorRequest"];
export type AppointSecurityAuditorRequest = S["AppointSecurityAuditorRequest"];
export type RemoveSecurityAuditorRequest = S["RemoveSecurityAuditorRequest"];
export type SecurityAuditorReasonCodesResponse = S["SecurityAuditorReasonCodesResponse"];
export type SecurityAuditorReasonCodeResponse = S["SecurityAuditorReasonCodeResponse"];
export type StrengthenFieldProtectionRequest = S["StrengthenFieldProtectionRequest"];
export type FieldProtectionMigrationResponse = S["FieldProtectionMigrationResponse"];
export type FieldProtectionVerificationResponse = S["FieldProtectionVerificationResponse"];
export type FieldProtectionReconciliationResponse = S["FieldProtectionReconciliationResponse"];
export type FieldProtectionAttestationResponse = S["FieldProtectionAttestationResponse"];
export type RequestFieldProtectionReconciliationRequest = S["RequestFieldProtectionReconciliationRequest"];
export type RecordLifecycleRequest = S["RecordLifecycleRequest"];
export type RecordLifecycleResponse = S["RecordLifecycleResponse"];
export type RecordLifecycleStateResponse = S["RecordLifecycleStateResponse"];
export type RecordLifecycleTransition = "submit" | "reopen" | "archive" | "unarchive";
export type RetryFieldProtectionMigrationRequest = S["RetryFieldProtectionMigrationRequest"];
export type ReclassifyFieldRequest = S["ReclassifyFieldRequest"];
export type DowngradeFieldProtectionRequest = S["DowngradeFieldProtectionRequest"];
export type CancelFieldProtectionDowngradeRequest = S["CancelFieldProtectionDowngradeRequest"];
export type OrganizationSecurityPolicyResponse = S["OrganizationSecurityPolicyResponse"];
export type UpdateOrganizationSecurityPolicyRequest = S["UpdateOrganizationSecurityPolicyRequest"];
export type UpdateFormAccessRequest = S["UpdateFormAccessRequest"];
export type FormAccessResponse = S["FormAccessResponse"];
export type FormAccessSubjectResponse = S["FormAccessSubjectResponse"];
export type DirectoryTeamResponse = S["DirectoryTeamResponse"];
export type OrganizationOverviewResponse = S["OrganizationOverviewResponse"];
export type OrganizationMemberDirectoryResponse = S["OrganizationMemberDirectoryResponse"];
export type OrganizationMemberResponse = S["OrganizationMemberResponse"];
export type TeamDirectoryResponse = S["TeamDirectoryResponse"];
export type TeamSummaryResponse = S["TeamSummaryResponse"];
export type TeamDetailResponse = S["TeamDetailResponse"];
export type TeamMembershipOperationResponse = S["TeamMembershipOperationResponse"];
export type TeamMembershipChangeResponse = S["TeamMembershipChangeResponse"];
export type TeamMemberResponse = S["TeamMemberResponse"];
export type RenameTeamRequest = S["RenameTeamRequest"];
export type CreateTeamRequest = S["CreateTeamRequest"];
export type TeamResponse = S["TeamResponse"];
export type TeamMemberRequest = S["TeamMemberRequest"];
export type UpdateFieldOptionsRequest = S["UpdateFieldOptionsRequest"];
export type FieldOptionChange = S["FieldOptionChange"];
export type OptionListResponse = S["OptionListResponse"];
export type OptionListItemResponse = S["OptionListItemResponse"];
export type CreateOptionListRequest = S["CreateOptionListRequest"];
export type UpdateOptionListRequest = S["UpdateOptionListRequest"];
export type OptionListItemChange = S["OptionListItemChange"];
export type SaveDraftRequest = S["SaveDraftRequest"];
export type PublishFormRequest = S["PublishFormRequest"];
export type RestoreVersionRequest = S["RestoreVersionRequest"];
export type CreateRelationshipDefinitionRequest = S["CreateRelationshipDefinitionRequest"];
export type RecordListResponse = S["RecordListResponse"];
export type FieldSearchCapabilitiesResponse = S["FieldSearchCapabilitiesResponse"];
export type FieldSearchCapabilityField = S["FieldSearchCapabilityField"];
export type FieldSearchNotSearchableField = S["FieldSearchNotSearchableField"];
export type FieldSearchOptionChoice = S["FieldSearchOptionChoice"];
export type FieldSearchCondition = S["FieldSearchCondition"];
export type FieldSearchRequest = S["FieldSearchRequest"];
export type FieldSearchPageRequest = S["FieldSearchPageRequest"];
export type FieldSearchResponse = S["FieldSearchResponse"];
export type RecordListItemResponse = S["RecordListItemResponse"];
export type RecordVersionItemResponse = S["RecordVersionItemResponse"];
export type RecordVersionListResponse = S["RecordVersionListResponse"];
export type RecordVersionViewResponse = S["RecordVersionViewResponse"];
export type RestorePreviewResponse = S["RestorePreviewResponse"];
export type RestoreFieldChangeResponse = S["RestoreFieldChangeResponse"];
export type RestoreSectionChangeResponse = S["RestoreSectionChangeResponse"];
export type RestoreValidationResponse = S["RestoreValidationResponse"];
export type RecordRestoreRequest = S["RecordRestoreRequest"];
export type RestoreSelectionRequest = S["RestoreSelectionRequest"];
export type RestorePreviewRequest = S["RestorePreviewRequest"];
export type RestoreDocumentChangeResponse = S["RestoreDocumentChangeResponse"];
export type RestoreEntryChangeResponse = S["RestoreEntryChangeResponse"];
export type RecordRestoreResponse = S["RecordRestoreResponse"];
export type RecordProjectionResponse = S["RecordProjectionResponse"];
export type FormRecordResponse = S["FormRecordResponse"];
export type FieldValueResponse = S["FieldValueResponse"];
export type CreateFormRecordRequest = S["CreateFormRecordRequest"];
export type UpdateFormRecordRequest = S["UpdateFormRecordRequest"];
export type RecordGroupValuesRequest = S["RecordGroupValuesRequest"];
export type RecordGroupResponse = S["RecordGroupResponse"];
export type CreateChildRecordRequest = S["CreateChildRecordRequest"];
export type ChildRecordListResponse = S["ChildRecordListResponse"];
export type ChildRecordSummaryResponse = S["ChildRecordSummaryResponse"];
export type UnlinkChildRecordRequest = S["UnlinkChildRecordRequest"];
export type CommandStatusResponse = S["CommandStatusResponse"];
export type BeginUploadRequest = S["BeginUploadRequest"];
export type UploadSessionResponse = S["UploadSessionResponse"];
export type UploadChunkReceiptResponse = S["UploadChunkReceiptResponse"];
export type BindUploadContentRequest = S["BindUploadContentRequest"];
export type DocumentSecurityPolicyResponse = S["DocumentSecurityPolicyResponse"];
export type UpdateDocumentSecurityPolicyRequest = S["UpdateDocumentSecurityPolicyRequest"];
export type PreviewDocumentSecurityPolicyImpactRequest = S["PreviewDocumentSecurityPolicyImpactRequest"];
export type DocumentSecurityPolicyImpactResponse = S["DocumentSecurityPolicyImpactResponse"];
export type DocumentSummaryResponse = S["DocumentSummaryResponse"];
export type DocumentDetailResponse = S["DocumentDetailResponse"];
export type DocumentVersionResponse = S["DocumentVersionResponse"];
export type RemoveDocumentRequest = S["RemoveDocumentRequest"];
export type DirectoryUserResponse = S["DirectoryUserResponse"];
export type CreateShareRequest = S["CreateShareRequest"];
export type ShareResponse = S["ShareResponse"];
export type RecordShareListResponse = S["RecordShareListResponse"];
export type ShareDetailsResponse = S["ShareDetailsResponse"];
export type RecordSecurityHistoryResponse = S["RecordSecurityHistoryResponse"];
export type ShareEffectiveScopeResponse = S["ShareEffectiveScopeResponse"];
export type MyAccessResponse = S["MyAccessResponse"];
export type MyAccessEntryResponse = S["MyAccessEntryResponse"];
export type TransferOwnershipRequest = S["TransferOwnershipRequest"];
export type MemberOwnedRecordsResponse = S["MemberOwnedRecordsResponse"];
export type ReassignRecordsRequest = S["ReassignRecordsRequest"];
export type ReassignRecordsResponse = S["ReassignRecordsResponse"];
export type RecordSecurityHistoryItemResponse = S["RecordSecurityHistoryItemResponse"];
export type UpdateShareRequest = S["UpdateShareRequest"];
export type UpdateShareResponse = S["UpdateShareResponse"];
export type RecordShareSummaryResponse = S["RecordShareSummaryResponse"];
/** Phase C15: a record's access challenge state (Authority-decided) and the challenge commands. */
export type RecordSecurityResponse = S["RecordSecurityResponse"];
export type FormSecurityPolicyResponse = S["FormSecurityPolicyResponse"];
export type OrganizationRecordSecurityPolicyResponse = S["OrganizationRecordSecurityPolicyResponse"];
export type UpdateRecordSecurityPolicyRequest = S["UpdateRecordSecurityPolicyRequest"];
export type RecordChallengeRecoveryRequestItemResponse = S["RecordChallengeRecoveryRequestItemResponse"];
export type RecordChallengeRecoveryRequestSummary = S["RecordChallengeRecoveryRequestSummary"];
export type ConfigureRecordChallengeRequest = S["ConfigureRecordChallengeRequest"];
export type VerifyRecordChallengeRequest = S["VerifyRecordChallengeRequest"];
export type RecordUnlockResponse = S["RecordUnlockResponse"];
export type RevokeRecordUnlocksRequest = S["RevokeRecordUnlocksRequest"];

export type ApiResult<T> = { result: T; etag?: string; status: number };

/** Chart period and the viewer's IANA zone (calendar buckets are computed by the server in that zone). */
export type DashboardPeriodQuery = { periodDays: 7 | 30 | 90; timeZone?: string };

/** Shared shape of the dashboard section queries: every list is paged on the server (default 15 rows, opaque cursor). */
export type DashboardPageQuery = { pageSize?: number; continuationToken?: string };
/** People directory (C8 M2): server-paged, default 15 rows. */
export type OrganizationMemberQuery = {
  q?: string;
  role?: "OrganizationOwner" | "Designer" | "SecurityAdministrator" | "SecurityAuditor" | "None";
  signInStatus?: "SignedIn" | "NotRecorded" | "NeverSignedIn";
  membershipState?: "Enabled" | "Disabled";
  pageSize?: number;
  continuationToken?: string;
};
export type MemberRoleChangeRequest = S["MemberRoleChangeRequest"];
export type MemberCommandRequest = S["MemberCommandRequest"];
export type OwnerProposalRequest = S["OwnerProposalRequest"];
export type CreateMembershipRequestRequest = S["CreateMembershipRequestRequest"];
export type MemberCommandResponse = S["MemberCommandResponse"];
export type OwnerProposalResponse = S["OwnerProposalResponse"];
export type OwnerProposalPageResponse = S["OwnerProposalPageResponse"];
export type MembershipRequestPageResponse = S["MembershipRequestPageResponse"];
export type UserProfileResponse = S["UserProfileResponse"];
export type CancelMembershipRequestRequest = S["CancelMembershipRequestRequest"];
export type ReplaceMembershipRequestRequest = S["ReplaceMembershipRequestRequest"];
export type UpdateUserProfileRequest = S["UpdateUserProfileRequest"];
export type PresenceQueryResponse = S["PresenceQueryResponse"];
export type UserPresenceResponse = S["UserPresenceResponse"];
/** Informational presence of a person; "Unknown" means it could not be determined (never "offline"). */
export type PresenceState = "Available" | "Away" | "Offline" | "Unknown";
/** Approval lists (C8 M2): two independent server-paged lists, default 5 rows, newest first. */
export type ApprovalQuery = { q?: string; status?: "Pending" | "Approved" | "Rejected" | "Expired" | "Cancelled" | "Replaced"; pageSize?: number; continuationToken?: string };
export type MembershipRequestResponse = S["MembershipRequestResponse"];

export type DashboardUploadQuery = DashboardPageQuery & { q?: string; status?: "InProgress" | "Completed" | "Failed" | "Cancelled"; from?: string; before?: string };

export type DashboardActivityQuery = DashboardPageQuery & { category?: string; outcome?: string; from?: string; before?: string };

export type DashboardFormQuery = DashboardPageQuery & { q?: string; access?: "create" | "design"; status?: "published" | "unpublished" };

export type SecurityIncidentQuery = DashboardPageQuery & { q?: string; type?: string; severity?: string; status?: string; from?: string; before?: string; assignedToMe?: boolean };

/** C8 M4-2 audit explorer (PG-054): ids, codes and ISO dates only; `cursor` is the opaque `nextCursor` of the previous page of the same filters. */
export type AuditExplorerQuery = {
  from?: string;
  to?: string;
  actorUserId?: string;
  action?: string;
  category?: string;
  outcome?: string;
  entityType?: string;
  entityId?: string;
  formRecordId?: string;
  correlationId?: string;
  excludeAuditAccess?: boolean;
  pageSize?: number;
  cursor?: string;
};
export type AuditExplorerPageResponse = S["AuditExplorerPageResponse"];
export type AuditExplorerEventResponse = S["AuditExplorerEventResponse"];
export type AuditEventDetailResponse = S["AuditEventDetailResponse"];

/** C8 M4-3 security-command timeline (AC-8.2): one kind code, one state code and ISO dates; `cursor` is the previous page's `nextCursor`. */
export type SecurityCommandTimelineQuery = { kind?: string; state?: string; from?: string; to?: string; pageSize?: number; cursor?: string };
export type SecurityCommandTimelinePageResponse = S["SecurityCommandTimelinePageResponse"];
export type SecurityCommandTimelineItemResponse = S["SecurityCommandTimelineItemResponse"];
export type SecurityCommandTimelineDetailResponse = S["SecurityCommandTimelineDetailResponse"];

/** C8 M4-4 Security Home (PG-052; AC-8.4, AC-8.5): one section per request, each authorized by the Authority on its own. */
export type SecurityOverviewSection = "gate" | "commands" | "archive" | "coverage";
export type SecurityOverviewSectionResponse = S["SecurityOverviewSectionResponse"];
export type SecurityOverviewGateResponse = S["SecurityOverviewGateResponse"];
export type SecurityOverviewCommandsResponse = S["SecurityOverviewCommandsResponse"];
export type SecurityOverviewCommandResponse = S["SecurityOverviewCommandResponse"];
export type SecurityOverviewArchiveResponse = S["SecurityOverviewArchiveResponse"];
export type SecurityOverviewArchiveStreamResponse = S["SecurityOverviewArchiveStreamResponse"];
export type SecurityCoverageResponse = S["SecurityCoverageResponse"];
export type SecurityCoverageDecisionResponse = S["SecurityCoverageDecisionResponse"];
export type SecurityCoverageAttestationResponse = S["SecurityCoverageAttestationResponse"];
export type AuditMetadataItemResponse = S["AuditMetadataItemResponse"];
export type AuditWithheldMetadataResponse = S["AuditWithheldMetadataResponse"];
export type SubmitAccessRequestRequest = S["SubmitAccessRequestRequest"];
export type AccessRequestResponse = S["AccessRequestResponse"];
export type AccessRequestPageResponse = S["AccessRequestPageResponse"];
export type ApproveAccessRequestRequest = S["ApproveAccessRequestRequest"];
export type ApproveAccessRequestResponse = S["ApproveAccessRequestResponse"];
export type NotificationResponse = S["NotificationResponse"];
export type NotificationPageResponse = S["NotificationPageResponse"];
export type NotificationUnreadCountResponse = S["NotificationUnreadCountResponse"];
export type WelcomeStateResponse = S["WelcomeStateResponse"];

/**
 * C11 (C-204, WP-0 Section 3.1.1): the closed allowlist of access-request reason codes. The API carries only the code; the sharing
 * feature renders each reason from its catalog (C14: no English display text here).
 */
export const ACCESS_REQUEST_REASONS = [
  { code: "AdditionalFieldsOrDocuments" },
  { code: "EditingRequired" },
  { code: "SharingRequired" },
  { code: "AccessExpiring" },
  { code: "DirectAccessRequired" },
  { code: "OtherBusinessNeed" },
] as const;

function idempotencyKey(): string {
  return typeof crypto !== "undefined" && "randomUUID" in crypto ? crypto.randomUUID() : `${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

/** Typed operations over the coordinator. Every call names a registered endpoint key and a lane; nothing else can reach the network. */
export function createApiClient(coordinator: IRequestCoordinator) {
  const read = <T>(endpointKey: string, pathParams?: Record<string, string>, query?: Record<string, string | number | boolean | undefined>, lane: OperationLane = "interactive-read", signal?: AbortSignal) =>
    coordinator.execute<T>({ lane, method: "GET", endpointKey, ...(pathParams ? { pathParams } : {}), ...(query ? { query } : {}) }, signal);
  const write = <T>(method: "POST" | "PUT" | "PATCH" | "DELETE", endpointKey: string, pathParams: Record<string, string> | undefined, payload: unknown, options: { idempotent?: boolean; idempotencyKey?: string; resourceKey?: string; expectedRevision?: string; lane?: OperationLane; responseKind?: "json" | "none"; query?: ApiOperation["query"] } = {}) =>
    coordinator.execute<T>({
      lane: options.lane ?? "interactive-write",
      method,
      endpointKey,
      ...(pathParams ? { pathParams } : {}),
      ...(options.query ? { query: options.query } : {}),
      ...(payload !== undefined ? { payload } : {}),
      ...(options.idempotent ? { idempotencyKey: options.idempotencyKey ?? idempotencyKey() } : {}),
      ...(options.resourceKey ? { resourceKey: options.resourceKey } : {}),
      ...(options.expectedRevision ? { expectedRevision: options.expectedRevision } : {}),
      ...(options.responseKind ? { responseKind: options.responseKind } : {}),
    });

  return {
    session: {
      get: (signal?: AbortSignal) => read<SessionResponse>("session.get", undefined, undefined, "security", signal),
      personas: () => read<DevelopmentPersonaResponse[]>("session.personas", undefined, undefined, "security"),
      developmentLogin: (personaKey: string) => write<SessionResponse>("POST", "session.developmentLogin", undefined, { personaKey }, { lane: "security" }),
      logout: () => write<void>("POST", "session.logout", undefined, undefined, { lane: "security", responseKind: "none" }),
      bootstrap: (signal?: AbortSignal) => read<BootstrapResponse>("bootstrap.get", undefined, undefined, "security", signal),
    },
    dashboard: {
      get: (signal?: AbortSignal) => read<DashboardResponse>("dashboard.get", undefined, undefined, "interactive-read", signal),
      count: (widgetIdentifier: string, signal?: AbortSignal) => read<DashboardCountResponse>("dashboard.count", { widgetIdentifier }, undefined, "background-read", signal),
      recordStatistics: (query: DashboardPeriodQuery, signal?: AbortSignal) => read<DashboardRecordStatisticsResponse>("dashboard.recordStatistics", undefined, query, "interactive-read", signal),
      uploadStatistics: (query: DashboardPeriodQuery, signal?: AbortSignal) => read<DashboardUploadStatisticsResponse>("dashboard.uploadStatistics", undefined, query, "interactive-read", signal),
      uploads: (query: DashboardUploadQuery, signal?: AbortSignal) => read<DashboardUploadPageResponse>("dashboard.uploads", undefined, query, "interactive-read", signal),
      activity: (query: DashboardActivityQuery, signal?: AbortSignal) => read<DashboardActivityPageResponse>("dashboard.activity", undefined, query, "interactive-read", signal),
      forms: (query: DashboardFormQuery, signal?: AbortSignal) => read<DashboardFormPageResponse>("dashboard.forms", undefined, query, "interactive-read", signal),
    },
    security: {
      incidents: (query: SecurityIncidentQuery, signal?: AbortSignal) => read<SecurityIncidentPageResponse>("security.incidents", undefined, query, "interactive-read", signal),
      incidentSummary: (query: DashboardPeriodQuery, signal?: AbortSignal) => read<SecurityIncidentSummaryResponse>("security.incidentSummary", undefined, query, "interactive-read", signal),
      incident: (securityIncidentId: string, signal?: AbortSignal) => read<SecurityIncidentDetailResponse>("security.incident", { securityIncidentId }, undefined, "interactive-read", signal),
      updateIncident: (securityIncidentId: string, request: UpdateSecurityIncidentRequest) => write<SecurityIncidentDetailResponse>("PATCH", "security.updateIncident", { securityIncidentId }, request, { lane: "security", resourceKey: `security-incident:${securityIncidentId}` }),
      addIncidentNote: (securityIncidentId: string, request: AddSecurityIncidentNoteRequest) => write<SecurityIncidentDetailResponse>("POST", "security.addIncidentNote", { securityIncidentId }, request, { lane: "security", resourceKey: `security-incident:${securityIncidentId}` }),
      /** C8 M4-4: one Security Home section (gate, commands, archive, coverage); authorized from the Authority's committed state, so it answers while the gate is closed. */
      overview: (section: SecurityOverviewSection, signal?: AbortSignal) => read<SecurityOverviewSectionResponse>("security.overview", { section }, undefined, "interactive-read", signal),
    },
    audit: {
      mine: (limit = 25, signal?: AbortSignal) => read<AuditEventResponse[]>("audit.mine", undefined, { limit }, "background-read", signal),
      record: (formRecordId: string, signal?: AbortSignal) => read<RecordActivityResponse>("audit.record", { formRecordId }, undefined, "interactive-read", signal),
      /** PG-054: every page is authorized and recorded by the Authority (Security Auditors only). */
      events: (query: AuditExplorerQuery, signal?: AbortSignal) => read<AuditExplorerPageResponse>("audit.events", undefined, query, "interactive-read", signal),
      /** PG-055: one event, redacted by the server's catalog. */
      event: (auditEventId: string, signal?: AbortSignal) => read<AuditEventDetailResponse>("audit.event", { auditEventId }, undefined, "interactive-read", signal),
      /** AC-8.2: read and served by the Authority after it recorded the access (Security Auditors only). */
      securityCommands: (query: SecurityCommandTimelineQuery, signal?: AbortSignal) =>
        read<SecurityCommandTimelinePageResponse>("audit.securityCommands", undefined, query, "interactive-read", signal),
    },
    forms: {
      list: (signal?: AbortSignal) => read<FormDefinitionSummaryResponse[]>("forms.list", undefined, undefined, "interactive-read", signal),
      get: (formDefinitionId: string, signal?: AbortSignal) => read<FormDefinitionDetailResponse>("forms.get", { formDefinitionId }, undefined, "interactive-read", signal),
      create: (request: CreateFormDefinitionV2Request) => write<FormDefinitionDetailResponse>("POST", "forms.create", undefined, request, { idempotent: true }),
      rename: (formDefinitionId: string, request: RenameFormDefinitionRequest) => write<FormDefinitionDetailResponse>("PATCH", "forms.rename", { formDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      /** Phase C9: sets the form's version behaviour (audited; optimistic on the form revision; no record or version changes). */
      changeVersionBehavior: (formDefinitionId: string, request: ChangeVersionBehaviorRequest) => write<FormDefinitionDetailResponse>("PUT", "forms.changeVersionBehavior", { formDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      /** Phase C9: approximate impact of switching to `target`, over the records the caller can discover only. */
      versionBehaviorImpact: (formDefinitionId: string, target: VersionBehavior, signal?: AbortSignal) => read<VersionBehaviorImpactResponse>("forms.versionBehaviorImpact", { formDefinitionId }, { target }, "interactive-read", signal),
      addField: (formDefinitionId: string, request: AddFieldDefinitionRequest) => write<FieldDefinitionResponse>("POST", "forms.addField", { formDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      createGroup: (formDefinitionId: string, request: CreateGroupDefinitionRequest) => write<GroupDefinitionResponse>("POST", "forms.createGroup", { formDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      /** Phase C16: refused while the field holds any value or is in a published version (FIELD_SCOPE_CHANGE_REFUSED). */
      changeFieldGroup: (formDefinitionId: string, fieldDefinitionId: string, request: ChangeFieldGroupRequest) => write<FieldDefinitionResponse>("PUT", "forms.changeFieldGroup", { formDefinitionId, fieldDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      updateField: (formDefinitionId: string, fieldDefinitionId: string, request: UpdateFieldDefinitionRequest) => write<FieldDefinitionResponse>("PATCH", "forms.updateField", { formDefinitionId, fieldDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      protection: (formDefinitionId: string, fieldDefinitionId: string, signal?: AbortSignal) => read<FieldProtectionResponse>("forms.protection", { formDefinitionId, fieldDefinitionId }, undefined, "interactive-read", signal),
      strengthenProtection: (formDefinitionId: string, fieldDefinitionId: string, request: StrengthenFieldProtectionRequest) => write<FieldProtectionResponse>("POST", "forms.strengthenProtection", { formDefinitionId, fieldDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      retryProtectionMigration: (formDefinitionId: string, fieldDefinitionId: string, request: RetryFieldProtectionMigrationRequest) => write<FieldProtectionResponse>("POST", "forms.retryProtectionMigration", { formDefinitionId, fieldDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      requestProtectionReconciliation: (formDefinitionId: string, fieldDefinitionId: string, request: RequestFieldProtectionReconciliationRequest) => write<FieldProtectionResponse>("POST", "forms.requestProtectionReconciliation", { formDefinitionId, fieldDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      reclassifyField: (formDefinitionId: string, fieldDefinitionId: string, request: ReclassifyFieldRequest) => write<FieldProtectionResponse>("POST", "forms.reclassifyField", { formDefinitionId, fieldDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      fieldSearch: (formDefinitionId: string, signal?: AbortSignal) => read<FieldSearchConfigurationResponse>("forms.fieldSearch", { formDefinitionId }, undefined, "interactive-read", signal),
      approveFieldSearch: (formDefinitionId: string, fieldDefinitionId: string, request: ApproveFieldSearchRequest) => write<FieldSearchConfigurationResponse>("POST", "forms.approveFieldSearch", { formDefinitionId, fieldDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      withdrawFieldSearch: (formDefinitionId: string, fieldDefinitionId: string, request: WithdrawFieldSearchRequest) => write<FieldSearchConfigurationResponse>("POST", "forms.withdrawFieldSearch", { formDefinitionId, fieldDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      updateFieldSearchers: (formDefinitionId: string, request: UpdateFieldSearchersRequest) => write<void>("PUT", "forms.updateFieldSearchers", { formDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      /** Phase C12 (OD-C12-3): grants or revokes record_exporter for users only (Security Administrators, step-up; self-grant refused by the Authority). */
      recordExporters: (formDefinitionId: string, signal?: AbortSignal) => read<RecordExportersResponse>("forms.recordExporters", { formDefinitionId }, undefined, "interactive-read", signal),
      updateRecordExporters: (formDefinitionId: string, request: UpdateRecordExportersRequest) => write<void>("PUT", "forms.updateRecordExporters", { formDefinitionId }, request, { lane: "security", resourceKey: `form:${formDefinitionId}`, responseKind: "none" }),
      /** Phase C13 (OD-C13-2 A): grants or revokes record_importer for users only (Security Administrators, step-up; self-grant refused by the Authority). */
      recordImporters: (formDefinitionId: string, signal?: AbortSignal) => read<RecordImportersResponse>("forms.recordImporters", { formDefinitionId }, undefined, "interactive-read", signal),
      updateRecordImporters: (formDefinitionId: string, request: UpdateRecordImportersRequest) => write<void>("PUT", "forms.updateRecordImporters", { formDefinitionId }, request, { lane: "security", resourceKey: `form:${formDefinitionId}`, responseKind: "none" }),
      downgradeProtection: (formDefinitionId: string, fieldDefinitionId: string, request: DowngradeFieldProtectionRequest) => write<FieldProtectionResponse>("POST", "forms.downgradeProtection", { formDefinitionId, fieldDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      cancelProtectionDowngrade: (formDefinitionId: string, fieldDefinitionId: string, request: CancelFieldProtectionDowngradeRequest) => write<FieldProtectionResponse>("POST", "forms.cancelProtectionDowngrade", { formDefinitionId, fieldDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      access: (formDefinitionId: string, signal?: AbortSignal) => read<FormAccessResponse>("forms.access", { formDefinitionId }, undefined, "interactive-read", signal),
      updateAccess: (formDefinitionId: string, request: UpdateFormAccessRequest) => write<FormAccessResponse>("POST", "forms.updateAccess", { formDefinitionId }, request, { idempotent: true, resourceKey: `form-access:${formDefinitionId}` }),
      updateOptions: (formDefinitionId: string, fieldDefinitionId: string, request: UpdateFieldOptionsRequest) => write<FieldDefinitionResponse>("PUT", "forms.updateOptions", { formDefinitionId, fieldDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      syncOptions: (formDefinitionId: string, fieldDefinitionId: string) => write<FieldDefinitionResponse>("POST", "forms.syncOptions", { formDefinitionId, fieldDefinitionId }, {}, { resourceKey: `form:${formDefinitionId}` }),
      saveDraft: (formDefinitionId: string, request: SaveDraftRequest) => write<FormDraftResponse>("PUT", "forms.saveDraft", { formDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      publish: (formDefinitionId: string, request: PublishFormRequest) => write<FormVersionResponse>("POST", "forms.publish", { formDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      restoreDraft: (formDefinitionId: string, request: RestoreVersionRequest) => write<FormDraftResponse>("POST", "forms.restoreDraft", { formDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
      versions: (formDefinitionId: string, signal?: AbortSignal) => read<FormVersionResponse[]>("forms.versions", { formDefinitionId }, undefined, "interactive-read", signal),
      /** Phase C9 M2: what publishing the draft at this revision would change (read-only). */
      publishImpact: (formDefinitionId: string, expectedDraftRevision: number, signal?: AbortSignal) => read<PublishImpactResponse>("forms.publishImpact", { formDefinitionId }, { expectedDraftRevision }, "interactive-read", signal),
      /** C14 WP4b (OD-C14-11 B): the form name/description translations (design authority). */
      nameTranslations: (formDefinitionId: string, signal?: AbortSignal) => read<FormNameTranslationsResponse>("forms.nameTranslations", { formDefinitionId }, undefined, "interactive-read", signal),
      /** Replaces the whole map; `expectedRevision` is the aggregate `nameTranslationsRevision` (If-Match; 412 stale, 428 missing). */
      replaceNameTranslations: (formDefinitionId: string, request: ReplaceFormNameTranslationsRequest, expectedRevision: string) => write<FormNameTranslationsResponse>("PUT", "forms.replaceNameTranslations", { formDefinitionId }, request, { resourceKey: `form-name-translations:${formDefinitionId}`, expectedRevision }),
      /** C-188 BF-1: whether the current published version is registered with the Authority (designers only). */
      authorityRegistration: (formDefinitionId: string, signal?: AbortSignal) => read<FormAuthorityRegistrationResponse>("forms.authorityRegistration", { formDefinitionId }, undefined, "interactive-read", signal),
      /** C-188 BF-1: completes or withdraws a pending registration without publishing again (idempotent, audited). */
      recoverAuthorityRegistration: (formDefinitionId: string) => write<FormAuthorityRegistrationResponse>("POST", "forms.recoverAuthorityRegistration", { formDefinitionId }, {}, { resourceKey: `form:${formDefinitionId}` }),
      /** Phase C9 M2: semantic comparison; `from`/`to` are version ids or "draft". */
      compareVersions: (formDefinitionId: string, from: string, to: string, signal?: AbortSignal) => read<VersionComparisonResponse>("forms.compareVersions", { formDefinitionId }, { from, to }, "interactive-read", signal),
      createRelationship: (formDefinitionId: string, request: CreateRelationshipDefinitionRequest) => write<RelationshipDefinitionResponse>("POST", "forms.createRelationship", { formDefinitionId }, request, { resourceKey: `form:${formDefinitionId}` }),
    },
    optionLists: {
      list: (signal?: AbortSignal) => read<OptionListResponse[]>("optionLists.list", undefined, undefined, "interactive-read", signal),
      create: (request: CreateOptionListRequest) => write<OptionListResponse>("POST", "optionLists.create", undefined, request, { resourceKey: "option-lists" }),
      update: (optionListId: string, request: UpdateOptionListRequest) => write<OptionListResponse>("PUT", "optionLists.update", { optionListId }, request, { resourceKey: `option-list:${optionListId}` }),
    },
    records: {
      list: (query: RecordListQuery, signal?: AbortSignal) => read<RecordListResponse>("records.list", undefined, query, "interactive-read", signal),
      /** Phase C6 M2: accepted versions, oldest first (Authority-listed); `after` continues from a version number. */
      versions: (formRecordId: string, after?: number, signal?: AbortSignal) => read<RecordVersionListResponse>("records.versions", { formRecordId }, after === undefined ? undefined : { after }, "interactive-read", signal),
      /** Phase C6 M2: one earlier version, verified and read-only. */
      version: (formRecordId: string, contentRevision: number, signal?: AbortSignal) => read<RecordVersionViewResponse>("records.version", { formRecordId, contentRevision: String(contentRevision) }, undefined, "interactive-read", signal),
      /** Phase C6 M3: what restoring a version would change (owner only, nothing written). */
      restorePreview: (formRecordId: string, contentRevision: number, signal?: AbortSignal) => read<RestorePreviewResponse>("records.restorePreview", { formRecordId, contentRevision: String(contentRevision) }, undefined, "interactive-read", signal),
      /** Phase C16: the restore preview of a selection (a POST so the selection stays out of URLs; changes nothing, not idempotency-keyed). */
      restorePreviewSelection: (formRecordId: string, contentRevision: number, request: RestorePreviewRequest) => write<RestorePreviewResponse>("POST", "records.restorePreviewSelection", { formRecordId, contentRevision: String(contentRevision) }, request, { lane: "interactive-read" }),
      /** Phase C6 M3: restores a version as a new revision; If-Match carries the reviewed head, retries reuse the idempotency key. */
      restore: (formRecordId: string, contentRevision: number, request: RecordRestoreRequest) => write<RecordRestoreResponse>("POST", "records.restore", { formRecordId, contentRevision: String(contentRevision) }, request, { idempotent: true, resourceKey: `record:${formRecordId}`, expectedRevision: String(request.expectedCurrentContentRevision) }),
      create: (formDefinitionId: string, request: CreateFormRecordRequest) => write<FormRecordResponse>("POST", "records.create", { formDefinitionId }, request, { idempotent: true }),
      /** Phase C9: `purpose` selects the view layout (default) or the edit layout of the form's version behaviour. */
      projection: (formRecordId: string, signal?: AbortSignal, purpose: RecordLayoutPurpose = "view") => read<RecordProjectionResponse>("records.projection", { formRecordId }, purpose === "edit" ? { purpose } : undefined, "interactive-read", signal),
      lifecycle: (transition: RecordLifecycleTransition, formRecordId: string, request: RecordLifecycleRequest) => write<RecordLifecycleResponse>("POST", `records.${transition}`, { formRecordId }, request, { idempotent: true, resourceKey: `record:${formRecordId}`, expectedRevision: String(request.expectedContentRevision) }),
      update: (formRecordId: string, request: UpdateFormRecordRequest) => write<FormRecordResponse>("PATCH", "records.update", { formRecordId }, request, { idempotent: true, resourceKey: `record:${formRecordId}`, expectedRevision: String(request.expectedContentRevision) }),
    },
    search: {
      /** Phase C7: server-authoritative searchable fields and operators for one form (M0: none, trusted search not enabled). */
      capabilities: (formDefinitionId: string, signal?: AbortSignal) => read<FieldSearchCapabilitiesResponse>("search.capabilities", undefined, { formDefinitionId }, "interactive-read", signal),
      /** Phase C7: advanced field search; a POST so predicate values never enter a URL. Not idempotency-keyed: a search changes nothing. */
      fieldSearch: (request: FieldSearchRequest) => write<FieldSearchResponse>("POST", "search.fieldSearch", undefined, request, { lane: "interactive-read" }),
      page: (request: FieldSearchPageRequest) => write<FieldSearchResponse>("POST", "search.fieldSearchPage", undefined, request, { lane: "interactive-read" }),
    },
    related: {
      list: (formRecordId: string, formRelationshipDefinitionId: string, signal?: AbortSignal) => read<ChildRecordListResponse>("related.list", { formRecordId, formRelationshipDefinitionId }, undefined, "interactive-read", signal),
      create: (formRecordId: string, request: CreateChildRecordRequest) => write<FormRecordResponse>("POST", "related.create", { formRecordId }, request, { idempotent: true, resourceKey: `record:${formRecordId}` }),
      unlink: (formRecordId: string, childFormRecordId: string, request: UnlinkChildRecordRequest) => write<CommandStatusResponse>("POST", "related.unlink", { formRecordId, childFormRecordId }, request, { idempotent: true, resourceKey: `record:${formRecordId}` }),
    },
    shares: {
      list: (formRecordId: string, signal?: AbortSignal) => read<RecordShareListResponse>("shares.list", { formRecordId }, undefined, "interactive-read", signal),
      create: (formRecordId: string, request: CreateShareRequest) => write<ShareResponse>("POST", "shares.create", { formRecordId }, request, { idempotent: true, resourceKey: `record:${formRecordId}` }),
      /** C10 M2: the Authority's committed share; `shareRevision` is the authoritative revision behind the share ETag. */
      get: (formRecordId: string, recordShareId: string, signal?: AbortSignal) => read<ShareDetailsResponse>("shares.get", { formRecordId, recordShareId }, undefined, "interactive-read", signal),
      /** C10 M2: the record's sharing and ownership changes from the Authority, each with its own command state. */
      history: (formRecordId: string, signal?: AbortSignal) => read<RecordSecurityHistoryResponse>("shares.history", { formRecordId }, undefined, "interactive-read", signal),
      ownershipHistory: (formRecordId: string, signal?: AbortSignal) => read<RecordSecurityHistoryResponse>("shares.ownershipHistory", { formRecordId }, undefined, "interactive-read", signal),
      /** C10 M2 (PG-023): what the recipient can do through the share now, as the Authority decides. */
      effectiveScope: (formRecordId: string, recordShareId: string, signal?: AbortSignal) => read<ShareEffectiveScopeResponse>("shares.effectiveScope", { formRecordId, recordShareId }, undefined, "interactive-read", signal),
      /** C10 M2 (PG-066): the caller's own access sources. */
      mine: (signal?: AbortSignal) => read<MyAccessResponse>("shares.mine", undefined, undefined, "interactive-read", signal),
      /** C10 M3 (PG-053): an ownership transfer is an Authority command with reason and step-up; the result says whether it is Effective yet. */
      /** C10 M2 (D8-4, PG-053): the records a member directly owns (administrators only). */
      memberOwnedRecords: (memberUserId: string, signal?: AbortSignal) => read<MemberOwnedRecordsResponse>("members.ownedRecords", { memberUserId }, undefined, "interactive-read", signal),
      /** C10 M2: one ownership transfer per owned record; per-record outcome. */
      reassignRecords: (memberUserId: string, request: ReassignRecordsRequest) => write<ReassignRecordsResponse>("POST", "members.reassignRecords", { memberUserId }, request, { idempotent: true, resourceKey: `member:${memberUserId}` }),
      /** C10 review F4: pass the same idempotency key to replay a pending transfer (the handler records its projection once, when Effective). */
      transferOwnership: (formRecordId: string, request: TransferOwnershipRequest, idempotencyKey?: string) =>
        write<CommandStatusResponse>("POST", "records.transferOwnership", { formRecordId }, request, { idempotent: true, resourceKey: `record:${formRecordId}`, ...(idempotencyKey ? { idempotencyKey } : {}) }),
      /** C10 M2: replaces the share's scope. If-Match carries the ETag "{recordShareId}:{shareRevision}" read from `get` (412 when stale). */
      update: (formRecordId: string, recordShareId: string, shareRevision: number | string, request: UpdateShareRequest) =>
        write<UpdateShareResponse>("PATCH", "shares.update", { formRecordId, recordShareId }, request, { idempotent: true, resourceKey: `record:${formRecordId}`, expectedRevision: `${recordShareId}:${shareRevision}` }),
      revoke: (formRecordId: string, recordShareId: string, useDevelopmentStepUp = false) =>
        write<CommandStatusResponse>("POST", "shares.revoke", { formRecordId, recordShareId }, {}, {
          idempotent: true,
          resourceKey: `record:${formRecordId}`,
          ...(useDevelopmentStepUp ? { query: { useDevelopmentStepUp: true } } : {}),
        }),
    },
    /**
     * Phase C15 (§4C.5): record access challenges. The passphrase is sent once in the request body and never kept by the client (no storage,
     * URL or query cache). verify is not idempotent (each attempt counts) and is never retried; a lockout is 429 RECORD_CHALLENGE_LOCKED
     * with reason RECORD_CHALLENGE_LOCKED_UNTIL and reason_parameters.lockedOutUntil (ISO 8601 UTC).
     */
    recordSecurity: {
      get: (formRecordId: string, signal?: AbortSignal) => read<RecordSecurityResponse>("recordSecurity.get", { formRecordId }, undefined, "interactive-read", signal),
      configureChallenge: (formRecordId: string, request: ConfigureRecordChallengeRequest) =>
        write<RecordSecurityResponse>("PUT", "recordSecurity.configureChallenge", { formRecordId }, request, { idempotent: true, lane: "security", resourceKey: `record:${formRecordId}` }),
      verifyChallenge: (formRecordId: string, request: VerifyRecordChallengeRequest) =>
        write<RecordUnlockResponse>("POST", "recordSecurity.verifyChallenge", { formRecordId }, request, { lane: "security", resourceKey: `record:${formRecordId}` }),
      revokeUnlocks: (formRecordId: string, request: RevokeRecordUnlocksRequest = {}) =>
        write<RecordSecurityResponse>("POST", "recordSecurity.revokeUnlocks", { formRecordId }, request, { lane: "security", resourceKey: `record:${formRecordId}` }),
    },
    uploads: {
      begin: (request: BeginUploadRequest) => write<UploadSessionResponse>("POST", "uploads.begin", undefined, request, { idempotent: true, lane: "file-transfer" }),
      chunk: (uploadSessionId: string, chunkIndex: number, bytes: ArrayBuffer) =>
        coordinator.execute<UploadChunkReceiptResponse>({ lane: "file-transfer", method: "PUT", endpointKey: "uploads.chunk", pathParams: { uploadSessionId, chunkIndex: String(chunkIndex) }, binaryPayload: bytes, idempotencyKey: `${uploadSessionId}:${chunkIndex}`, timeoutMilliseconds: 300_000 }),
      get: (uploadSessionId: string, signal?: AbortSignal) => read<UploadSessionResponse>("uploads.get", { uploadSessionId }, undefined, "polling", signal),
      /**
       * BL-DOCSEC-01 DS-1 (§5.2 step 4): binds the SHA-256 of the exact bytes sent to the session's Authority intent, with the one-time
       * token from begin. Called after the last chunk is acknowledged and before complete. The token is held in memory only.
       */
      bindContent: (uploadSessionId: string, request: BindUploadContentRequest) =>
        write<UploadSessionResponse>("POST", "uploads.bindContent", { uploadSessionId }, request, { lane: "file-transfer" }),
      complete: (uploadSessionId: string) => write<UploadSessionResponse>("POST", "uploads.complete", { uploadSessionId }, undefined, { idempotent: true, lane: "file-transfer" }),
      /** Commits are serialized per record (resourceKey) because each one advances the record's content revision. */
      commit: (uploadSessionId: string, formRecordId: string) => write<UploadSessionResponse>("POST", "uploads.commit", { uploadSessionId }, undefined, { idempotent: true, lane: "interactive-write", resourceKey: `record:${formRecordId}` }),
      cancel: (uploadSessionId: string) => write<UploadSessionResponse>("DELETE", "uploads.cancel", { uploadSessionId }, undefined, { lane: "file-transfer" }),
      mine: (states?: string, signal?: AbortSignal) => read<UploadSessionResponse[]>("uploads.mine", undefined, states ? { states } : undefined, "polling", signal),
    },
    documents: {
      list: (formRecordId: string, signal?: AbortSignal) => read<DocumentSummaryResponse[]>("documents.list", { formRecordId }, undefined, "interactive-read", signal),
      get: (formRecordId: string, fileAttachmentId: string, signal?: AbortSignal) => read<DocumentDetailResponse>("documents.get", { formRecordId, fileAttachmentId }, undefined, "interactive-read", signal),
      remove: (formRecordId: string, fileAttachmentId: string, request: RemoveDocumentRequest) => write<FormRecordResponse>("POST", "documents.remove", { formRecordId, fileAttachmentId }, request, { idempotent: true, resourceKey: `record:${formRecordId}` }),
    },
    /** C8 M2: my own directory profile (non-security fields) and shared informational presence. */
    profile: {
      mine: (signal?: AbortSignal) => read<UserProfileResponse>("users.myProfile", undefined, undefined, "interactive-read", signal),
      updateMine: (request: UpdateUserProfileRequest) => write<UserProfileResponse>("PUT", "users.updateMyProfile", undefined, request, { resourceKey: "profile:me" }),
    },
    presence: {
      /** Not idempotent-keyed on purpose: a failed beat is never retried (the next beat or the expiry covers it). */
      heartbeat: (interactionAgeSeconds: number) => write<void>("POST", "presence.heartbeat", undefined, { interactionAgeSeconds }, { lane: "polling", responseKind: "none" }),
      query: (userIds: string[], signal?: AbortSignal) => read<PresenceQueryResponse>("presence.query", undefined, { userIds: userIds.join(",") }, "polling", signal),
    },
    organization: {
      branding: (signal?: AbortSignal) => read<BrandingResponse>("organization.branding", undefined, undefined, "interactive-read", signal),
      updateBranding: (request: UpdateBrandingRequest) => write<BrandingResponse>("PUT", "organization.updateBranding", undefined, request, { resourceKey: "branding" }),
      uploadLogo: (png: ArrayBuffer) => coordinator.execute<BrandingResponse>({ lane: "interactive-write", method: "POST", endpointKey: "organization.uploadLogo", binaryPayload: png, binaryContentType: "image/png", resourceKey: "branding" }),
      users: (signal?: AbortSignal) => read<DirectoryUserResponse[]>("users.list", undefined, undefined, "background-read", signal),
      searchApprovals: (signal?: AbortSignal) => read<FieldSearchAdministrationResponse>("organization.searchApprovals", undefined, undefined, "interactive-read", signal),
      securityAdministrators: (signal?: AbortSignal) => read<SecurityAdministratorsResponse>("organization.securityAdministrators", undefined, undefined, "interactive-read", signal),
      appointSecurityAdministrator: (request: AppointSecurityAdministratorRequest) => write<void>("POST", "organization.appointSecurityAdministrator", undefined, request, { lane: "security", resourceKey: "organization:security-administrators" }),
      removeSecurityAdministrator: (userId: string, request: RemoveSecurityAdministratorRequest) => write<void>("POST", "organization.removeSecurityAdministrator", { userId }, request, { lane: "security", resourceKey: "organization:security-administrators" }),
      securityAuditorReasonCodes: (signal?: AbortSignal) => read<SecurityAuditorReasonCodesResponse>("organization.securityAuditorReasonCodes", undefined, undefined, "interactive-read", signal),
      appointSecurityAuditor: (request: AppointSecurityAuditorRequest) => write<void>("POST", "organization.appointSecurityAuditor", undefined, request, { lane: "security", resourceKey: "organization:security-auditors" }),
      removeSecurityAuditor: (userId: string, request: RemoveSecurityAuditorRequest) => write<void>("POST", "organization.removeSecurityAuditor", { userId }, request, { lane: "security", resourceKey: "organization:security-auditors" }),
      /** C8 owner recovery (C-105): the open case, if the caller may see it; case is null otherwise. */
      ownerRecoveryNotice: (signal?: AbortSignal) => read<OwnerRecoveryNoticeResponse>("organization.ownerRecoveryNotice", undefined, undefined, "interactive-read", signal),
      objectToOwnerRecovery: (caseId: string, request: OwnerRecoveryObjectionRequest) => write<OwnerRecoveryObjectionResponse>("POST", "organization.objectToOwnerRecovery", { caseId }, request, { lane: "security", resourceKey: "organization:owner-recovery" }),
      securityPolicy: (signal?: AbortSignal) => read<OrganizationSecurityPolicyResponse>("organization.securityPolicy", undefined, undefined, "interactive-read", signal),
      updateSecurityPolicy: (request: UpdateOrganizationSecurityPolicyRequest) => write<OrganizationSecurityPolicyResponse>("PUT", "organization.updateSecurityPolicy", undefined, request, { resourceKey: "security-policy" }),
      /**
       * BL-DOCSEC-01 DS-1 (§9.4): the organization's document security policy, held by the Authority (organization owners). A change is
       * the Authority's UpdateDocumentSecurityPolicy command: If-Match carries the policy revision (412 stale, 428 missing), with an
       * idempotency key and step-up. The impact preview changes nothing and returns counts only. No user interface uses these in DS-1.
       */
      documentSecurityPolicy: (signal?: AbortSignal) => read<DocumentSecurityPolicyResponse>("organization.documentSecurityPolicy", undefined, undefined, "interactive-read", signal),
      updateDocumentSecurityPolicy: (request: UpdateDocumentSecurityPolicyRequest, expectedPolicyRevision: number) =>
        write<DocumentSecurityPolicyResponse>("PUT", "organization.updateDocumentSecurityPolicy", undefined, request, { idempotent: true, lane: "security", resourceKey: "organization:document-security-policy", expectedRevision: String(expectedPolicyRevision) }),
      previewDocumentSecurityPolicyImpact: (request: PreviewDocumentSecurityPolicyImpactRequest) =>
        write<DocumentSecurityPolicyImpactResponse>("POST", "organization.previewDocumentSecurityPolicyImpact", undefined, request, { lane: "interactive-write" }),
      /** Phase C16 (PG-067): retention policies, legal holds, eligibility, two-person purge proposals and run reports. */
      retention: (signal?: AbortSignal) => read<RetentionOverviewResponse>("organization.retention", undefined, undefined, "interactive-read", signal),
      updateRetentionPolicy: (retentionCategoryName: string, request: UpdateRetentionPolicyRequest) =>
        write<RetentionPolicyResponse>("PUT", "organization.updateRetentionPolicy", { retentionCategoryName }, request, { resourceKey: "organization:retention" }),
      placeLegalHold: (request: PlaceLegalHoldRequest) => write<LegalHoldResponse>("POST", "organization.placeLegalHold", undefined, request, { lane: "security", resourceKey: "organization:retention" }),
      releaseLegalHold: (legalHoldId: string, request: ReleaseLegalHoldRequest) => write<LegalHoldResponse>("POST", "organization.releaseLegalHold", { legalHoldId }, request, { lane: "security", resourceKey: "organization:retention" }),
      retentionEligibility: (request: RetentionEligibilityRequest) => write<RetentionEligibilityResponse>("POST", "organization.retentionEligibility", undefined, request, { resourceKey: "organization:retention-preview" }),
      proposeRetentionPurge: (request: ProposeRetentionPurgeRequest) => write<RetentionPurgeProposalResponse>("POST", "organization.proposeRetentionPurge", undefined, request, { lane: "security", resourceKey: "organization:retention" }),
      decideRetentionPurge: (retentionPurgeProposalId: string, request: DecideRetentionPurgeRequest) =>
        write<RetentionPurgeProposalResponse>("POST", "organization.decideRetentionPurge", { retentionPurgeProposalId }, request, { lane: "security", resourceKey: "organization:retention" }),
      /** C16-AIR-R04: the scope the Authority holds for a proposal, shown to the approver before deciding. */
      retentionAuthorityScope: (retentionPurgeProposalId: string, signal?: AbortSignal) =>
        read<RetentionAuthorityScopeResponse>("organization.retentionAuthorityScope", { retentionPurgeProposalId }, undefined, "interactive-read", signal),
      withdrawRetentionPurge: (retentionPurgeProposalId: string) => write<RetentionPurgeProposalResponse>("POST", "organization.withdrawRetentionPurge", { retentionPurgeProposalId }, {}, { lane: "security", resourceKey: "organization:retention" }),
      retentionRunReport: (retentionPurgeRunId: string, signal?: AbortSignal) => read<RetentionRunReportResponse>("organization.retentionRunReport", { retentionPurgeRunId }, undefined, "interactive-read", signal),
      /** Phase C8 M1 (PG-041): independently computed parts; owners and Security Administrators only. */
      overview: (signal?: AbortSignal) => read<OrganizationOverviewResponse>("organization.overview", undefined, undefined, "interactive-read", signal),
      /** Phase C8 M1 (PG-050, read-only): projection rows labelled as such, Security Administrator badges from the Authority roster. */
      members: (query: OrganizationMemberQuery, signal?: AbortSignal) => read<OrganizationMemberDirectoryResponse>("organization.members", undefined, query, "interactive-read", signal),
      ownerProposals: (query: ApprovalQuery, signal?: AbortSignal) => read<OwnerProposalPageResponse>("organization.ownerProposals", undefined, query, "interactive-read", signal),
      membershipRequests: (query: ApprovalQuery, signal?: AbortSignal) => read<MembershipRequestPageResponse>("organization.membershipRequests", undefined, query, "interactive-read", signal),
      /** C8 M2 (AC-7.5): cancel, or edit by replacement, a pending membership request (Authority commands; one Idempotency-Key per user action). */
      cancelMembershipRequest: (requestId: string, request: CancelMembershipRequestRequest) => write<MemberCommandResponse>("POST", "organization.cancelMembershipRequest", { requestId }, request, { idempotent: true, lane: "security", resourceKey: "organization:members" }),
      replaceMembershipRequest: (requestId: string, request: ReplaceMembershipRequestRequest) => write<MemberCommandResponse>("POST", "organization.replaceMembershipRequest", { requestId }, request, { idempotent: true, lane: "security", resourceKey: "organization:members" }),
      memberProfile: (userId: string, signal?: AbortSignal) => read<UserProfileResponse>("organization.memberProfile", { userId }, undefined, "interactive-read", signal),
      updateMemberProfile: (userId: string, request: UpdateUserProfileRequest) => write<UserProfileResponse>("PUT", "organization.updateMemberProfile", { userId }, request, { resourceKey: `profile:${userId}` }),
      // C8 M2 (AC-7): every change is an Authority security command; one Idempotency-Key per user action.
      grantMemberRole: (userId: string, request: MemberRoleChangeRequest) => write<MemberCommandResponse>("POST", "organization.grantMemberRole", { userId }, request, { idempotent: true, lane: "security", resourceKey: "organization:members" }),
      revokeMemberRole: (userId: string, roleName: string, request: MemberCommandRequest) =>
        write<MemberCommandResponse>("POST", "organization.revokeMemberRole", { userId, roleName }, request, { idempotent: true, lane: "security", resourceKey: "organization:members" }),
      proposeOwnerChange: (userId: string, request: OwnerProposalRequest) => write<MemberCommandResponse>("POST", "organization.proposeOwnerChange", { userId }, request, { idempotent: true, lane: "security", resourceKey: "organization:members" }),
      approveOwnerProposal: (proposalId: string, request: MemberCommandRequest) =>
        write<MemberCommandResponse>("POST", "organization.approveOwnerProposal", { proposalId }, request, { idempotent: true, lane: "security", resourceKey: "organization:members" }),
      disableMember: (userId: string, request: MemberCommandRequest) => write<MemberCommandResponse>("POST", "organization.disableMember", { userId }, request, { idempotent: true, lane: "security", resourceKey: "organization:members" }),
      enableMember: (userId: string, request: MemberCommandRequest) => write<MemberCommandResponse>("POST", "organization.enableMember", { userId }, request, { idempotent: true, lane: "security", resourceKey: "organization:members" }),
      requestMembership: (request: CreateMembershipRequestRequest) => write<MemberCommandResponse>("POST", "organization.requestMembership", undefined, request, { idempotent: true, lane: "security", resourceKey: "organization:members" }),
    },
    teams: {
      /** The organization's team names (a projection that confers nothing; any member). */
      names: (signal?: AbortSignal) => read<DirectoryTeamResponse[]>("teams.names", undefined, undefined, "interactive-read", signal),
      /**
       * Phase C13 (owner decision 2026-11-29, item 3): the active teams of which the caller is an active member, ids and names only; the
       * import owner choice offers only these. Confers nothing: the Authority still validates the chosen owner team.
       */
      mine: (signal?: AbortSignal) => read<DirectoryTeamResponse[]>("teams.mine", undefined, undefined, "interactive-read", signal),
      /** Phase C8 M1 (PG-048): directory with member counts; owners and Security Administrators only. */
      directory: (signal?: AbortSignal) => read<TeamDirectoryResponse>("teams.directory", undefined, undefined, "interactive-read", signal),
      get: (teamId: string, signal?: AbortSignal) => read<TeamDetailResponse>("teams.get", { teamId }, undefined, "interactive-read", signal),
      /** RegisterTeam Authority command (owner); the idempotency key fixes the team id, so a retry completes the same team. */
      create: (request: CreateTeamRequest) => write<TeamResponse>("POST", "teams.create", undefined, request, { idempotent: true, resourceKey: "teams" }),
      /** Display-only rename of the projection label (D8-8); owner only, audited, concurrency on expectedModifiedOn. */
      rename: (teamId: string, request: RenameTeamRequest) => write<TeamDetailResponse>("PATCH", "teams.rename", { teamId }, request, { resourceKey: `team:${teamId}` }),
      /** C8-M1-01: pass the original idempotencyKey to re-check the same Authority command (never a new one) after a Pending outcome. */
      addMember: (teamId: string, request: TeamMemberRequest, idempotencyKey?: string) => write<TeamMembershipChangeResponse>("POST", "teams.addMember", { teamId }, request, { idempotent: true, ...(idempotencyKey ? { idempotencyKey } : {}), resourceKey: `team:${teamId}` }),
      removeMember: (teamId: string, userId: string, idempotencyKey?: string) => write<TeamMembershipChangeResponse>("POST", "teams.removeMember", { teamId, userId }, {}, { idempotent: true, ...(idempotencyKey ? { idempotencyKey } : {}), resourceKey: `team:${teamId}` }),
      membershipOperation: (teamId: string, operationId: string, signal?: AbortSignal) => read<TeamMembershipOperationResponse>("teams.membershipOperation", { teamId, operationId }, undefined, "interactive-read", signal),
      membershipOperationByKey: (teamId: string, clientKey: string, signal?: AbortSignal) => read<TeamMembershipOperationResponse>("teams.membershipOperationByKey", { teamId, clientKey }, undefined, "interactive-read", signal),
      recheckMembershipOperation: (teamId: string, operationId: string) => write<TeamMembershipOperationResponse>("POST", "teams.recheckMembershipOperation", { teamId, operationId }, {}, { resourceKey: `team:${teamId}` }),
      reviewMembershipOperation: (teamId: string, operationId: string) => write<TeamMembershipOperationResponse>("POST", "teams.reviewMembershipOperation", { teamId, operationId }, {}, { resourceKey: `team:${teamId}` }),
    },
    preferences: {
      get: (signal?: AbortSignal) => read<UiPreferenceResponse>("preferences.get", undefined, undefined, "interactive-read", signal),
      update: (request: UpdateUiPreferenceRequest) => write<UiPreferenceResponse>("PUT", "preferences.update", undefined, request, { resourceKey: "preferences" }),
      /** C11 WP3 (PG-004): first-use checklist state; If-Match carries the preference revision read ("0" before one exists). */
      welcome: (signal?: AbortSignal) => read<WelcomeStateResponse>("preferences.welcome", undefined, undefined, "interactive-read", signal),
      updateWelcome: (checklistDismissed: boolean, expectedRevision: number) => write<WelcomeStateResponse>("PUT", "preferences.updateWelcome", undefined, { checklistDismissed }, { resourceKey: "preferences", expectedRevision: String(expectedRevision) }),
    },
    /** C11 WP1 (PG-065): access requests. Approval grants only through the C10 share commands, with the recipient fixed to the requester. */
    accessRequests: {
      submit: (formRecordId: string, request: SubmitAccessRequestRequest) => write<AccessRequestResponse>("POST", "accessRequests.submit", { formRecordId }, request, { idempotent: true, resourceKey: `record:${formRecordId}:access-requests` }),
      mine: (cursor?: string, signal?: AbortSignal) => read<AccessRequestPageResponse>("accessRequests.mine", undefined, cursor ? { cursor } : undefined, "interactive-read", signal),
      approvable: (cursor?: string, signal?: AbortSignal) => read<AccessRequestPageResponse>("accessRequests.approvable", undefined, cursor ? { cursor } : undefined, "interactive-read", signal),
      get: (recordAccessRequestId: string, signal?: AbortSignal) => read<AccessRequestResponse>("accessRequests.get", { recordAccessRequestId }, undefined, "interactive-read", signal),
      /** Pass the same idempotencyKey for every attempt of one approval, so a retry replays it instead of competing with it (review C11-R2 #2). */
      approve: (recordAccessRequestId: string, request: ApproveAccessRequestRequest, idempotencyKey?: string) => write<ApproveAccessRequestResponse>("POST", "accessRequests.approve", { recordAccessRequestId }, request, { idempotent: true, ...(idempotencyKey ? { idempotencyKey } : {}), lane: "security", resourceKey: `access-request:${recordAccessRequestId}` }),
      decline: (recordAccessRequestId: string, requestRevision: number) => write<AccessRequestResponse>("POST", "accessRequests.decline", { recordAccessRequestId }, {}, { resourceKey: `access-request:${recordAccessRequestId}`, expectedRevision: `${recordAccessRequestId}:${requestRevision}` }),
      cancel: (recordAccessRequestId: string, requestRevision: number) => write<AccessRequestResponse>("POST", "accessRequests.cancel", { recordAccessRequestId }, {}, { resourceKey: `access-request:${recordAccessRequestId}`, expectedRevision: `${recordAccessRequestId}:${requestRevision}` }),
    },
    /** C11 WP2 (PG-009): the caller's own notifications (no text is stored; unavailable targets carry no detail). */
    notifications: {
      list: (cursor?: string, signal?: AbortSignal) => read<NotificationPageResponse>("notifications.list", undefined, cursor ? { cursor } : undefined, "interactive-read", signal),
      unreadCount: (signal?: AbortSignal) => read<NotificationUnreadCountResponse>("notifications.unreadCount", undefined, undefined, "background-read", signal),
      read: (userNotificationId: string) => write<void>("POST", "notifications.read", { userNotificationId }, {}, { resourceKey: `notification:${userNotificationId}`, responseKind: "none" }),
      dismiss: (userNotificationId: string) => write<void>("POST", "notifications.dismiss", { userNotificationId }, {}, { resourceKey: `notification:${userNotificationId}`, responseKind: "none" }),
    },
    /**
     * Phase C12 (WP-0 §3.2–§3.9; PG-068, PG-026): personal export jobs. Every scope, permission, step-up, session binding and download
     * decision is the Authority's. The artifact itself is never read here: it downloads browser-natively from EXPORT_CONTENT_PATH.
     */
    exports: {
      /** Counts, the field picker with classifications and whether the bounds hold. Changes nothing (no job, no step-up, nothing decrypted). */
      preview: (request: ExportScopeRequest) => write<ExportPreviewResponse>("POST", "exports.preview", undefined, request, { lane: "interactive-read" }),
      /** Submission with step-up. Pass the same idempotencyKey for every attempt of one submission, so a retry reaches the same job. */
      create: (request: CreateExportRequest, idempotencyKey: string) => write<ExportJobResponse>("POST", "exports.create", undefined, request, { idempotent: true, idempotencyKey, lane: "interactive-write", resourceKey: "exports" }),
      /** The caller's own exports, newest first (keyset). */
      mine: (cursor?: string, signal?: AbortSignal) => read<ExportJobPageResponse>("exports.mine", undefined, cursor ? { cursor } : undefined, "interactive-read", signal),
      /** One of the caller's exports; the ETag is "{exportJobId}:{jobRevision}". */
      get: (exportJobId: string, signal?: AbortSignal, lane: OperationLane = "interactive-read") => read<ExportJobResponse>("exports.get", { exportJobId }, undefined, lane, signal),
      /**
       * One bounded generation or publication step on the file-transfer lane (WP-0 §3.5). Not idempotency-keyed and never retried by the
       * coordinator: the export runner owns backoff, and the server lease serializes competing steps.
       */
      advance: (exportJobId: string, request: AdvanceExportRequest, signal?: AbortSignal) =>
        coordinator.execute<ExportJobResponse>({ lane: "file-transfer", method: "POST", endpointKey: "exports.advance", pathParams: { exportJobId }, payload: request, timeoutMilliseconds: 120_000 }, signal),
      /** If-Match carries the ETag "{exportJobId}:{jobRevision}" read last (412 when stale). */
      cancel: (exportJobId: string, jobRevision: number | string) => write<ExportJobResponse>("POST", "exports.cancel", { exportJobId }, undefined, { resourceKey: `export:${exportJobId}`, expectedRevision: `${exportJobId}:${jobRevision}` }),
      retry: (exportJobId: string, jobRevision: number | string) => write<ExportJobResponse>("POST", "exports.retry", { exportJobId }, undefined, { resourceKey: `export:${exportJobId}`, expectedRevision: `${exportJobId}:${jobRevision}` }),
      /** A single-use Authority download authorization (five minutes, this session) with step-up. */
      authorizeDownload: (exportJobId: string, useDevelopmentStepUp: boolean) => write<ExportDownloadAuthorizationResponse>("POST", "exports.authorizeDownload", { exportJobId }, { useDevelopmentStepUp }, { lane: "security", resourceKey: `export:${exportJobId}` }),
      /** manifest.signature.json of a Ready export, assembled from the Authority-held statement and signature. */
      manifestSignature: (exportJobId: string, downloadAuthorizationId?: string, signal?: AbortSignal) =>
        read<ExportManifestSignatureDocument>("exports.manifestSignature", { exportJobId }, downloadAuthorizationId ? { downloadAuthorizationId } : undefined, "interactive-read", signal),
      /** The Authority's pinned export manifest seal keys. */
      signingKeys: (signal?: AbortSignal) => read<ExportSigningKeysResponse>("exports.signingKeys", undefined, undefined, "background-read", signal),
    },
    /**
     * Phase C13 (WP-0 §3.2–§3.12; PG-076, PG-026): personal import jobs. Every permission, approval, registration and evidence decision is
     * the Authority's; the source travels in acknowledged 4 MiB chunks on the file-transfer lane (the upload-manager transport) and reports
     * download browser-natively from IMPORT_REPORT_PATH. Processing advances only through the importer's own `advance` requests.
     */
    imports: {
      /** Pass the same idempotencyKey for every attempt of one submission, so a retry reaches the same job. */
      create: (request: CreateImportRequest, idempotencyKey: string) => write<ImportJobResponse>("POST", "imports.create", undefined, request, { idempotent: true, idempotencyKey, lane: "interactive-write", resourceKey: "imports" }),
      /** The caller's own imports, newest first (keyset). */
      mine: (cursor?: string, signal?: AbortSignal) => read<ImportJobPageResponse>("imports.mine", undefined, cursor ? { cursor } : undefined, "interactive-read", signal),
      /** One of the caller's imports; the ETag is "{importJobId}:{importJobRevision}". */
      get: (importJobId: string, signal?: AbortSignal, lane: OperationLane = "interactive-read") => read<ImportJobResponse>("imports.get", { importJobId }, undefined, lane, signal),
      /** One acknowledged source chunk (1-based; 4 MiB except the last). A chunk already received is acknowledged again, never replaced. */
      sourceChunk: (importJobId: string, chunkNumber: number, bytes: ArrayBuffer, signal?: AbortSignal) =>
        coordinator.execute<ImportSourceChunkReceiptResponse>({ lane: "file-transfer", method: "PUT", endpointKey: "imports.sourceChunk", pathParams: { importJobId, chunkNumber: String(chunkNumber) }, binaryPayload: bytes, idempotencyKey: `${importJobId}:${chunkNumber}`, timeoutMilliseconds: 300_000 }, signal),
      completeSource: (importJobId: string, request: CompleteImportSourceRequest) => write<ImportJobResponse>("POST", "imports.completeSource", { importJobId }, request, { lane: "file-transfer", resourceKey: `import:${importJobId}` }),
      /** If-Match carries the ETag read last (412 when stale). A changed mapping invalidates an earlier dry run. */
      updateMapping: (importJobId: string, request: UpdateImportMappingRequest, importJobRevision: number | string) =>
        write<ImportJobResponse>("PUT", "imports.updateMapping", { importJobId }, request, { resourceKey: `import:${importJobId}`, expectedRevision: `${importJobId}:${importJobRevision}` }),
      /**
       * The no-write dry run. The server answers 202 only when the whole source is scanned and validated, so the request can take minutes:
       * it runs on the file-transfer lane, as the export and import steps do, and never holds one of the two interactive-write slots.
       */
      dryRun: (importJobId: string) => coordinator.execute<ImportJobResponse>({ lane: "file-transfer", method: "POST", endpointKey: "imports.dryRun", pathParams: { importJobId }, resourceKey: `import:${importJobId}`, timeoutMilliseconds: 300_000 }),
      resolveDuplicates: (importJobId: string, request: ResolveImportDuplicatesRequest) => write<ImportJobResponse>("POST", "imports.resolveDuplicates", { importJobId }, request, { resourceKey: `import:${importJobId}` }),
      /** Step-up; If-Match carries the ETag read last. */
      approve: (importJobId: string, request: ApproveImportRequest, importJobRevision: number | string) =>
        write<ImportJobResponse>("POST", "imports.approve", { importJobId }, request, { lane: "security", resourceKey: `import:${importJobId}`, expectedRevision: `${importJobId}:${importJobRevision}` }),
      /** "Resume here": rebinds the approval to this session after a new sign-in (step-up). */
      rebind: (importJobId: string, request: RebindImportRequest) => write<ImportJobResponse>("POST", "imports.rebind", { importJobId }, request, { lane: "security", resourceKey: `import:${importJobId}` }),
      /**
       * One bounded execution step on the file-transfer lane (WP-0 §3.6). Not idempotency-keyed and never retried by the coordinator: the
       * import runner owns backoff, and the server lease serializes competing steps.
       */
      advance: (importJobId: string, signal?: AbortSignal) =>
        coordinator.execute<ImportJobResponse>({ lane: "file-transfer", method: "POST", endpointKey: "imports.advance", pathParams: { importJobId }, payload: {}, timeoutMilliseconds: 120_000 }, signal),
      /** Cancels at the next item boundary; nothing is rolled back. */
      cancel: (importJobId: string) => write<ImportJobResponse>("POST", "imports.cancel", { importJobId }, undefined, { resourceKey: `import:${importJobId}` }),
    },
    /** C8 M3: regional defaults, personal regional preferences (If-Match carries the revision read) and the typed catalog. */
    /**
     * Phase C14b (WP-0 §3.5, §5): organization catalogue picker lookups shared by every feature. `page` reads a further page of one of
     * the catalogue lookups by the server's opaque cursor; `listOptions` reads the effective items of a global or organization list,
     * optionally only the children of a parent item (dependent dropdowns). Disabled entries are never served unless asked for.
     */
    catalogue: {
      page: <T = CatalogOptionsResponse>(endpointKey: "catalog.regions" | "catalog.countries" | "catalog.administrativeDivisions" | "catalog.timeZones" | "catalog.languages" | "catalog.dateFormats" | "catalog.numberFormats", query: CatalogLookupQuery & { organizationContext?: boolean | undefined; countryCode?: string | undefined }, signal?: AbortSignal) =>
        read<T>(endpointKey, undefined, query, "interactive-read", signal),
      listOptions: (optionListId: string, query: CatalogLookupQuery & { parentOptionId?: string | undefined } = {}, signal?: AbortSignal) => read<CatalogOptionsResponse>("lists.options", { optionListId }, query, "interactive-read", signal),
    },
    regional: {
      settings: (signal?: AbortSignal) => read<OrganizationSettingsResponse>("organization.settings", undefined, undefined, "interactive-read", signal),
      updateSettings: (request: UpdateOrganizationSettingsRequest, expectedRevision: number) => write<OrganizationSettingsResponse>("PUT", "organization.updateSettings", undefined, request, { idempotent: true, resourceKey: "organization-settings", expectedRevision: String(expectedRevision) }),
      preferences: (signal?: AbortSignal) => read<UserPreferencesResponse>("regional.get", undefined, undefined, "interactive-read", signal),
      updatePreferences: (request: UpdateUserPreferencesRequest, expectedRevision: number) => write<UserPreferencesResponse>("PUT", "regional.update", undefined, request, { resourceKey: "regional-preferences", expectedRevision: String(expectedRevision) }),
      countries: (signal?: AbortSignal) => read<CountryCatalogResponse>("catalog.countries", undefined, undefined, "background-read", signal),
      timeZones: (organizationContext: boolean, signal?: AbortSignal) => read<TimeZoneCatalogResponse>("catalog.timeZones", undefined, { organizationContext }, "interactive-read", signal),
      languages: (signal?: AbortSignal) => read<LanguageCatalogResponse>("catalog.languages", undefined, undefined, "background-read", signal),
      dateFormats: (signal?: AbortSignal) => read<DateFormatCatalogResponse>("catalog.dateFormats", undefined, undefined, "background-read", signal),
      numberFormats: (signal?: AbortSignal) => read<NumberFormatCatalogResponse>("catalog.numberFormats", undefined, undefined, "background-read", signal),
    },
  };
}

export type ApiClient = ReturnType<typeof createApiClient>;
