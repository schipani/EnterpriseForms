# Documents section redesign (PG-020) — proposal for approval

Status: **revised proposal with rendered prototypes, not implemented.** The upload defect fix (section 2) is implemented and tested on this branch. The owner approved the visual direction on 2026-12-10 (section 3); the rendered prototypes (section 4) await the owner's approval before the production section changes.

Branch `feat/documents-ux-redesign`, based on the DS-2b head `feat/bl-docsec-01-ds2b` (4c7337ee, PR #140). Inspected on the running acceptance stack `ds2a-accept` (web :8191) on 2026-12-10, as Casey Clerk, at 1440 px and 390 px.

## 1. What the current section does wrong

Observed in the running application:

| # | Problem | Where |
|---|---|---|
| P1 | A weak PIN (123456, 111111, a date) makes a Protected upload sit on "Starting 0 %" for several seconds and then fail with "The authorization authority is unavailable". The person cannot tell that the PIN was the problem. | Begin-upload request (fixed, section 2) |
| P2 | Each new document appears twice: as a "Ready / Dismiss" upload row and again in the table below it, until the person dismisses the upload row by hand. | Upload list + table |
| P3 | Right after an upload, the record re-read often fails once (503 `AWAITING_ARCHIVE`) and the new document appears late, with nothing on screen explaining the wait. | Record projection refresh |
| P4 | The table has 9 columns (file, MIME type, size, version, scan, state, security, uploaded, actions). At 390 px it scrolls horizontally and the actions are off-screen. | Document table |
| P5 | "Clean" and "Ready" badges are shown on every row, so the abnormal states (not in the accepted manifest, scan not clean, Protected and locked) do not stand out. | Table badges |
| P6 | The file type is a raw MIME type (`application/pdf`). | Table |
| P7 | The hidden file input is a second focusable "Choose files" control (two tab stops for one action). | Drop zone |
| P8 | Dropping a file just outside the dashed zone does nothing in the section; in a real browser it can open the file in the tab. The drag highlight flickers when the pointer passes over the button inside the zone. | Drop zone |
| P9 | Rejected files (wrong type, too large, too many) are reported in a separate warning box above the uploads, away from the files themselves. | Warning box |
| P10 | The security panel shows four equal buttons in a row, including the destructive "Remove PIN protection", with no hierarchy. | Security dialogue |
| P11 | Upload phase labels such as "Scanning/encrypting (Received)" and "Finalizing" expose internal stages. | Upload rows |

## 2. Upload defect: diagnosis and fix (implemented)

**Reproduced** on the acceptance stack: a Protected upload with PIN 123456. Network trace: `POST /api/v1/upload-sessions` answered **503 `AUTHORITY_UNAVAILABLE`** three times (the upload manager retried it as transient), then the row showed "The authorization authority is unavailable".

**Root cause.** The Authority correctly refuses the PIN with **400 `DOCUMENT_PIN_SEQUENTIAL`**. The business Authority client (`AuthorityHttpClient.SendAsync`) passes through only 401, 403, 404, 409, 422, 423 and 429 and rewrites every other status to 503. The same defect affected Change PIN and Protect on an existing document.

**Fix (commit 2f1b4e6c).** The six PIN rule codes (`DOCUMENT_PIN_FORMAT_INVALID`, `_ALL_SAME_DIGITS`, `_SEQUENTIAL`, `_REPEATED_PATTERN`, `_DATE_SHAPED`, `_TOO_COMMON`) keep their 400 and code end to end; every other unlisted status still fails closed as 503. The web catalogue already explains each rule in English and French. New contract test `DocumentPinRuleRefusalClientTests` (8 tests) pins both directions and that the business list mirrors the Authority's `DocumentPinRuleCodes.All`. No security check is relaxed: the Authority still decides, and only the status the person sees changes.

Not reproduced: the Secured path, the Protected path with an acceptable PIN, file picker and drag-and-drop onto the zone all completed to Ready on the acceptance stack.

**Live verification is pending** a rebuild of the acceptance API image, which is planned together with the redesign so that the shared stack restarts once.

## 3. Approved visual direction (owner, 2026-12-10)

The owner approved this direction; it supersedes the compact drop zone and the layout first proposed here.

**Visual hierarchy:** 1. section heading; 2. upload area; 3. active uploads and exceptions; 4. document toolbar; 5. document list; 6. contextual document actions. Documents is one complete section: not a table, not only an upload control, not a set of unrelated widgets.

**Empty section.** Generous whitespace; rounded card and drop zone; dashed neutral drop-zone border; large centred cloud-upload icon; prominent heading "Drag and drop your documents here"; "Upload one or more files"; primary **Browse files** button with a folder icon; file types and size limits from the field's effective configuration; muted empty state "No documents yet / Documents added to this record will appear here."; no badges, extra buttons or technical terms. The whole section accepts drops.

**Populated section.** A compact drop zone; a search, filter and sort toolbar; file-type icons from the existing icon library (lucide); the file name as the dominant element; secondary metadata in smaller muted text; security status only where meaningful; Download or Unlock as the primary action; one overflow menu per document; subtle separators; no table headers; no horizontal scrolling; no raw MIME types where a friendly name exists; long names wrap without hiding the actions. Very large files in the owner's sketch represent future capability, not part of this redesign.

**Active uploads.** Progress shown immediately on selection; each file has its own lifecycle, progress and recovery controls. Speed, time remaining and pause/resume appear only where the upload infrastructure really provides them; progress is never invented. After transfer: "Checking and encrypting…", "Adding to the record…", "Upload complete", "Upload failed". A completed upload turns into its permanent document row without duplication.

**Failed uploads.** The error stays with the affected file, in plain language, with a contextual recovery action ("Choose another PIN", "Try again") and "Remove from list". A failure never stops the other uploads.

**Responsive.** One design for desktop, tablet and mobile: metadata and actions stack where needed, the overflow menu stays reachable, file names stay readable, touch targets stay accessible, the toolbar adapts, and nothing scrolls horizontally.

**System.** No separate design system; no hard-coded colours, type or spacing; existing tokens (light and dark) and shared components.

## 4. Rendered prototypes

Rendered on 2026-12-10 from a development-only gallery page in the real web application (`/app/gallery/documents`, `DocumentsPrototypePage.tsx`; route present only in development builds, PG-069/ADR-PB-014), using the shared `@enterpriseforms/ui` components and the design tokens, with synthetic data. The prototype calls no API, uses no upload manager and changes no production document code or security behaviour. Screenshots: `docs/ui/documents-prototype/`.

| # | State | Light | Dark |
|---|---|---|---|
| 1 | Empty section | [01](documents-prototype/01-empty-light.png) | [13](documents-prototype/13-empty-dark.png) |
| 2 | Populated section (locked, unlocked, not yet verified, long name) | [02](documents-prototype/02-populated-light.png) | [14](documents-prototype/14-populated-dark.png) |
| 3 | Drag over the section | [03](documents-prototype/03-dragging-light.png) | |
| 4 | Several active uploads (transferring, paused, checking, adding) | [04](documents-prototype/04-uploading-light.png) | [15](documents-prototype/15-uploading-dark.png) |
| 5 | Failed uploads (weak PIN, refused type, interrupted) beside a completed one | [05](documents-prototype/05-failed-light.png) | [16](documents-prototype/16-failed-dark.png) |
| 6 | Protected upload (security choice and PIN) | [06](documents-prototype/06-protected-upload-light.png) | |
| 7 | Document actions menu | [07](documents-prototype/07-actions-menu-light.png) | |
| 8 | Security management | [08](documents-prototype/08-security-light.png) | [17](documents-prototype/17-security-dark.png) |
| 9 | Version history (current, earlier, removed by retention) | [09](documents-prototype/09-version-history-light.png) | |
| 10 | Mobile 390 px: populated, uploads, failures | [10](documents-prototype/10-mobile-populated-light.png), [11](documents-prototype/11-mobile-uploading-light.png), [12](documents-prototype/12-mobile-failed-light.png) | [18](documents-prototype/18-mobile-populated-dark.png) |
| 11 | Tablet 768 px; mobile 320 px | [19](documents-prototype/19-tablet-populated-light.png), [20](documents-prototype/20-mobile320-failed-light.png) | |

**Checks on the prototypes (synthetic data, development build):** axe (WCAG 2.0/2.1/2.2 A and AA tags) reported no violations for empty, populated, uploading, failed, Protected upload, security and version history, in light and dark, at 1280 px and 320 px (28 combinations). No horizontal scrolling at 320, 390, 768 or 1280 px. The screenshots were inspected visually. Not yet done: zoom at 200 %/400 %, keyboard walk-through, screen readers (NVDA, VoiceOver); these belong to the implementation's evidence.

## 5. Where the prototypes differ from the owner's sketch, and why

| Sketch | Prototype | Reason |
|---|---|---|
| Blue **Browse files** button | Black primary button (white in dark) | The approved default primary is `#111111` with white labels (ADR-PB-014); colours come only from the tokens. An organization's validated brand colour, when set, applies here as everywhere. |
| Larger section heading | The shared `Card` heading | Card headings are one size across the product (UI rule 4Z.2–4Z.5). A larger heading would be a change to the shared Card for every section; not proposed. |
| 1.8 GB and 32.4 GB files | Synthetic sizes within today's 50 MB policy | The sketch's large files are a future capability (owner's note). |
| Speed and time remaining | Bytes done, total, percentage, pause, resume, cancel | The upload manager reports transferred bytes and supports pause/resume/cancel today; it does not report speed. See OD-DUX-6. |
| Search, Filter, Sort | Present | They act on the documents already loaded for the record (at most the field's file limit, 20 here); no new API. Filters: Protected, Needs attention, by type. Sorts: newest, oldest, name, largest. |
| Actions beside the name on narrow screens | Download/Unlock above the menu, in a narrow column | Gives the file name the width; visual order equals tab order. |

At 320 px a very long single word in a file name breaks inside the word (for example "correspondence.p / df") so the actions stay visible; at 390 px and wider it breaks at spaces.

## 6. Components and implementation plan (after approval)

- **Shared UI (`packages/ui`)**, because these are generic controls (UI rule 4Z.4): a `FileDropZone` (large and compact variants, one tab stop, drag-depth counter, the whole host section accepts drops, `prefers-reduced-motion` honoured); an icon and alignment option on `EmptyState`; file-type icons and the new action icons (folder, unlock, replace, pause, resume) added to the shared icon sets instead of being chosen at call sites. Gallery entries for each.
- **Documents feature**: the section, toolbar, document row, upload row and summary, actions menu, security panel and version history rebuilt from the prototype onto the real data: the record projection, the PIN state queries, the app-shell upload manager and the existing PIN, unlock, replace, download and remove flows. The upload row is hidden as soon as the document is in the list (no duplicates); a 503 `AWAITING_ARCHIVE` after commit shows "Adding to the record…" and the list is re-read with backoff.
- **Unchanged:** the upload manager protocol, the PIN API, permissions, the Authority's decisions, the download route, the record page tabs. No security behaviour changes.
- **Language:** every string in the `en` and `fr` documents catalogues, identical keys and parameters, Canadian spelling, OQLF/TERMIUM terms (téléverser, NIP, « Glissez-déposez vos documents ici »).
- **Removal:** the prototype page and its route and lint exemption are deleted once the production section replaces them.

## 7. Decisions for the owner

| ID | Question | Recommendation |
|---|---|---|
| OD-DUX-1 | List rows instead of a table at every width? | Settled by the approved direction: yes. |
| OD-DUX-2 | Remove a completed upload row once its document is in the list? | Settled: yes; the Upload Centre keeps the history. |
| OD-DUX-3 | Check PIN rules in the browser before uploading (a mirror of the Authority's rules)? | No: the server's explanation now arrives within one request, and a mirror can drift from the Authority. |
| OD-DUX-4 | Hide "Clean" and "Ready" on normal rows? | Settled: yes; they remain in version history. |
| OD-DUX-5 | Add `FileDropZone` and the `EmptyState` icon option to the shared UI package? | Yes. |
| OD-DUX-6 | Show transfer speed and time remaining as a browser estimate measured from the real bytes sent (labelled "about")? | Not in this redesign: it is an estimate, not reported by the upload infrastructure. Can be added later as a measured estimate if wanted. |
| OD-DUX-7 | Primary Browse files button: the approved black token, not the sketch's blue? | Yes (ADR-PB-014). |

## 8. Tests and evidence planned for the implementation

- Unit (Vitest): row model (badges only for exceptions, friendly type names, icon choice), search/filter/sort, drop-zone drag depth, upload-row lifecycle including removal once listed, EN/FR key and parameter parity.
- Existing documents tests updated, not deleted.
- Browser (Playwright, isolated stack only, never the developer Vite port): file picker and drop, refused file, several uploads with one failure, Protected upload with a weak then an acceptable PIN (live check of the section 2 fix), unlock and download, replace a Protected document, version history, remove; axe at 320/768/1440 px and 200 %/400 % zoom in light and dark; screenshots for the owner's visual review.
- One rebuild of the shared acceptance stack's web and API images, coordinated with the other DS-2b lanes.
- Visual inspection of the running page before calling it done (UI rule 4Z.6).
