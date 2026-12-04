import type { HelpArea } from "../../types";

export const documents: HelpArea = {
  id: "documents",
  heading: "Documents",
  order: 4,
  release: "2026.12",
  articles: [
    {
      id: "upload-documents",
      heading: "Upload documents to a record",
      summary: "Add files to a record and understand why a file is not available yet.",
      purpose: "Documents are attached to a record through a document field. Each file is checked before anyone can open it.",
      prerequisites: ["You can edit the part of the record that holds the documents.", "The file must fit the limits shown with the field: number of files, size and allowed types."],
      dependencies: ["Files are scanned for malware and stored protected before they become available.", "An upload keeps going while you move around the application. Closing every browser tab of the application can interrupt it, and you may then need to choose the file again."],
      steps: ["Open the record and go to the document field.", "Drop files on the field or choose Choose files.", "Watch progress in the list or in the Upload Centre. You can pause, resume, retry or cancel a file.", "Wait for the state to read Ready."],
      outcomes: ["A Ready document can be viewed and downloaded by people who have access to it."],
      guidance: ["Upload large files on a stable connection and keep the application open until they are Ready. If an upload stops, use Resume or Retry."],
      refusals: ["A file that is too large, of a type that is not allowed, or beyond the maximum number of files is not added. The reason is shown with the file name.", "A file the scanner finds unsafe is rejected and cannot be opened.", "A document that is still being processed cannot be downloaded yet."],
      keywords: ["file", "attachment", "scan", "pending", "quarantine", "resume", "téléverser"],
    },
    {
      id: "manage-documents",
      heading: "Download, replace and remove documents",
      summary: "Work with documents already on a record, and see earlier versions.",
      purpose: "Documents keep their versions, so replacing or removing one never destroys what was there before.",
      prerequisites: ["To download, you can read the document. To replace or remove, you can change the record's documents."],
      dependencies: ["Sharing a record shares documents only if they were chosen in the share."],
      steps: ["Open the record's documents and choose Download.", "Choose Replace and pick the new file. It becomes the current version once it is Ready.", "Choose Versions to see or download an earlier version.", "Choose Remove, enter a reason and confirm."],
      outcomes: ["A document deleted under the organization's retention policy shows as deleted in the earlier versions that held it.", "A removed document is unlinked from the record and its versions are kept for audit and recovery."],
      guidance: ["Replace a document when it is the same document updated. Remove it when it should no longer be part of the record."],
      refusals: ["A document that is not Ready, or whose integrity could not be confirmed, is not offered for download.", "A person with a delegated share can view and download but not replace."],
      keywords: ["versions", "replace", "remove", "download"],
    },
  ],
};
