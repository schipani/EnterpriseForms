import { getActiveFormatter } from "@enterpriseforms/ui";
import { t as text } from "../i18n";

/** A size in the viewer's number format (B, KB, MB with one decimal, GB with one decimal). */
export const formatBytes = (bytes: number | string) => {
  const value = Number(bytes);
  const number = (amount: number, digits: number) => getActiveFormatter().number(Number(amount.toFixed(digits)), { minimumFractionDigits: digits, maximumFractionDigits: digits });
  if (value < 1024) return text("documents.size.bytes", { value: number(value, 0) });
  if (value < 1024 * 1024) return text("documents.size.kilobytes", { value: number(value / 1024, 1) });
  if (value < 1024 * 1024 * 1024) return text("documents.size.megabytes", { value: number(value / (1024 * 1024), 1) });
  return text("documents.size.gigabytes", { value: number(value / (1024 * 1024 * 1024), 1) });
};

/** The time left of a transfer, rounded the way people read it: under a minute, whole minutes, or hours and minutes. */
export function timeLeftText(seconds: number): string {
  if (seconds < 60) return text("documents.uploads.etaUnderMinute");
  const minutes = Math.round(seconds / 60);
  if (minutes < 60) return text("documents.uploads.etaMinutes", { count: minutes });
  return text("documents.uploads.etaHours", { hours: getActiveFormatter().number(Math.floor(minutes / 60)), minutes: getActiveFormatter().number(minutes % 60) });
}

/** Short names of common content types for the accepted-types line; any other type is shown as itself. */
const typeNames: Record<string, string> = {
  "application/pdf": "PDF",
  "image/jpeg": "JPEG",
  "image/png": "PNG",
  "image/gif": "GIF",
  "image/tiff": "TIFF",
  "image/webp": "WebP",
  "video/mp4": "MP4",
  "video/quicktime": "MOV",
  "audio/mpeg": "MP3",
  "application/zip": "ZIP",
  "text/plain": "TXT",
  "text/csv": "CSV",
  "application/msword": "DOC",
  "application/vnd.openxmlformats-officedocument.wordprocessingml.document": "DOCX",
  "application/vnd.ms-excel": "XLS",
  "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet": "XLSX",
};

export function typesText(contentTypes: readonly string[], language: string): string {
  const names = [...new Set(contentTypes.map((type) => typeNames[type.toLowerCase()] ?? type))];
  try {
    return new Intl.ListFormat(language, { type: "disjunction" }).format(names);
  } catch {
    return names.join(", ");
  }
}
