import type { HelpArea } from "../../types";

export const search: HelpArea = {
  id: "search",
  heading: "Search",
  order: 5,
  release: "2026.12",
  articles: [
    {
      id: "find-records",
      heading: "Find a record",
      summary: "Use My Records and its filters to find records you own or that were shared with you.",
      purpose: "My Records lists the records you can see. You can narrow it by form and status or look a record up by its reference.",
      prerequisites: ["You have access to at least one record."],
      dependencies: ["The list never shows records you have no access to, and a record shared with you in part shows only what you may see."],
      steps: ["Open My Records.", "Choose a form or status filter.", "Enter a record reference or ID to go straight to one record."],
      outcomes: ["Only records you may see are listed."],
      guidance: ["If you cannot find a record you expect, ask its owner to share it with you."],
      refusals: ["A record you have no access to is treated as not found, so its existence is not revealed."],
      keywords: ["my records", "filter", "reference", "list"],
    },
    {
      id: "advanced-search",
      heading: "Advanced Search and what can be searched",
      summary: "Search inside the records of one form by approved fields, and why protected fields cannot be searched.",
      purpose: "Advanced Search finds the records of one form whose approved fields match all of your conditions.",
      prerequisites: ["You can search the form's fields. Which fields can be searched is approved field by field by your organization's security administrators."],
      dependencies: ["Protected fields are encrypted for privacy and cannot be searched, so free text and documents are not searchable by default.", "Your own access limits every result."],
      steps: ["On My Records choose the form.", "Open Advanced Search, add a condition: pick a field, a condition and a value.", "Add more conditions if needed. All of them must match.", "Choose Search records."],
      outcomes: ["You see matching records you may access, or a clear message that the search could not be completed."],
      guidance: ["Search by a reference or a date range where you can: they are usually approved for searching."],
      refusals: ["A search that cannot be checked as complete is never shown as a partial list. You see an explanation instead, and an empty list always means nothing matched.", "A search that would match more records than can be returned asks you to narrow it.", "Advanced Search may be switched off in your organization until it can give complete answers."],
      keywords: ["advanced", "conditions", "encrypted", "not searchable", "approved fields"],
    },
  ],
};
