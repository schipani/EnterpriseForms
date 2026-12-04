// C17 organization offboarding: hand-written mirror of the Platform Console BFF contract (camelCase), kept in this one file so the
// orchestrator can swap it for the generated `components["schemas"]` types at integration.

export interface OffboardingCaseStatus {
  caseId: string;
  organizationId: string;
  state: string;
  interruptedState: string | null;
  nextStage: string | null;
  canWithdraw: boolean;
  requestedByAuthorityUserId: string;
  reason: string;
  requestedOn: string;
  verifiedOn: string | null;
  approvedOn: string | null;
  frozenOn: string | null;
  exportedOn: string | null;
  exportJobId: string | null;
  holdsEvaluatedOn: string | null;
  legalHoldDetermination: string | null;
  revokedOn: string | null;
  dispositionAuthorizedOn: string | null;
  dispositionReportedOn: string | null;
  completedOn: string | null;
  closedOn: string | null;
  closureReason: string | null;
  receiptAvailable: boolean;
  caseRevision: number | string;
}

export interface OffboardingListItem {
  caseId: string;
  organizationId: string;
  organizationDisplayName: string;
  state: string;
  nextStage: string | null;
  approvalsRecorded: number | string;
  approvalsRequired: number | string;
  requestedOn: string;
  caseRevision: number | string;
}

export interface OffboardingPage {
  items: OffboardingListItem[];
  nextCursor: string | null;
  limit: number | string;
  status: string;
  approvalAssurance: string;
  correlationId: string;
}

export interface OffboardingApprovalView {
  approvalId: string;
  stage: string;
  platformOperatorId: string;
  operatorDisplayName: string;
  isMine: boolean;
  justification: string;
  recordedOn: string;
  state: string;
  closureReason: string | null;
}

export interface OffboardingCaseDetail {
  case: OffboardingCaseStatus;
  organizationDisplayName: string;
  approvalsRecorded: number | string;
  approvalsRequired: number | string;
  approvals: OffboardingApprovalView[];
  revokedSessionCount: number | string | null;
  revokedUnlockCount: number | string | null;
  revokedExportAuthorizationCount: number | string | null;
  removedRelationshipCount: number | string | null;
  revocationSecurityCommandId: string | null;
  dispositionReportJson: string | null;
  receiptSha256: string | null;
  lastFailureCode: string | null;
  organizationWriteFenceEnabled: boolean;
  correlationId: string;
}

export interface OffboardingDecisionResponse {
  dryRun: boolean;
  eligible: boolean;
  refusalCode: string | null;
  refusalDetail: string | null;
  caseId: string;
  organizationId: string;
  decision: string;
  stage: string | null;
  statementJson: string;
  statementSha256: string;
  outcome: string;
  case: OffboardingCaseDetail | null;
  archiveState: string | null;
  correlationId: string;
}

export type OffboardingDecisionKind = "approve" | "withdraw" | "pause" | "resume" | "fail" | "cancel";

/** The stage inputs a decision binds into its statement (Export: job and manifest digest; EvaluateHolds: determination and reference). */
export interface OffboardingStageInputs {
  stage?: string | null;
  exportJobId?: string | null;
  exportManifestSha256?: string | null;
  legalHoldDetermination?: string | null;
  legalHoldReference?: string | null;
}

/** Stages that need two different operators (the Authority enforces it; the screen only explains it). */
export const TWO_PERSON_STAGES = new Set(["Approve", "Freeze", "Revoke", "AuthorizeDisposition", "Complete"]);

export const OFFBOARDING_STATUS_FILTERS = ["All", "Requested", "Verified", "Approved", "Frozen", "Exported", "HoldsEvaluated", "Revoked", "Disposed", "Retained", "Completed", "Paused", "Failed", "Withdrawn", "Cancelled"] as const;
