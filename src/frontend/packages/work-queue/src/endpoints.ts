import type { HttpMethod } from "./contracts";

/**
 * Compiled endpoint registry: the only URLs the coordinator will ever call (CLAUDE-DESIGN.MD §5.4). Templates use
 * `{name}` path parameters. Keys are stable identifiers shared with the typed API client.
 */
export const ENDPOINTS = {
  "session.get": { method: "GET", path: "/api/v1/session" },
  "session.personas": { method: "GET", path: "/api/v1/session/development-personas" },
  "session.developmentLogin": { method: "POST", path: "/api/v1/session/development-login" },
  "session.logout": { method: "POST", path: "/api/v1/session/logout" },
  "bootstrap.get": { method: "GET", path: "/api/v1/bootstrap" },
  "dashboard.get": { method: "GET", path: "/api/v1/dashboard" },
  "dashboard.count": { method: "GET", path: "/api/v1/dashboard/widgets/{widgetIdentifier}/count" },
  "dashboard.recordStatistics": { method: "GET", path: "/api/v1/dashboard/record-statistics" },
  "dashboard.uploadStatistics": { method: "GET", path: "/api/v1/dashboard/upload-statistics" },
  "dashboard.uploads": { method: "GET", path: "/api/v1/dashboard/uploads" },
  "dashboard.activity": { method: "GET", path: "/api/v1/dashboard/activity" },
  "dashboard.forms": { method: "GET", path: "/api/v1/dashboard/forms" },
  "security.incidents": { method: "GET", path: "/api/v1/security/incidents" },
  "security.incidentSummary": { method: "GET", path: "/api/v1/security/incidents/summary" },
  "security.incident": { method: "GET", path: "/api/v1/security/incidents/{securityIncidentId}" },
  "security.updateIncident": { method: "PATCH", path: "/api/v1/security/incidents/{securityIncidentId}" },
  "security.addIncidentNote": { method: "POST", path: "/api/v1/security/incidents/{securityIncidentId}/notes" },
  "security.overview": { method: "GET", path: "/api/v1/security/overview/{section}" },
  // Phase C16 (SD-1, SD-2, PG-059)
  "security.summary": { method: "GET", path: "/api/v1/security/summary" },
  "security.journalIncidents": { method: "GET", path: "/api/v1/security/incidents/journal" },
  "security.jobQueue": { method: "GET", path: "/api/v1/security/operations/{queue}" },
  "audit.mine": { method: "GET", path: "/api/v1/my-activity" },
  "audit.record": { method: "GET", path: "/api/v1/form-records/{formRecordId}/activity" },
  "audit.events": { method: "GET", path: "/api/v1/security/audit-events" },
  "audit.event": { method: "GET", path: "/api/v1/security/audit-events/{auditEventId}" },
  "audit.securityCommands": { method: "GET", path: "/api/v1/security/audit/security-commands" },
  "forms.list": { method: "GET", path: "/api/v1/form-definitions" },
  "forms.get": { method: "GET", path: "/api/v1/form-definitions/{formDefinitionId}" },
  "forms.create": { method: "POST", path: "/api/v1/form-definitions/designer" },
  "forms.addField": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/fields" },
  "forms.createGroup": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/groups" },
  "forms.rename": { method: "PATCH", path: "/api/v1/form-definitions/{formDefinitionId}" },
  "forms.changeVersionBehavior": { method: "PUT", path: "/api/v1/form-definitions/{formDefinitionId}/version-behavior" },
  "forms.versionBehaviorImpact": { method: "GET", path: "/api/v1/form-definitions/{formDefinitionId}/version-behavior-impact" },
  "forms.updateField": { method: "PATCH", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}" },
  // Phase C16 (OD-AI-7, OD-AI-8): form archive/unarchive and field lifecycle.
  "forms.archive": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/archive" },
  "forms.unarchive": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/unarchive" },
  "forms.changeFieldLifecycle": { method: "PUT", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/lifecycle" },
  "forms.changeFieldGroup": { method: "PUT", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/group" },
  "forms.access": { method: "GET", path: "/api/v1/form-definitions/{formDefinitionId}/access" },
  "forms.protection": { method: "GET", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/protection" },
  "forms.strengthenProtection": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/protection" },
  "forms.retryProtectionMigration": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/protection/retry" },
  "forms.requestProtectionReconciliation": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/protection/reconciliations" },
  "forms.reclassifyField": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/protection/reclassify" },
  "forms.fieldSearch": { method: "GET", path: "/api/v1/form-definitions/{formDefinitionId}/field-search" },
  "organization.searchApprovals": { method: "GET", path: "/api/v1/organization/search-approvals" },
  "organization.securityAdministrators": { method: "GET", path: "/api/v1/organization/security-administrators" },
  "organization.ownerRecoveryNotice": { method: "GET", path: "/api/v1/organization/owner-recovery" },
  // C17 organization offboarding (feature organization-offboarding).
  "organizationOffboarding.get": { method: "GET", path: "/api/v1/organization/offboarding" },
  "organizationOffboarding.request": { method: "POST", path: "/api/v1/organization/offboarding" },
  "organizationOffboarding.withdraw": { method: "POST", path: "/api/v1/organization/offboarding/{caseId}/withdraw" },
  "organizationOffboarding.receipt": { method: "GET", path: "/api/v1/organization/offboarding/{caseId}/receipt" },
  "organization.objectToOwnerRecovery": { method: "POST", path: "/api/v1/organization/owner-recovery/{caseId}/objections" },
  "organization.appointSecurityAdministrator": { method: "POST", path: "/api/v1/organization/security-administrators" },
  "organization.removeSecurityAdministrator": { method: "POST", path: "/api/v1/organization/security-administrators/{userId}/remove" },
  "organization.securityAuditorReasonCodes": { method: "GET", path: "/api/v1/organization/security-auditors/reason-codes" },
  "organization.appointSecurityAuditor": { method: "POST", path: "/api/v1/organization/security-auditors" },
  "organization.removeSecurityAuditor": { method: "POST", path: "/api/v1/organization/security-auditors/{userId}/remove" },
  "forms.approveFieldSearch": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/search-approval" },
  "forms.withdrawFieldSearch": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/search-approval/withdraw" },
  "forms.updateFieldSearchers": { method: "PUT", path: "/api/v1/form-definitions/{formDefinitionId}/field-searchers" },
  "forms.downgradeProtection": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/protection/downgrade" },
  "forms.cancelProtectionDowngrade": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/protection/cancel-downgrade" },
  "organization.securityPolicy": { method: "GET", path: "/api/v1/organization/security-policy" },
  "organization.updateSecurityPolicy": { method: "PUT", path: "/api/v1/organization/security-policy" },
  // BL-DOCSEC-01 DS-1: the organization's document security policy (Authority-held; no user interface in DS-1).
  "organization.documentSecurityPolicy": { method: "GET", path: "/api/v1/organizations/current/document-security-policy" },
  "organization.updateDocumentSecurityPolicy": { method: "PUT", path: "/api/v1/organizations/current/document-security-policy" },
  "organization.previewDocumentSecurityPolicyImpact": { method: "POST", path: "/api/v1/organizations/current/document-security-policy/impact-preview" },
  // Phase C16 (PG-067): retention policies, legal holds and the two-person purge workflow.
  "organization.retention": { method: "GET", path: "/api/v1/organizations/current/retention" },
  "organization.updateRetentionPolicy": { method: "PUT", path: "/api/v1/organizations/current/retention/policies/{retentionCategoryName}" },
  "organization.placeLegalHold": { method: "POST", path: "/api/v1/organizations/current/retention/holds" },
  "organization.releaseLegalHold": { method: "POST", path: "/api/v1/organizations/current/retention/holds/{legalHoldId}/release" },
  "organization.retentionEligibility": { method: "POST", path: "/api/v1/organizations/current/retention/eligibility" },
  "organization.proposeRetentionPurge": { method: "POST", path: "/api/v1/organizations/current/retention/proposals" },
  "organization.decideRetentionPurge": { method: "POST", path: "/api/v1/organizations/current/retention/proposals/{retentionPurgeProposalId}/decide" },
  "organization.withdrawRetentionPurge": { method: "POST", path: "/api/v1/organizations/current/retention/proposals/{retentionPurgeProposalId}/withdraw" },
  "organization.retentionRunReport": { method: "GET", path: "/api/v1/organizations/current/retention/runs/{retentionPurgeRunId}" },
  "organization.retentionAuthorityScope": { method: "GET", path: "/api/v1/organizations/current/retention/proposals/{retentionPurgeProposalId}/authority-scope" },
  "forms.updateAccess": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/access" },
  "forms.updateOptions": { method: "PUT", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/options" },
  "forms.syncOptions": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/options/sync" },
  "optionLists.list": { method: "GET", path: "/api/v1/option-lists" },
  "optionLists.create": { method: "POST", path: "/api/v1/option-lists" },
  "optionLists.update": { method: "PUT", path: "/api/v1/option-lists/{optionListId}" },
  "forms.saveDraft": { method: "PUT", path: "/api/v1/form-definitions/{formDefinitionId}/draft" },
  "forms.publish": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/publish" },
  "forms.restoreDraft": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/restore-draft" },
  "forms.versions": { method: "GET", path: "/api/v1/form-definitions/{formDefinitionId}/versions" },
  "forms.publishImpact": { method: "GET", path: "/api/v1/form-definitions/{formDefinitionId}/publish-impact" },
  "forms.nameTranslations": { method: "GET", path: "/api/v1/form-definitions/{formDefinitionId}/name-translations" },
  "forms.replaceNameTranslations": { method: "PUT", path: "/api/v1/form-definitions/{formDefinitionId}/name-translations" },
  // C-188 BF-1: registration of the current published version with the Authorization Authority, and its recovery.
  "forms.authorityRegistration": { method: "GET", path: "/api/v1/form-definitions/{formDefinitionId}/authority-registration" },
  "forms.recoverAuthorityRegistration": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/authority-registration/recover" },
  "forms.compareVersions": { method: "GET", path: "/api/v1/form-definitions/{formDefinitionId}/versions/compare" },
  "forms.createRelationship": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/relationships" },
  "records.list": { method: "GET", path: "/api/v1/form-records" },
  // Phase C7 Advanced Field Search: predicate values travel in POST bodies only, never in URLs (ADR-PB-004).
  "search.capabilities": { method: "GET", path: "/api/v1/form-records/search-capabilities" },
  "search.fieldSearch": { method: "POST", path: "/api/v1/form-records/field-search" },
  "search.fieldSearchPage": { method: "POST", path: "/api/v1/form-records/field-search/page" },
  // Phase C16: search across forms (all text fields or a field concept) and the organization field concepts.
  "search.crossFormCapabilities": { method: "GET", path: "/api/v1/form-records/cross-form-search-capabilities" },
  "search.crossFormSearch": { method: "POST", path: "/api/v1/form-records/cross-form-search" },
  "fieldConcepts.list": { method: "GET", path: "/api/v1/field-concepts" },
  "fieldConcepts.create": { method: "POST", path: "/api/v1/field-concepts" },
  "fieldConcepts.update": { method: "PATCH", path: "/api/v1/field-concepts/{fieldConceptId}" },
  "fieldConcepts.setFieldConcept": { method: "PUT", path: "/api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/concept" },
  "records.versions": { method: "GET", path: "/api/v1/form-records/{formRecordId}/versions" },
  "records.version": { method: "GET", path: "/api/v1/form-records/{formRecordId}/versions/{contentRevision}" },
  "records.restorePreview": { method: "GET", path: "/api/v1/form-records/{formRecordId}/versions/{contentRevision}/restore-preview" },
  "records.restorePreviewSelection": { method: "POST", path: "/api/v1/form-records/{formRecordId}/versions/{contentRevision}/restore-preview" },
  "records.restore": { method: "POST", path: "/api/v1/form-records/{formRecordId}/versions/{contentRevision}/restore" },
  "records.create": { method: "POST", path: "/api/v1/form-definitions/{formDefinitionId}/records" },
  "records.get": { method: "GET", path: "/api/v1/form-records/{formRecordId}" },
  "records.projection": { method: "GET", path: "/api/v1/form-records/{formRecordId}/projection" },
  "records.update": { method: "PATCH", path: "/api/v1/form-records/{formRecordId}" },
  "records.submit": { method: "POST", path: "/api/v1/form-records/{formRecordId}/submit" },
  "records.reopen": { method: "POST", path: "/api/v1/form-records/{formRecordId}/reopen" },
  "records.archive": { method: "POST", path: "/api/v1/form-records/{formRecordId}/archive" },
  "records.unarchive": { method: "POST", path: "/api/v1/form-records/{formRecordId}/unarchive" },
  "records.transferOwnership": { method: "POST", path: "/api/v1/form-records/{formRecordId}/transfer-ownership" },
  "related.list": { method: "GET", path: "/api/v1/form-records/{formRecordId}/related/{formRelationshipDefinitionId}" },
  "related.create": { method: "POST", path: "/api/v1/form-records/{formRecordId}/related" },
  "related.unlink": { method: "POST", path: "/api/v1/form-records/{formRecordId}/related/{childFormRecordId}/unlink" },
  "shares.list": { method: "GET", path: "/api/v1/form-records/{formRecordId}/shares" },
  "shares.create": { method: "POST", path: "/api/v1/form-records/{formRecordId}/shares" },
  "shares.revoke": { method: "POST", path: "/api/v1/form-records/{formRecordId}/shares/{recordShareId}/revoke" },
  "recordSecurity.get": { method: "GET", path: "/api/v1/form-records/{formRecordId}/security" },
  "recordSecurity.configureChallenge": { method: "PUT", path: "/api/v1/form-records/{formRecordId}/security/challenge" },
  "recordSecurity.verifyChallenge": { method: "POST", path: "/api/v1/form-records/{formRecordId}/challenge/verify" },
  "recordSecurity.revokeUnlocks": { method: "POST", path: "/api/v1/form-records/{formRecordId}/challenge/revoke-unlocks" },
  // C15 outstanding: record security policy (form, organization) and lost-passphrase recovery requests.
  "recordSecurity.formPolicyGet": { method: "GET", path: "/api/v1/form-definitions/{formDefinitionId}/security-policy" },
  "recordSecurity.formPolicyPut": { method: "PUT", path: "/api/v1/form-definitions/{formDefinitionId}/security-policy" },
  "recordSecurity.organizationPolicyGet": { method: "GET", path: "/api/v1/organizations/current/record-security-policy" },
  "recordSecurity.organizationPolicyPut": { method: "PUT", path: "/api/v1/organizations/current/record-security-policy" },
  "recordSecurity.requestRecovery": { method: "POST", path: "/api/v1/form-records/{formRecordId}/challenge/recovery-requests" },
  "recordSecurity.listRecoveryRequests": { method: "GET", path: "/api/v1/organizations/current/record-challenge-recovery-requests" },
  "recordSecurity.approveRecovery": { method: "POST", path: "/api/v1/record-challenge-recovery-requests/{recoveryRequestId}/approve" },
  "recordSecurity.rejectRecovery": { method: "POST", path: "/api/v1/record-challenge-recovery-requests/{recoveryRequestId}/reject" },
  "recordSecurity.withdrawRecovery": { method: "POST", path: "/api/v1/record-challenge-recovery-requests/{recoveryRequestId}/withdraw" },
  "shares.get": { method: "GET", path: "/api/v1/form-records/{formRecordId}/shares/{recordShareId}" },
  "shares.history": { method: "GET", path: "/api/v1/form-records/{formRecordId}/shares/history" },
  "shares.ownershipHistory": { method: "GET", path: "/api/v1/form-records/{formRecordId}/ownership-history" },
  "shares.effectiveScope": { method: "GET", path: "/api/v1/form-records/{formRecordId}/shares/{recordShareId}/effective-scope" },
  "shares.mine": { method: "GET", path: "/api/v1/me/access" },
  "accessRequests.submit": { method: "POST", path: "/api/v1/form-records/{formRecordId}/access-requests" },
  "accessRequests.mine": { method: "GET", path: "/api/v1/me/access-requests" },
  "accessRequests.approvable": { method: "GET", path: "/api/v1/access-requests/approvable" },
  "accessRequests.get": { method: "GET", path: "/api/v1/access-requests/{recordAccessRequestId}" },
  "accessRequests.approve": { method: "POST", path: "/api/v1/access-requests/{recordAccessRequestId}/approve" },
  "accessRequests.decline": { method: "POST", path: "/api/v1/access-requests/{recordAccessRequestId}/decline" },
  "accessRequests.cancel": { method: "POST", path: "/api/v1/access-requests/{recordAccessRequestId}/cancel" },
  "notifications.list": { method: "GET", path: "/api/v1/me/notifications" },
  "notifications.unreadCount": { method: "GET", path: "/api/v1/me/notifications/unread-count" },
  "notifications.read": { method: "POST", path: "/api/v1/me/notifications/{userNotificationId}/read" },
  "notifications.dismiss": { method: "POST", path: "/api/v1/me/notifications/{userNotificationId}/dismiss" },
  "members.ownedRecords": { method: "GET", path: "/api/v1/members/{memberUserId}/owned-records" },
  "members.reassignRecords": { method: "POST", path: "/api/v1/members/{memberUserId}/reassign-records" },
  "shares.update": { method: "PATCH", path: "/api/v1/form-records/{formRecordId}/shares/{recordShareId}" },
  "uploads.begin": { method: "POST", path: "/api/v1/upload-sessions" },
  "uploads.chunk": { method: "PUT", path: "/api/v1/upload-sessions/{uploadSessionId}/chunks/{chunkIndex}" },
  "uploads.get": { method: "GET", path: "/api/v1/upload-sessions/{uploadSessionId}" },
  "uploads.bindContent": { method: "POST", path: "/api/v1/upload-sessions/{uploadSessionId}/content-binding" },
  "uploads.complete": { method: "POST", path: "/api/v1/upload-sessions/{uploadSessionId}/complete" },
  "uploads.commit": { method: "POST", path: "/api/v1/upload-sessions/{uploadSessionId}/commit" },
  "uploads.cancel": { method: "DELETE", path: "/api/v1/upload-sessions/{uploadSessionId}" },
  "uploads.mine": { method: "GET", path: "/api/v1/my-upload-jobs" },
  "documents.list": { method: "GET", path: "/api/v1/form-records/{formRecordId}/documents" },
  "documents.get": { method: "GET", path: "/api/v1/form-records/{formRecordId}/documents/{fileAttachmentId}" },
  "documents.remove": { method: "POST", path: "/api/v1/form-records/{formRecordId}/documents/{fileAttachmentId}/remove" },
  // BL-DOCSEC-01 DS-2b: the Protected document PIN operations (the PIN travels only in these request bodies).
  "documentPin.state": { method: "GET", path: "/api/v1/form-records/{formRecordId}/documents/{fileAttachmentId}/pin/state" },
  "documentPin.verify": { method: "POST", path: "/api/v1/form-records/{formRecordId}/documents/{fileAttachmentId}/pin/verify" },
  "documentPin.protect": { method: "POST", path: "/api/v1/form-records/{formRecordId}/documents/{fileAttachmentId}/pin/protect" },
  "documentPin.change": { method: "POST", path: "/api/v1/form-records/{formRecordId}/documents/{fileAttachmentId}/pin/change" },
  "documentPin.remove": { method: "POST", path: "/api/v1/form-records/{formRecordId}/documents/{fileAttachmentId}/pin/remove" },
  "documentPin.readmit": { method: "POST", path: "/api/v1/form-records/{formRecordId}/documents/{fileAttachmentId}/pin/readmit" },
  "organization.branding": { method: "GET", path: "/api/v1/organization/branding" },
  "organization.updateBranding": { method: "PUT", path: "/api/v1/organization/branding" },
  "organization.uploadLogo": { method: "POST", path: "/api/v1/organization/branding/logo" },
  "preferences.get": { method: "GET", path: "/api/v1/me/ui-preferences" },
  "preferences.update": { method: "PUT", path: "/api/v1/me/ui-preferences" },
  "preferences.welcome": { method: "GET", path: "/api/v1/me/ui-preferences/welcome" },
  "preferences.updateWelcome": { method: "PUT", path: "/api/v1/me/ui-preferences/welcome" },
  // C8 M3: organization regional defaults (PG-043), personal regional preferences (PG-007) and the typed regional catalog.
  "organization.settings": { method: "GET", path: "/api/v1/organization/settings" },
  "organization.updateSettings": { method: "PUT", path: "/api/v1/organization/settings" },
  "regional.get": { method: "GET", path: "/api/v1/me/preferences" },
  "regional.update": { method: "PUT", path: "/api/v1/me/preferences" },
  "catalog.countries": { method: "GET", path: "/api/v1/catalog/countries" },
  "catalog.timeZones": { method: "GET", path: "/api/v1/catalog/time-zones" },
  "catalog.languages": { method: "GET", path: "/api/v1/catalog/languages" },
  "catalog.dateFormats": { method: "GET", path: "/api/v1/catalog/date-formats" },
  "catalog.numberFormats": { method: "GET", path: "/api/v1/catalog/number-formats" },
  // Phase C14b (WP-0 §5): organization catalogues — region and subdivision lookups, list options, and the OrganizationOwner's availability
  // policies (PG-044), list dependencies (PG-045) and affinity overrides. Writes carry If-Match/expected head revisions and an Idempotency-Key.
  "catalog.regions": { method: "GET", path: "/api/v1/catalog/regions" },
  "catalog.administrativeDivisions": { method: "GET", path: "/api/v1/catalog/administrative-divisions" },
  "lists.options": { method: "GET", path: "/api/v1/lists/{optionListId}/options" },
  "organization.catalogPolicies": { method: "GET", path: "/api/v1/organization/catalog-options/{catalogTypeKey}/policies" },
  "organization.updateCatalogPolicies": { method: "PUT", path: "/api/v1/organization/catalog-options/{catalogTypeKey}/policies" },
  "organization.bulkUpdateCatalogPolicies": { method: "POST", path: "/api/v1/organization/catalog-options/bulk-update" },
  "organization.listDependencies": { method: "GET", path: "/api/v1/organization/list-dependencies" },
  "organization.updateListDependencies": { method: "PUT", path: "/api/v1/organization/list-dependencies" },
  "organization.catalogLists": { method: "GET", path: "/api/v1/organization/catalog-lists" },
  "organization.updateListConfigurations": { method: "PUT", path: "/api/v1/organization/list-configurations" },
  "organization.optionAffinities": { method: "GET", path: "/api/v1/organization/option-affinities" },
  "organization.updateOptionAffinities": { method: "PUT", path: "/api/v1/organization/option-affinities" },
  "users.list": { method: "GET", path: "/api/v1/users" },
  // C8 M2: directory profiles, shared presence and the paged approval lists.
  "users.myProfile": { method: "GET", path: "/api/v1/users/me/profile" },
  "users.updateMyProfile": { method: "PUT", path: "/api/v1/users/me/profile" },
  "organization.memberProfile": { method: "GET", path: "/api/v1/organization/members/{userId}/profile" },
  "organization.updateMemberProfile": { method: "PUT", path: "/api/v1/organization/members/{userId}/profile" },
  "organization.cancelMembershipRequest": { method: "POST", path: "/api/v1/organization/membership-requests/{requestId}/cancel" },
  "organization.replaceMembershipRequest": { method: "POST", path: "/api/v1/organization/membership-requests/{requestId}/replace" },
  "organization.ownerProposals": { method: "GET", path: "/api/v1/organization/owner-proposals" },
  "organization.membershipRequests": { method: "GET", path: "/api/v1/organization/membership-requests" },
  "presence.heartbeat": { method: "POST", path: "/api/v1/presence/heartbeat" },
  "presence.query": { method: "GET", path: "/api/v1/presence" },
  "teams.create": { method: "POST", path: "/api/v1/teams" },
  // Phase C8 M1: administration shell (organization overview, people directory, team directory/detail/rename/membership).
  "organization.overview": { method: "GET", path: "/api/v1/organization/overview" },
  "organization.members": { method: "GET", path: "/api/v1/organization/members" },
  "organization.grantMemberRole": { method: "POST", path: "/api/v1/organization/members/{userId}/roles" },
  "organization.revokeMemberRole": { method: "POST", path: "/api/v1/organization/members/{userId}/roles/{roleName}/remove" },
  "organization.proposeOwnerChange": { method: "POST", path: "/api/v1/organization/members/{userId}/owner-proposals" },
  "organization.approveOwnerProposal": { method: "POST", path: "/api/v1/organization/owner-proposals/{proposalId}/approve" },
  "organization.disableMember": { method: "POST", path: "/api/v1/organization/members/{userId}/disable" },
  "organization.enableMember": { method: "POST", path: "/api/v1/organization/members/{userId}/enable" },
  "organization.requestMembership": { method: "POST", path: "/api/v1/organization/membership-requests" },
  "teams.directory": { method: "GET", path: "/api/v1/organization/teams" },
  "teams.get": { method: "GET", path: "/api/v1/teams/{teamId}" },
  "teams.rename": { method: "PATCH", path: "/api/v1/teams/{teamId}" },
  "teams.addMember": { method: "POST", path: "/api/v1/teams/{teamId}/members" },
  "teams.removeMember": { method: "POST", path: "/api/v1/teams/{teamId}/members/{userId}/remove" },
  // Phase C8 (C8-M1-01, R-4): durable membership operations (browsers poll these; they never re-POST) and operator actions.
  "teams.membershipOperation": { method: "GET", path: "/api/v1/teams/{teamId}/membership-operations/{operationId}" },
  "teams.membershipOperationByKey": { method: "GET", path: "/api/v1/teams/{teamId}/membership-operations/by-key/{clientKey}" },
  "teams.recheckMembershipOperation": { method: "POST", path: "/api/v1/teams/{teamId}/membership-operations/{operationId}/recheck" },
  "teams.reviewMembershipOperation": { method: "POST", path: "/api/v1/teams/{teamId}/membership-operations/{operationId}/review" },
  // Phase C12 (WP-0 §3.2, §3.5, §3.6, §3.8.1, §3.9, §5): personal export jobs (PG-068, PG-026) and the Record exporters relation.
  "exports.preview": { method: "POST", path: "/api/v1/exports/preview" },
  "exports.create": { method: "POST", path: "/api/v1/exports" },
  "exports.get": { method: "GET", path: "/api/v1/exports/{exportJobId}" },
  "exports.advance": { method: "POST", path: "/api/v1/exports/{exportJobId}/advance" },
  "exports.cancel": { method: "POST", path: "/api/v1/exports/{exportJobId}/cancel" },
  "exports.retry": { method: "POST", path: "/api/v1/exports/{exportJobId}/retry" },
  "exports.authorizeDownload": { method: "POST", path: "/api/v1/exports/{exportJobId}/download-authorizations" },
  "exports.manifestSignature": { method: "GET", path: "/api/v1/exports/{exportJobId}/manifest-signature" },
  "exports.signingKeys": { method: "GET", path: "/api/v1/exports/signing-keys" },
  "exports.mine": { method: "GET", path: "/api/v1/me/export-jobs" },
  // Phase C17 (OD-AI-15): data-governance grants of the FullTenantAuthorized and MigrationPackage export intents.
  "dataGovernance.list": { method: "GET", path: "/api/v1/data-governance-grants" },
  "dataGovernance.request": { method: "POST", path: "/api/v1/data-governance-grants" },
  "dataGovernance.approve": { method: "POST", path: "/api/v1/data-governance-grants/{dataGovernanceGrantId}/approve" },
  "dataGovernance.approveTarget": { method: "POST", path: "/api/v1/data-governance-grants/{dataGovernanceGrantId}/approve-target" },
  "dataGovernance.reject": { method: "POST", path: "/api/v1/data-governance-grants/{dataGovernanceGrantId}/reject" },
  "dataGovernance.withdraw": { method: "POST", path: "/api/v1/data-governance-grants/{dataGovernanceGrantId}/withdraw" },
  "dataGovernance.revoke": { method: "POST", path: "/api/v1/data-governance-grants/{dataGovernanceGrantId}/revoke" },
  "forms.updateRecordExporters": { method: "PUT", path: "/api/v1/form-definitions/{formDefinitionId}/record-exporters" },
  "forms.recordExporters": { method: "GET", path: "/api/v1/form-definitions/{formDefinitionId}/record-exporters" },
  // Phase C13 (WP-0 §3.2–§3.12, §5): personal import jobs (PG-076, PG-026), the Record importers relation and the team-name directory
  // used for the import owner choice (the Authority accepts only a team of which the importer is an active member).
  "imports.create": { method: "POST", path: "/api/v1/imports" },
  "imports.mine": { method: "GET", path: "/api/v1/imports" },
  "imports.get": { method: "GET", path: "/api/v1/imports/{importJobId}" },
  "imports.sourceChunk": { method: "PUT", path: "/api/v1/imports/{importJobId}/source/chunks/{chunkNumber}" },
  "imports.completeSource": { method: "POST", path: "/api/v1/imports/{importJobId}/source/complete" },
  // Phase C17 (OD-AI-15/16): migration package imports (forms, versions, records with history, Authority-approved identity mapping).
  "migrationImports.create": { method: "POST", path: "/api/v1/migration-imports" },
  "migrationImports.list": { method: "GET", path: "/api/v1/migration-imports" },
  "migrationImports.get": { method: "GET", path: "/api/v1/migration-imports/{migrationImportJobId}" },
  "migrationImports.packageChunk": { method: "PUT", path: "/api/v1/migration-imports/{migrationImportJobId}/package/chunks/{chunkNumber}" },
  "migrationImports.completePackage": { method: "POST", path: "/api/v1/migration-imports/{migrationImportJobId}/package/complete" },
  "migrationImports.getMapping": { method: "GET", path: "/api/v1/migration-imports/{migrationImportJobId}/identity-mapping" },
  "migrationImports.updateMapping": { method: "PUT", path: "/api/v1/migration-imports/{migrationImportJobId}/identity-mapping" },
  "migrationImports.approve": { method: "POST", path: "/api/v1/migration-imports/{migrationImportJobId}/approve" },
  "migrationImports.advance": { method: "POST", path: "/api/v1/migration-imports/{migrationImportJobId}/advance" },
  "migrationImports.cancel": { method: "POST", path: "/api/v1/migration-imports/{migrationImportJobId}/cancel" },
  "imports.updateMapping": { method: "PUT", path: "/api/v1/imports/{importJobId}/mapping" },
  "imports.dryRun": { method: "POST", path: "/api/v1/imports/{importJobId}/dry-run" },
  "imports.resolveDuplicates": { method: "POST", path: "/api/v1/imports/{importJobId}/duplicates" },
  "imports.approve": { method: "POST", path: "/api/v1/imports/{importJobId}/approve" },
  "imports.rebind": { method: "POST", path: "/api/v1/imports/{importJobId}/rebind" },
  "imports.advance": { method: "POST", path: "/api/v1/imports/{importJobId}/advance" },
  "imports.cancel": { method: "POST", path: "/api/v1/imports/{importJobId}/cancel" },
  // Phase C16 (R4, R14): the import operator workflow of Security Administrators and Organization Owners.
  "importOperations.get": { method: "GET", path: "/api/v1/import-operations" },
  "importOperations.requestRelease": { method: "POST", path: "/api/v1/import-operations/jobs/{importJobId}/release-requests" },
  "importOperations.requestRotation": { method: "POST", path: "/api/v1/import-operations/mac-key-rotations" },
  "importOperations.approve": { method: "POST", path: "/api/v1/import-operations/approvals/{importOperatorApprovalId}/approve" },
  "importOperations.reject": { method: "POST", path: "/api/v1/import-operations/approvals/{importOperatorApprovalId}/reject" },
  "importOperations.withdraw": { method: "POST", path: "/api/v1/import-operations/approvals/{importOperatorApprovalId}/withdraw" },
  "importOperations.execute": { method: "POST", path: "/api/v1/import-operations/approvals/{importOperatorApprovalId}/execute" },
  "forms.recordImporters": { method: "GET", path: "/api/v1/form-definitions/{formDefinitionId}/record-importers" },
  "forms.updateRecordImporters": { method: "PUT", path: "/api/v1/form-definitions/{formDefinitionId}/record-importers" },
  "teams.names": { method: "GET", path: "/api/v1/teams" },
  "teams.mine": { method: "GET", path: "/api/v1/teams/mine" },
} as const satisfies Record<string, { method: HttpMethod; path: string }>;

export type EndpointKey = keyof typeof ENDPOINTS;

/** Browser-native download route (outside the worker: the browser streams it to disk, CLAUDE-DESIGN §6.3). */
export const DOWNLOAD_PATH = "/api/v1/form-records/{formRecordId}/documents/{fileAttachmentId}/download";
export const LOGO_PATH = "/api/v1/organization/branding/logo";
/**
 * Phase C12 (WP-0 §3.9): browser-native export download, outside the coordinator, so the browser streams the plaintext to disk and
 * no script ever holds it. Append `?downloadAuthorizationId=` (single use, five minutes, bound to this session).
 */
export const EXPORT_CONTENT_PATH = "/api/v1/exports/{exportJobId}/content";
/** Phase C12 (WP-0 §3.8.1): manifest.signature.json of a Ready export (CSV exports carry no signature inside the file). */
export const EXPORT_MANIFEST_SIGNATURE_PATH = "/api/v1/exports/{exportJobId}/manifest-signature";
/** Phase C12 (WP-0 §3.8.1): the Authority's pinned export manifest seal keys (fingerprints are also published with release evidence). */
export const EXPORT_SIGNING_KEYS_PATH = "/api/v1/exports/signing-keys";
/**
 * Phase C13 (WP-0 §3.12): an import's dry-run or execution report (`DryRun` or `Execution`), downloaded browser-natively with the session
 * cookie (no-store, attachment; the server rechecks the session and the permission). Reports carry codes, row numbers and field keys only.
 */
export const IMPORT_REPORT_PATH = "/api/v1/imports/{importJobId}/reports/{reportKind}";

export function resolvePath(template: string, params: Record<string, string> | undefined): string {
  return template.replace(/\{(\w+)\}/g, (_match, name: string) => {
    const value = params?.[name];
    if (value === undefined) {
      throw new Error(`Missing path parameter ${name}`);
    }
    return encodeURIComponent(value);
  });
}

export function buildUrl(key: EndpointKey, pathParams: Record<string, string> | undefined, query: Record<string, string | number | boolean | undefined> | undefined): string {
  const endpoint = ENDPOINTS[key];
  const path = resolvePath(endpoint.path, pathParams);
  if (!query) {
    return path;
  }
  const search = new URLSearchParams();
  for (const [name, value] of Object.entries(query)) {
    if (value !== undefined) {
      search.set(name, String(value));
    }
  }
  const text = search.toString();
  return text.length > 0 ? `${path}?${text}` : path;
}
