/**
 * A session-local reference the person can quote. It is created in the browser, is not sent anywhere, is not linked to the account
 * or to stored data, and changes when the page reloads.
 */
let sessionDiagnosticsId: string | null = null;
export function diagnosticsId(): string {
  if (sessionDiagnosticsId === null) {
    const bytes = new Uint8Array(6);
    globalThis.crypto.getRandomValues(bytes);
    sessionDiagnosticsId = Array.from(bytes, (byte) => byte.toString(16).padStart(2, "0")).join("");
  }
  return sessionDiagnosticsId;
}

export type SupportReportInput = { release: string; userAgent: string; language: string; diagnosticsId: string; generatedAt: string };

/** Plain text for the person to copy: release, browser, language, reference and time only; never record data, names or organization data. */
export function buildSupportReport(
  input: SupportReportInput,
  labels: { release: string; browser: string; language: string; diagnostics: string; generated: string; separator: string },
): string {
  const line = (label: string, value: string) => `${label}${labels.separator}${value}`;
  return [line(labels.release, input.release), line(labels.browser, input.userAgent), line(labels.language, input.language), line(labels.diagnostics, input.diagnosticsId), line(labels.generated, input.generatedAt)].join("\n");
}
