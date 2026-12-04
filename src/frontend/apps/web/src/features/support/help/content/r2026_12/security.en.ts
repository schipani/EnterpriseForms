import type { HelpArea } from "../../types";

export const security: HelpArea = {
  id: "security",
  heading: "Security operations",
  order: 7,
  release: "2026.12",
  articles: [
    {
      id: "security-home",
      heading: "Security home and incidents",
      summary: "For security administrators and auditors: see the state of security in your organization and follow up incidents.",
      purpose: "Security home summarizes whether protection is working: access decisions, security changes still being applied, delivery of audit records and how much stored information is encrypted.",
      prerequisites: ["You are a security administrator or have been given audit viewing."],
      dependencies: ["It shows the state of your organization only.", "Incidents are problems the application noticed while serving people, such as a record that failed a check."],
      steps: ["Open Security home from the main menu.", "Security administrators: open Security incidents to see each incident, its history and notes.", "Add investigation notes, and explain the resolution before you close an incident."],
      outcomes: ["Each incident keeps its history and who dealt with it."],
      guidance: ["Look first at anything marked unresolved."],
      refusals: ["Pages and actions are shown only to the roles that need them. Opening one without the role shows a notice that you are not authorized.", "An incident cannot be closed without a resolution note."],
      keywords: ["incident", "security administrator", "monitoring", "encryption coverage"],
    },
    {
      id: "audit-activity",
      heading: "My activity and the audit explorer",
      summary: "See your own recent actions, and review what was recorded in your organization.",
      purpose: "Activity shows who did what and when. It helps you check your own work and helps auditors review changes.",
      prerequisites: ["Anyone can see My activity. The audit explorer and the security command timeline need audit viewing."],
      dependencies: ["Sensitive values are not shown in the audit log. Some details are withheld by policy.", "Times are shown in your time zone."],
      steps: ["Open My activity from the main menu.", "Auditors open Audit and filter by person, action, record or date, then open an event for details."],
      outcomes: ["Events appear in the order they happened."],
      guidance: ["Use a date range and an action first: wide searches return a lot."],
      refusals: ["Events outside your organization, or about records you cannot see, are not shown.", "An event that could not be verified independently is marked as such rather than hidden."],
      keywords: ["audit", "log", "activity", "timeline", "events"],
    },
  ],
};
