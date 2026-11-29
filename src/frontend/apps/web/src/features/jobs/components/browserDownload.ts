/**
 * Browser-native download (WP-0 §3.9, CLAUDE-DESIGN §6.3): the browser navigates to the same-origin content URL with the session cookie
 * and streams the file to disk. No script reads the body, so plaintext never enters JavaScript memory; the server names the file.
 */
export function startBrowserDownload(url: string, doc: Document = document): void {
  const anchor = doc.createElement("a");
  anchor.href = url;
  anchor.rel = "noopener";
  anchor.style.display = "none";
  doc.body.appendChild(anchor);
  anchor.click();
  anchor.remove();
}
