import type { components } from "./generated/platform-console-v1";

// C17 organization offboarding: the Platform Console BFF contract types (generated) and the screen's own constants.
type S = components["schemas"];
export type OffboardingCaseStatus = S["OffboardingCaseStatus"];
export type OffboardingListItem = S["OffboardingListItem"];
export type OffboardingPage = S["OffboardingPage"];
export type OffboardingApprovalView = S["OffboardingApprovalView"];
export type OffboardingCaseDetail = S["OffboardingCaseDetail"];
export type OffboardingDecisionResponse = S["OffboardingDecisionResponse"];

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
export const TWO_PERSON_STAGES = new Set(["Approve", "Freeze", "Export", "Revoke", "AuthorizeDisposition", "Complete"]);

export const OFFBOARDING_STATUS_FILTERS = ["All", "Requested", "Verified", "Approved", "Frozen", "Exported", "HoldsEvaluated", "Revoked", "Disposed", "Retained", "Completed", "Paused", "Failed", "Withdrawn", "Cancelled"] as const;
