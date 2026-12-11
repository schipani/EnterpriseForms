# Documents section redesign (PG-020)

Status: **implemented on this branch (draft PR #141, do not merge), awaiting owner review and merge approval.** The owner approved the prototypes with thirteen refinements on 2026-12-10; section 9 records how each was implemented, the deviations, the evidence and the open items. Not merged, not deployed.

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
| OD-DUX-6 | Show transfer speed and time remaining as a browser estimate measured from the real bytes sent? | **Decided by the owner (2026-12-10): yes**, smoothed, from acknowledged bytes and active transfer time only, never fabricated, server processing excluded. Implemented (section 9.2). |
| OD-DUX-7 | Proposed wording for approval: "Primary actions, including Browse files, use the approved primary token (#111111 with a white label in the light theme; the light-on-dark primary in the dark theme), per ADR-PB-014, not the sketch's blue. An organization's validated brand colour, when set, still applies." | **Recommend approval.** It is the existing behaviour of every primary button; the implementation already follows it, so approving it changes nothing. Awaiting the owner. |

## 8. Tests and evidence planned for the implementation

- Unit (Vitest): row model (badges only for exceptions, friendly type names, icon choice), search/filter/sort, drop-zone drag depth, upload-row lifecycle including removal once listed, EN/FR key and parameter parity.
- Existing documents tests updated, not deleted.
- Browser (Playwright, isolated stack only, never the developer Vite port): file picker and drop, refused file, several uploads with one failure, Protected upload with a weak then an acceptable PIN (live check of the section 2 fix), unlock and download, replace a Protected document, version history, remove; axe at 320/768/1440 px and 200 %/400 % zoom in light and dark; screenshots for the owner's visual review.
- One rebuild of the shared acceptance stack's web and API images, coordinated with the other DS-2b lanes.
- Visual inspection of the running page before calling it done (UI rule 4Z.6).

## 9. Implementation (2026-12-10)

Commits on `feat/documents-ux-redesign`: `2f1b4e6c` (PIN-rule 400 fix), `69932e6a` (proposal), `70ea9288` (prototypes), `d2f76974` (the section), `68a77adf` (long-name clamp, single upload summary announcement), `16838d18` (focus return after menu-opened dialogues), `e50337f6` (prototype page removed), `c7006118` (this record), `ff6454a0` (fixes from the independent reviews, 9.8). Screenshots of the running implementation: `docs/ui/documents-implementation/`.

### 9.1 Building blocks

- **Shared UI (`packages/ui`)**: `FileDropZone` and `useFileDrop` (large/compact, one tab stop, drag-depth counter, drops on the whole section), `FileTypeIcons`/`fileKindOf`/`fileExtension`, `RadioGroup appearance="cards"` (option cards with icon and description), `ProgressBar labelHidden`, `OverflowMenu` checked items.
- **Documents feature**: `DocumentCollection` (the record adapter), `DocumentRow`, `UploadList` (upload rows and failed cards), `DocumentsToolbar` (search, filter, sort), `VersionHistoryDialog`, restyled `DocumentSecurityDialog` and `UploadSecurityDialog`; models `documentList`, `uploadConfirmation`, `transferEstimate`, `format`. `DocumentSecurityBadge` removed (its information is in the row).
- **Unchanged**: the upload manager protocol, the PIN API, permissions and the Authority's decisions, the download route, the record page tabs. No server change beyond the section 2 fix.

### 9.2 The owner's refinements

| # | Refinement | Implementation |
|---|---|---|
| 1 | Failed cards neutral | Neutral surface and border; only the warning icon and "Upload failed" are red (`40-weak-pin-failed-1280.png`, `30-mobile-uploading.png`). |
| 2 | Mobile progress bar full width | The bar sits under the name and controls across the whole row at every width. |
| 3 | Long names | Two-line clamp below 640 px with a "Show the full name" / "Show less of the name" toggle, shown only when the name is actually clamped (measured), plus a `title`. The accessible name is always the full name, extension included (`26-mobile-320.png`, `26b-mobile-320-fullname.png`). |
| 4 | Secured / Protected as option cards | `RadioGroup` card appearance, keyboard and screen-reader behaviour of a radio group (`10`, `11`, `29`). |
| 5 | Security texts | Rewritten against the permission model: Secured = "People whose access to this record includes the document can open it" (record access alone does not open every document: scoped shares are per document); Protected adds the PIN, and an unlock is per person and session. Same corrections in French. |
| 6 | Speed and time left (OD-DUX-6) | `transferEstimate.ts`: time-weighted moving average (5 s window) of acknowledged bytes over time spent in the Transferring phase only. Pauses, retries, interruptions and drops in acknowledged bytes reset the sample; nothing is shown until 2 s and two samples of evidence; "Stalled" after 15 s without progress; finalizing, scanning and encryption are not part of the estimate. Shown as "8.0 MB of 12.0 MB · 759.6 KB/s · less than a minute left". |
| 7 | OD-DUX-7 wording | Section 7 above; awaiting the owner. |
| 8 | Limits and growth | See 9.3. |
| 9 | Reuse | See 9.4. |
| 10 | Upload rows disappear only when confirmed | `confirmedInRecord`: the row leaves only when the item is Ready and the record's own projection lists the document in the accepted manifest, not removed, at or beyond the uploaded version. Until then "Adding to the record…", with the list re-read at 1, 2, 4, 8 then every 15 s and a Refresh-list action after eight attempts. A confirmed upload hidden by the current search or filter is counted in a note with "Clear search and filter". |
| 11 | Version history | Each version states what it is; versions removed under retention, never added to the record, or not clean have no download. The document's level applies to all versions: while a Protected document is locked the dialogue offers Unlock, not per-version downloads (`22-history-1280.png`). |
| 12 | PIN error fix live | Verified 2026-12-10 against an isolated API container built from this branch (see 9.5): PIN 123456 → `400 DOCUMENT_PIN_SEQUENTIAL` → failed card with the rule text and "Choose another PIN" → retry with an acceptable PIN uploads the same file as Protected · Locked (`40`, `41`, `42`). |
| 13 | Accessibility | See 9.5. |

### 9.3 The 20-document limit and growth (refinement 8)

- **20 is configuration, not architecture.** It is the field's `upload.maxFiles` in the form layout, set by the designer. The server accepts 1 to 100 (`FormLayout.cs` line 848) and 500 MB per file (`FormLayout.cs` line 848, `UploadSessionHandlers.MaxSizeBytes`). The section reads the limit from the policy and shows "6 of 20 documents".
- **Hundreds of documents** need, outside this redesign: a raised layout ceiling (a decision, with performance evidence per ADR-PB-009), server-side paging and name search on the documents list (today the record projection returns every document, and search/filter/sort run in the browser), and virtualised rendering. The toolbar, filter and sort already behave as they would over a paged source; the list model is the only part that changes.
- **Files over 30 GB** are an infrastructure change, not a UI one: the 500 MB ceiling, the chunked session lifetime, the malware scanner's object-size limits, streaming encryption and blob tiers would all have to be re-engineered and re-proved. The upload rows already show sizes in GB and estimate time over long transfers, so the section itself needs no redesign.

### 9.4 Reuse, including messaging (refinement 9)

The section is composed, not monolithic. Generic parts live in `packages/ui` (drop zone, file icons, option cards, progress, menus). The documents feature exports `DocumentRow`, `UploadList`, `DocumentsToolbar`, `VersionHistoryDialog` and the list, confirmation and estimate models through its public index. `DocumentCollection` is only the record adapter: it binds them to the record projection, the record's upload policy and the record's permissions. A future messaging adapter (BL-MSG-01) would bind the same parts to a message's attachments and its own authorization, with no copy of the controls. Security decisions stay on the server in either case.

### 9.5 Evidence

- **Full frontend check** (`npm run check`: lint, typecheck, Vitest, both builds) at `42165192`: **232 test files, 1,694 tests passed**, exit 0. The documents feature alone: 7 files, 50 tests, including record isolation (9.9).
- **Vitest**: documents feature and i18n catalogues 115 tests passing after the review fixes; before them, the documents feature had 42 (8 model, 7 upload-section, 10 collection security including the new focus-return test, existing PIN, retention and French tests updated). The focus-return test fails without the fix. `npm run typecheck` and ESLint clean; Canadian spelling check clean.
- **Live run** (Vite against the branch API, 2026-12-10, as Casey Clerk): four files at once under a 1.5 MB/s throttle with speed and time left, pause and resume, a refused `.docx` as a failed card, rows held on "Adding to the record…" through `503 AWAITING_ARCHIVE` until listed, no horizontal scrolling at 320, 390 and 1280 px in light and dark.
- **Isolated API for item 12**: a second container from image `enterpriseforms/api:docs-ux` on the acceptance networks with the same configuration, on 127.0.0.1:5391 and without the shared `api` alias, so the shared stack and the other DS-2b lanes were untouched. Removed after the check.
- **axe (WCAG 2.0/2.1/2.2 A and AA)** on the live section: 320, 768 and 1440 px, light and dark, for the list, the row menu, the filter menu, version history, security and the upload security choice: **36 of 36 clean**.
- **Zoom**: 200 % and 400 % of a 1280 px window (640 and 320 CSS px): no horizontal scrolling; the security dialogue scrolls vertically at 400 % (`50-zoom-*.png`, `51-zoom-*.png`).
- **Keyboard only**: the drop zone is one stop (Browse files); every row has a named primary action and a named menu; menus open with Enter and close with Escape returning to their button; dialogues trap focus and, after a fix, return focus to the row's menu button (history, security, remove) or its Unlock/Download button (unlock).
- **Screen reader**: checked through the accessibility tree only (names, roles, the single `role=status` upload summary, the list label, label-in-name). **No real NVDA or VoiceOver session was run**; that remains a manual check for the owner or a reviewer.

### 9.5a Review fixes verified live

The option-card focus ring renders (3 px solid, focus colour) and the radio's name is its title, with the description as its description (`60-option-card-focus-320.png`). The "Show the full name" toggle is 24 px high and named with the file name.

### 9.6 Deviations from the approved prototypes

- The size, version and date line is shown on every width, including mobile (the prototype dropped the date on phones); it wraps instead.
- Under the two-line clamp the extension is not kept visible separately; the full name with its extension is in the toggle, the `title` and the accessible name.
- The search, filter and sort toolbar appears only when there are at least two documents, or while a search or filter is active.
- Version history shows the document's security level for all versions: there is no per-version security level in the data model.
- The retry PIN dialogue asks for the PIN once, as in DS-2b; the first choice is confirmed twice.
- The section's heading is the field's own label (for example "Evidence"), not "Documents"; the prototypes used synthetic data.
- The drop zone shows the accepted types, size and count under the Browse button on every width (the prototype showed them only on mobile), because the policy is the field designer's and differs per field.
- The upload summary reads "Uploads · 1 failed" instead of "1 of 4 uploaded · 3 failed"; completed uploads leave the list once their document is confirmed (refinement 10), so a running "of" total would count rows the person no longer sees.
- Failed cards are neutral with a red icon and status (refinement 1), not the prototype's red surface.
- The PIN rule sentences end without a full stop ("… Choose a less predictable PIN"). They are DS-2b's shared error catalogue (`errors.code.DOCUMENT_PIN_*`), used elsewhere too; left unchanged here to avoid a conflict with PR #140, and noted for that catalogue.

### 9.7 Open items

- **Manual NVDA or VoiceOver session**: outstanding; checklist in 9.12.
- **Upload manager, pre-existing (DS-2b), not changed here**: [#142](https://github.com/schipani/EnterpriseForms/issues/142). A retry of an upload whose server session ended re-reads that ended session; Pause does not stop the chunk already in flight, so a paused upload can advance by one chunk (4 MB). The section offers "Choose the file again" for ended sessions, so nobody is sent round the loop.
- **Application header at 400 % zoom, app shell, not changed here**: [#144](https://github.com/schipani/EnterpriseForms/issues/144). Once the page is scrolled, the compact header places Sign out outside a 320 CSS px viewport (WCAG 1.4.10). The section itself has no horizontal scrolling at 400 %.
- **Future capabilities, not in this change**: [#143](https://github.com/schipani/EnterpriseForms/issues/143) (hundreds of documents, uploads over 30 GB, organization-level upload restrictions, message attachments up to 2 GB, document viewing, playback and transcripts), with [#47](https://github.com/schipani/EnterpriseForms/issues/47) (large uploads) and [#138](https://github.com/schipani/EnterpriseForms/issues/138) (Thoughts AI integration). Section 9.3 explains why each needs work outside this section.
- **Estimate limits accepted as minor**: the first sample after a resume includes the time to re-read already-sent chunks (speed under-reported, never inflated); a pause and resume inside one render can leave one low sample.
- **DS-2b browser acceptance spec**: adapted and passing after integration (9.14, 9.15).
- **PIN rule sentences** lack a final full stop in DS-2b's shared catalogue (9.6).

### 9.8 Independent reviews (2026-12-10)

Three reviewers, each working from the code and the owner's requirements rather than from this record: UI/accessibility, upload reliability, security regression. They ran read-only, against the code and the isolated live page.

- **Security regression: no blocker.** Every action is gated as before 4c7337ee or more strictly. Version download now also needs a clean scan, and a PIN-reset document no longer offers Download. Protected downloads still re-check the unlock. No PIN or unlock reaches storage, a URL, a query key or a message. Search and filter run only over documents already delivered. The backend change turns only the six PIN-rule 400 codes into 400s; every other Authority failure still fails closed as 503. On the reviewer's questions: the Authority does revoke a document's unlocks on a PIN change (`CommandPlanner.DocumentPin.cs`), so "Current unlocks end" is accurate; "Every document is encrypted" matches the product floor (ADR-PB-004). The Unlock button now reappears once a lockout time has passed instead of staying hidden. The server still enforces the lockout, so this was kept.
- **Upload reliability: no blocker. Four important findings, all fixed in `ff6454a0`:** a row stuck forever for a removed document, a shared back-off counter, a retry offered for ended sessions, and a drop replacing a pending batch. The minor findings on the estimate were also fixed (burst merging, chunk-proportional stall, stall before the first acknowledgement, tracker pruning). The rest are recorded in 9.7.
- **UI/accessibility: no blocker. Two important findings, both fixed:** the name toggle's target size and its duplicate names, and failures not announced. Minor findings fixed: option-card names, and the divider token. The reviewer's note on the Filter trigger was checked and needed no change: a custom trigger keeps its visible text as its name. The compact drop zone stays an unnamed container, since its only keyboard control is the named Browse button.

### 9.9 Record isolation (final acceptance, 2026-12-10)

The router keeps the record page mounted when only the record changes, and the section was keyed by field only, so state could carry from one record to the next. The section is now keyed by record and field in both places: `RecordPage.tsx` and inside `DocumentCollection` itself, so another caller cannot reintroduce the defect (`bf70c82c`).

`DocumentCollection.isolation.test.tsx` (2 tests) moves between two records of the same form and field, once with the page's key and once with a field-only key. Before it moves, it dirties record A with a search, the Protected filter, a refused file card and an open security choice for pending files. It then checks that record B starts clean, that each record's uploads stay with it, and that no file is queued for the wrong record. The field-only case fails without the fix.

Live: moving to record B during an upload on record A showed none of A's uploads on B; back on A, the search was clear and the upload had finished and was listed.

### 9.10 Several files at once: one security choice per batch

When several files are chosen or dropped together, the security dialogue asks **once** for all of them ("This applies to 3 files"). The chosen level, and the PIN for Protected, apply to every file of that batch (`UploadSecurityDialog` returns one choice; `confirmSecurity` queues every pending file with it).

- **To give files different levels**, upload them in separate batches. There is no per-file choice inside one batch. That keeps the dialogue short and avoids a PIN being applied to the wrong file by mistake.
- **One PIN for a Protected batch** means every file in it opens with the same PIN. Each file is still a separate document with its own unlocks; changing the PIN of one later does not change the others.
- **A refused PIN** fails every file of the batch that carried it. Each failed card offers "Choose another PIN" for its own file only.
- **A replacement** keeps the document's existing level and asks for no level; a locked Protected document asks for the unlock first.
- A drop while a security choice is still open is ignored, so a second batch never replaces the first one's pending files.

### 9.11 Upload lifecycle verified live (2026-12-10)

Run as Casey Clerk on the acceptance API through a separate Vite server of this branch (:5208). The shared acceptance web and API were not rebuilt or restarted.

| Case | Result |
|---|---|
| Several uploads at once | 3 files: 2 transferring, 1 waiting, each with its own progress, then listed. |
| Pause and resume | Works. While paused, progress advanced by one chunk (4 MB to 8 MB) because the chunk already in flight was acknowledged ([#142](https://github.com/schipani/EnterpriseForms/issues/142)); resume continued from there with nothing lost or duplicated. |
| Cancel | "Upload cancelled", removable from the list; no document was created. |
| Interrupted connection | 10 s offline during a transfer; the upload resumed by itself and the document was listed. |
| Delayed projection | Rows stayed on "Adding to the record…" until the document was listed; no row left before its document was listed; one projection 503 was absorbed. |
| Protected upload | Listed as "Protected · Locked". |
| Replacement, Secured | Version 2; the row takes the new file's name. |
| Replacement, Protected | Asked for the unlock first, kept the Protected level, created version 2; version history showed both versions, with downloads offered while unlocked. |
| Moving to another record | See 9.9. |
| Weak PIN, then an acceptable PIN | See section 2 and refinement 12. |

### 9.12 Manual screen-reader checklist (outstanding)

To be run with NVDA (Windows, Firefox or Chrome) or VoiceOver (macOS, Safari) at 1440 px and at 320 px, in English and French. For each step, record what is announced and pass or fail.

1. Tab into the section: the Browse button is announced as "Browse files for Evidence, button"; there is no second stop for the drop area.
2. Browse to the documents list: it is announced as a list named after the field, with its number of items.
3. On a row: the name is read in full with its extension, even when it is clamped on screen; then the size, version and added date; a Protected row says "Protected · Locked" or "Protected · Unlocked until …".
4. The row's primary button is announced as "Download {name}" or "Unlock {name}"; the menu button as "More actions for {name}". The menu opens with Enter, items are read with their names, Escape returns to the button.
5. At 320 px, on a clamped name: "Show the full name: {name}, button" expands; then "Show less of the name: {name}".
6. Choose three files: the security dialogue is announced with its title and "This applies to 3 files"; the Secured and Protected cards are read as radio buttons with their descriptions; arrow keys move between them.
7. Protected with mismatched PINs: "The two PINs do not match" is announced; Upload is disabled.
8. During the uploads: the summary is announced politely, at most once per change, not on every progress tick; progress bars have names.
9. A refused PIN: the failure is announced once, with the file name; "Choose another PIN" is reachable and its dialogue names the file.
10. Search, filter and sort: "{count} documents shown" is announced after each change; "No documents match the search or filter" when empty.
11. Version history, Security and PIN, Unlock and Remove dialogues: each title is read; focus is trapped; on closing, focus returns to the row's menu button (or the Unlock or Download button after unlocking).
12. Unlock with a wrong PIN: the generic message is announced, without a number of attempts.
13. Repeat steps 1, 3 and 6 in French: names and descriptions are read in French, with no English left over.

### 9.13 Final screenshots against the approved design

The 24 screenshots in `docs/ui/documents-implementation/` were compared with the approved prototypes in `docs/ui/documents-prototype/` (populated, failed, security, mobile and dark). Layout, hierarchy, icons, row actions, option cards and the security dialogue match. The deviations are listed in 9.6. One defect was found and fixed: at 390 px and 320 px the added date broke across lines in the middle of the date ("2026-" / "12-10"). It now wraps as a whole (`b8ed8b04`), checked live at both widths with no horizontal scrolling.

### 9.14 Integration with DS-2b (PR #140)

This branch is based on the DS-2b head 4c7337ee. DS-2b has since moved to 94c94678 (10 commits: seeding, Stage B fixtures, a browser acceptance spec and small Documents API and designer changes).

**Trial merge (local only, not pushed)**: `origin/feat/bl-docsec-01-ds2b` (94c94678) merges into this branch without conflicts. The full frontend check on the merged tree (lint, typecheck, Vitest, both builds) passed: **232 test files, 1,695 tests**, exit 0. The extra test comes from DS-2b. No browser spec or Stage B run was made on the merged tree.

**Browser specs.** The redesign changes names that browser specs relied on:
- On this branch, `accused-workflow.spec.ts` and `form-management.spec.ts` now use the list rows, the named Download buttons and the separate "n of m documents" count (`42165192`). The hidden file input is named "Choose files for {label}" again, so the upload steps are unchanged. The new names were checked against the live page; the specs themselves were not run, because the isolated test stack currently running belongs to the DS-2b lane.
- DS-2b's `ds2b-document-security.spec.ts` (9/9 on ds2a-accept against the old section) must be adapted after integration:

| Old (DS-2b spec) | Redesigned section |
|---|---|
| dialogue "Choose the document security" | dialogue "Choose document security" |
| button "Retry with PIN" after a refused PIN, dialogue "Enter the PIN again" | button "Choose another PIN" on the failed card, dialogue "Choose another PIN" (a refused rule); "Enter the PIN again" when the PIN was not kept |
| `rowheader` / `row` named after the file | list item in the list named after the field, filtered by file name |
| text "Protected, locked" / "Protected, unlocked until" | "Protected · Locked" / "Protected · Unlocked until …" |
| row button "Unlock" / "Download" | "Unlock {name}" / "Download {name}"; in the menu "Unlock" / "Download" |
| menu "Document security" | "Security and PIN" (Protected) or "Security" (Secured) |
| menu "Versions", dialogue "Versions of {name}" | "Version history", dialogue "Version history" |
| menu "Replace" | "Replace with a new version" |

**Sequence**: see the final acceptance report and the PR description.

### 9.15 Final integration and owner acceptance (2026-12-11)

**Reconciliation.** DS-2b (#139, #140) was squash-merged, so the branch was moved with `git rebase --onto origin/main 4c7337ee`. The one commit that duplicated main (the PIN-rule 400 fix, now `IsDocumentPinRefusal`) was skipped; the old head is kept as `backup/docs-ux-pre-rebase-b74bde91`. The only DS-2b change to Documents code since the base was the wording of the "Processed" version state; the redesign replaces that component, so nothing was lost. Final head before the merge: `b4893381`.

**Commits added after the rebase:**
- `898ba2a0`: the DS-2b browser specs (`ds2b-document-security`, `ds2b-dialogs-a11y`) moved to the redesigned selectors. The assertions are not weakened and some are stricter: a refused-PIN upload must leave no document row; a locked history must show no version download; a replacement must show "Version 2".
- `e1659098`: refreshed the manifest digest of `scripts/ci/canadian-spelling.json` (the specification check failed on it).
- `2d420367`: the Secured/Protected option cards' radio now covers its card. It was a one-pixel hidden input, so a pointer aimed at the radio (voice control, automation) landed on the card's label.
- `8d39345f`, `b4893381`: **web container proxy.** nginx's default 1 MB request-body limit rejected every 4 MB upload chunk of a file larger than 1 MB with an HTML 413 page, shown as "Upload failed: the server sent an unexpected response". The limit is now `client_max_body_size 5m` (the API's own Kestrel bound), and `proxy_request_buffering off` stops nginx writing not-yet-encrypted chunks to a temporary file. This defect pre-dated the redesign and was found by the owner during manual review; the browser specs run through the Vite proxy, which has no limit, and did not cover the nginx path.

**Test evidence.**
- Full frontend check (`npm run check`) on the rebased branch: **232 test files, 1,695 tests passed**, exit 0.
- Browser specs on a fresh disposable stack (`docsux-accept`, built from `2d420367`; synthetic development step-up on that stack only, by owner decision), `--workers=1`:

| Spec | Result | Duration |
|---|---|---|
| `ds2b-document-security` | 9 of 9 passed | 2.4 min |
| `ds2b-dialogs-a11y` | 8 of 8 passed | 19.4 min (the Readmit test waits through two 15-minute lockouts) |
| `accused-workflow` | 2 of 2 passed | 1.8 min |
| `form-management` | 3 of 3 passed | 1.5 min |
| `ds2b-lifecycle` | 4 of 4 passed in two runs | 1.2 min |

  The import and migration tests belong to different personas (`clerk` and `acc-owner-1`), hence two runs. A first round on the same stack failed at the Protected radio (the defect fixed in `2d420367`); its failures and the language-preference leftovers are explained in the logs and are not repeated here.
- Live checks on the stack through the web container (port 8291), as `clerk`: dragging shows "Release to upload"; a dropped PNG opens the security dialogue and is added as Version 1; a dropped `.exe` shows the "Upload failed" card with "This type of file is not accepted here. Accepted: PDF, PNG, or JPEG" and "Remove from list"; a 9 MB PDF (three chunks, all 200) shows "Starting", "4.0 MB of 9.0 MB", "Checking and encrypting…", "Adding to the record…" and ends as "PDF · 9.0 MB · Version 1", with no request body written to disk by nginx. The upload progress of the small files was too brief to capture.
- GitHub CI on `b4893381`: .NET build/architecture/contract tests, frontend, specifications, Docker Compose profiles and CodeQL (actions, C#, JavaScript/TypeScript, Python) all passed. One .NET job run on `2d420367` failed on `SweepSchedulingTests.APassLongerThanTheIntervalIsFollowedBackToBackAndNeverOverlapsTheNextPass` (an Authority timing test; this branch changes no backend code) and passed on re-run.
- Not run: Stage B (not authorized); the manual NVDA or VoiceOver session (checklist in 9.12, still outstanding).

**Preserved evidence** (in this repository): `docs/ui/documents-acceptance/logs/` (Playwright logs of every spec run, the lifecycle seed output, stack initialization) and `docs/ui/documents-acceptance/screenshots/` (live drag, drop, failure and upload captures). The earlier 24 section screenshots remain in `docs/ui/documents-implementation/`. The full Playwright result folders (traces and failure captures of both rounds) stay with the acceptance stack in `C:/t/docsux-accept/e2e-logs/` and are not committed.

**Owner acceptance.** On 2026-12-11 the owner reviewed the redesigned upload experience manually on the acceptance stack and approved it, and authorized merging PR #141.

## 10. Outstanding UI/UX requirements (backlog; not implemented)

Recorded at the owner's acceptance of this redesign. Neither item is started.

1. **Specialized section architecture**: [#147](https://github.com/schipani/EnterpriseForms/issues/147). Document Collections as first-class sections in the Form Designer; a reusable section architecture that also accommodates the upcoming Thoughts section ([#138](https://github.com/schipani/EnterpriseForms/issues/138)); a clear distinction between ordinary fields and specialized sections; assessment of the existing individual Document (File) field capability and its dependencies before any removal or migration is proposed; existing published forms, records, permissions and document security preserved.
2. **Field creation and maintenance redesign**: [#148](https://github.com/schipani/EnterpriseForms/issues/148). The Add Field dialogue is excessively long and technically cluttered. Explore a unified field properties panel with general, appearance, validation, security and advanced settings kept apart; simpler initial creation; field keys generated from display names, validated, and overridable before creation; progressive disclosure of technical explanations without weakening any security requirement; one consistent experience for creating and maintaining fields.
