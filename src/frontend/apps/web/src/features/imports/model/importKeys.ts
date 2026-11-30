/** Query keys are bound to the organization, so a tenant switch can never show another organization's import data (AC-C13-19). */
export const importKeys = {
  all: (organizationId: string | null) => ["imports", organizationId ?? "none"] as const,
  job: (organizationId: string | null, importJobId: string) => ["imports", organizationId ?? "none", "job", importJobId] as const,
  mine: (organizationId: string | null, cursor: string) => ["imports", organizationId ?? "none", "mine", cursor] as const,
};
