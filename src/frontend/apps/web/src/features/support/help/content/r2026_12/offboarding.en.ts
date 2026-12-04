import type { HelpArea } from "../../types";

export const offboarding: HelpArea = {
  id: "offboarding",
  heading: "Organization offboarding",
  order: 9,
  release: "2026.12",
  articles: [
    {
      id: "offboard-organization",
      heading: "Request organization offboarding",
      summary: "Request the closure of your organization, follow each stage, and learn what is kept and why.",
      purpose: "Offboarding closes the organization on the platform. Platform operators verify and approve each stage, and nothing is deleted while a legal hold applies.",
      prerequisites: ["Only an organization owner can request offboarding. You may be asked to confirm your identity again."],
      dependencies: ["Two platform operators must approve the request.", "Once changes are frozen, records, documents, sharing and settings can no longer be changed.", "Before all access is revoked, make sure you have received the full organization export."],
      steps: ["Open Organization, then Organization offboarding.", "Explain why the organization is leaving and send the request.", "Follow the state and the next stage that is awaited. You can withdraw the request until changes are frozen.", "When the closure is complete, show the closure receipt."],
      outcomes: ["The request goes through verification, approval, freezing of changes, confirmation of the export, evaluation of legal holds, revocation of all access and disposition of the data.", "The closure receipt shows, for each kind of data, what was deleted, what is scheduled for deletion and what is retained."],
      guidance: ["Withdraw the request if you change your mind before the freeze. After all access is revoked you can still read the status and, once the closure is complete, the receipt."],
      refusals: ["Data under a legal hold is retained, not deleted.", "Security evidence is always retained.", "Provider backups stay in place until they expire, and the receipt says so.", "Anything that needs a manual review is flagged as such rather than handled silently."],
      keywords: ["closure", "leave the platform", "closure receipt", "withdraw request", "retained data"],
    },
  ],
};
