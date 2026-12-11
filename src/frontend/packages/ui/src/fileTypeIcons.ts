import { File, FileArchive, FileAudio, FileImage, FileLock2, FileSpreadsheet, FileText, FileVideo, type LucideIcon } from "lucide-react";

/**
 * The one icon per kind of file (document lists, uploads, attachments). Chosen from the detected content type when there is one, then
 * from the file name's extension; an unknown kind gets the plain file icon. `protected` is the locked-file icon of a PIN-protected
 * document. Icons are decorative: the kind is always also given in text.
 */
export const FileTypeIcons = { pdf: FileText, text: FileText, image: FileImage, video: FileVideo, audio: FileAudio, archive: FileArchive, spreadsheet: FileSpreadsheet, other: File, protected: FileLock2 } as const satisfies Record<string, LucideIcon>;

export type FileKind = Exclude<keyof typeof FileTypeIcons, "protected">;

const byExtension: Record<string, FileKind> = {
  pdf: "pdf", txt: "text", doc: "text", docx: "text", rtf: "text", odt: "text", md: "text",
  jpg: "image", jpeg: "image", png: "image", gif: "image", webp: "image", tif: "image", tiff: "image", heic: "image", bmp: "image", svg: "image",
  mp4: "video", mov: "video", avi: "video", mkv: "video", webm: "video", m4v: "video",
  mp3: "audio", wav: "audio", m4a: "audio", ogg: "audio", flac: "audio",
  zip: "archive", "7z": "archive", rar: "archive", gz: "archive", tar: "archive",
  xls: "spreadsheet", xlsx: "spreadsheet", csv: "spreadsheet", ods: "spreadsheet",
};

/** The extension of a file name, lower case, without the dot (empty when there is none). */
export function fileExtension(fileName: string): string {
  const dot = fileName.lastIndexOf(".");
  return dot > 0 && dot < fileName.length - 1 ? fileName.slice(dot + 1).toLowerCase() : "";
}

export function fileKindOf(contentType: string | null | undefined, fileName = ""): FileKind {
  const type = (contentType ?? "").toLowerCase();
  if (type === "application/pdf") return "pdf";
  if (type.startsWith("image/")) return "image";
  if (type.startsWith("video/")) return "video";
  if (type.startsWith("audio/")) return "audio";
  if (type.startsWith("text/csv") || type.includes("spreadsheet") || type.includes("excel")) return "spreadsheet";
  if (type.startsWith("text/") || type.includes("wordprocessing") || type === "application/msword") return "text";
  if (type.includes("zip") || type.includes("compressed") || type.includes("x-tar") || type.includes("gzip")) return "archive";
  return byExtension[fileExtension(fileName)] ?? "other";
}
