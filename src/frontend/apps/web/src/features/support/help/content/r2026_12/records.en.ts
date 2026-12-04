import type { HelpArea } from "../../types";

export const records: HelpArea = {
  id: "records",
  heading: "Records",
  order: 2,
  release: "2026.12",
  articles: [
    {
      id: "create-edit-record",
      heading: "Create and edit a record",
      summary: "Enter information using a published form, save it and come back to change it.",
      purpose: "A record is one filled-in form. It keeps its own history and owner, whichever version of the form is published later.",
      prerequisites: ["You can use the form, and the form has a published version.", "To edit, you must own the record or have been given permission to change the parts you want to edit."],
      dependencies: ["The form's rules decide which fields are shown or required.", "Documents and related records are added from the record itself."],
      steps: ["Open Forms, choose the form and start a new record, or open the record from My Records and choose Edit.", "Fill in the fields. Required fields must be completed before you can submit the record.", "Choose Save. The record is checked again after saving."],
      outcomes: ["You become the owner of a record you create.", "Every saved change is added to the record's history."],
      guidance: ["If you only need to correct a value, edit; if you want to go back to what the record said earlier, use its history instead."],
      refusals: ["A save or submit is refused when a value is not valid, or a required field is empty when you submit. The fields to fix are listed.", "If someone else saved the record while you were editing, your save is refused so their change is not overwritten. You can reapply your changes to the latest version.", "If your access changes while you edit, your changes are not saved and are cleared from the page.", "If a record is shared with you in part, you can see and change only the parts shared with you."],
      keywords: ["new record", "save", "my records", "edit"],
    },
    {
      id: "record-lifecycle-history",
      heading: "Submit, archive and review a record's history",
      summary: "Lock a finished record, archive it, and look back at or restore earlier versions.",
      purpose: "A record moves from draft to submitted and can be archived. Its history lists every saved version, so you can see what changed and who changed it.",
      prerequisites: ["You must own the record to submit, archive, unarchive or reopen it."],
      dependencies: ["A submitted or archived record is read-only for everyone.", "The history shows only what you are allowed to see."],
      steps: ["To finish a record, choose Submit. To put it away, choose Archive.", "To change it again, reopen a submitted record with a reason, or unarchive an archived one.", "Open History to see the saved versions. Open a version to view it; while the record is a draft, choose Restore this version to see how it differs from the current record and restore it."],
      outcomes: ["Restoring creates a new version with the earlier values. Every earlier version, including the one you replaced, stays in the history."],
      guidance: ["Submit when no more changes are expected. Archive when the record should leave your working list but be kept."],
      refusals: ["A submitted or archived record cannot be edited; reopen or unarchive it first.", "A version that cannot be checked is not shown and cannot be restored; the record is held for review.", "A version cannot be restored if its values would no longer pass the current form's rules."],
      keywords: ["submit", "archive", "reopen", "unarchive", "history", "restore version"],
    },
  ],
};
