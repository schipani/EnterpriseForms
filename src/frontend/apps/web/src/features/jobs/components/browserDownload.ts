/**
 * Browser-native download (WP-0 §3.9, CLAUDE-DESIGN §6.3): the browser fetches the same-origin content URL with the session cookie and
 * streams the file to disk. No script reads the body, so plaintext never enters JavaScript memory.
 *
 * The anchor carries `download` (empty, so the server's Content-Disposition file name applies). The browser then treats the response as a
 * download even when the server refuses it: a problem+json refusal becomes a failed download in the browser's download list instead of a
 * navigation that would unload the application and stop this tab's export runner (review finding 1).
 */
export function startBrowserDownload(url: string, doc: Document = document): void {
  const anchor = doc.createElement("a");
  anchor.href = url;
  anchor.download = "";
  anchor.rel = "noopener";
  anchor.style.display = "none";
  doc.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
}
