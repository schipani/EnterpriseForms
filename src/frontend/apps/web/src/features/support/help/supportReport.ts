/** A session-local identifier for support conversations; it identifies nothing but this browser session. */
let sessionDiagnosticsId: string | null = null;
export function diagnosticsId(): string {
  if (sessionDiagnosticsId === null) {
    const bytes = new Uint8Array(6);
    globalThis.crypto.getRandomValues(bytes);
    sessionDiagnosticsId = Array.from(bytes, (byte) => byte.toString(16).padStart(2, "0")).join("");
  }
  return sessionDiagnosticsId;
}

/** Replaces identifier-like path segments, so the report never carries a record, form or share identifier. */
export function safePage(pathname: string): string {
  return pathname
    .split("/")
    .map((segment) => (/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(segment) || /^\d+$/.test(segment) ? ":id" : segment))
    .join("/");
}

export type SupportReportInput = { release: string; pathname: string; userAgent: string; language: string; diagnosticsId: string; generatedAt: string };

/** Plain text for the person to copy. Release, page, browser and diagnostics id only: never record data, names or organization data. */
export function buildSupportReport(input: SupportReportInput, labels: { release: string; page: string; browser: string; language: string; diagnostics: string; generated: string }): string {
  return [
    `${labels.release}: ${input.release}`,
    `${labels.page}: ${safePage(input.pathname)}`,
    `${labels.browser}: ${input.userAgent}`,
    `${labels.language}: ${input.language}`,
    `${labels.diagnostics}: ${input.diagnosticsId}`,
    `${labels.generated}: ${input.generatedAt}`,
  ].join("\n");
}
