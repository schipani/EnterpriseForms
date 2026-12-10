# Documents section redesign (PG-020) — proposal for approval

Status: **proposal, not implemented.** The upload defect fix (section 2) is implemented and tested on this branch. The visual redesign (sections 3 to 9) waits for the owner's approval.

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

## 3. Design principles

1. One section, one job: get documents in, see them, open them.
2. Normal states are quiet; only exceptions get a badge.
3. Every action on a document lives in one contextual menu; the row's primary action is what the person most likely wants (Download, or Unlock when locked).
4. Feedback starts the instant a file is chosen and ends with the document in the list, never as a separate leftover row.
5. No security behaviour changes: the Authority still decides levels, unlocks, replace and download; the browser only presents.

## 4. Layout (desktop, 1024 px and wider)

```
┌ Case documents ─────────────────────────────── 2 of 20 ─┐
│ ┌───────────────────────────────────────────────────────┐ │
│ │            ⬆  Drag files here or  [Choose files]       │ │
│ │   PDF, PNG or JPEG · up to 50 MB each · scanned and     │ │
│ │   encrypted before they become available                │ │
│ └───────────────────────────────────────────────────────┘ │
│                                                           │
│  Uploading 2 files                                        │
│  📄 report.pdf      ███████████░░░░ 68 %     [Pause] [✕]  │
│  📄 scan.png        Checking and encrypting…              │
│  📄 notes.docx      ⚠ Word files are not accepted here.   │
│                                    [Remove from list]     │
│                                                           │
│  📄 sample.pdf                          🔒 Locked [Unlock] ⋯│
│     PDF · 191 B · Version 1 · Added 2026-12-10, 09:07    │
│  📄 dropped.pdf                                [Download] ⋯│
│     PDF · 191 B · Version 3 · Added 2026-12-10, 09:07    │
└───────────────────────────────────────────────────────────┘
```

- The card title keeps the field label and the count (`2 of 20`).
- The documents are a list of rows (two lines each), not a 9-column table. Line 1: type icon, file name, exception badges, primary action, actions menu. Line 2 (muted, smaller): friendly type, size, version, added date.
- Badges appear only for exceptions: `Protected` (lock icon, with "Locked" or "Unlocked until 09:42"), `Processing`, `Not yet verified` (not in the accepted manifest), `Scan failed` (any verdict other than Clean), `Removed by retention` in history. "Clean" and "Ready" are no longer shown on normal rows; they remain in the version history.
- Friendly type from the detected content type: PDF, PNG image, JPEG image, Word document, and so on; an unknown type shows its MIME type.

## 5. Narrow screens (below 640 px) and zoom

```
┌ Case documents      2 of 20 ┐
│ ┌──────────────────────────┐ │
│ │  ⬆ [Choose files]         │ │
│ │  PDF · up to 50 MB each   │ │
│ └──────────────────────────┘ │
│ 📄 sample.pdf             ⋯ │
│    🔒 Locked                 │
│    PDF · 191 B · Version 1   │
│    [Unlock]                  │
└──────────────────────────────┘
```

- No horizontal scrolling at 320 px, 768 px, 1440 px, 200 % and 400 % zoom.
- On touch screens the zone shows only "Choose files" (drag text hidden where dragging files is not possible).
- Row content wraps; the primary action moves under the metadata; the menu button stays at top right with a 44 × 44 px target.

## 6. Upload feedback

| Moment | What the person sees |
|---|---|
| Files chosen or dropped | Rows appear at once under "Uploading N files", each with its name and size. A polite screen-reader announcement: "2 files added to the upload queue". |
| Not accepted (type, size, count) | That file's row shows the reason in red with "Remove from list". The other files continue. No separate warning box. |
| Field allows Protected | The security choice opens first (section 8). |
| Transferring | Progress bar with percentage; Pause and Cancel. |
| Server processing | "Checking and encrypting…" with an indeterminate indicator (replaces "Scanning/encrypting (Received)" and "Finalizing"). |
| Waiting for the record to be readable (503 `AWAITING_ARCHIVE`) | "Adding to the record…"; the list is refetched with backoff until the document appears. |
| Done | The upload row disappears as soon as the document is in the list, and the new list row is briefly highlighted. Announcement: "report.pdf added". |
| Failed | Red row with the reason from the error catalogue (for example "The PIN cannot be a run of consecutive digits. Choose a less predictable PIN") and the right recovery: **Try again**, **Choose another PIN** (Protected), or **Unlock and try again** (replacement of a Protected document). |
| Several files | A summary line: "3 of 4 uploaded · 1 failed". |

Uploads still run in the app-shell upload manager, so leaving the page does not stop them; the Upload Centre keeps the full history.

## 7. Actions menu (one per document)

Order, showing only what the person is permitted to do (advisory; the server decides):

1. **Download** — or **Unlock** when the document is Protected and locked (also the row's primary button).
2. **Replace with a new version** — the same file picker; a Protected document asks for its PIN first (existing unlock flow).
3. **Version history**
4. **Security and PIN** (Protected) or **Security** (Secured).
5. separator
6. **Remove** (danger colour; asks for a reason, as today).

Uses the shared `RowActions`/`OverflowMenu`; no new menu component.

## 8. Security, PIN, unlock

- **Security choice on upload** keeps the existing dialogue but is clearer: two option cards (Secured, Protected) with one-line explanations; the PIN fields appear only under Protected; the rule hint stays visible ("6 to 12 digits. Avoid dates, one repeated digit and runs such as 123456."); the button reads "Upload 1 file" / "Upload 3 files".
- **Unlock** dialogue unchanged in behaviour; the title gains the lock icon and the chosen duration is remembered for the session.
- **Security panel** is restructured: a status sentence at the top ("Protected — locked for you. Enter the PIN to open it."), the primary action (Unlock, or Download when unlocked), then secondary actions as a list (Change PIN, Readmit a person), and finally a separate "Danger zone" with **Remove PIN protection** and its consequence.
- **Version history** becomes a simple list: "Version 3 · Current", name, size, date, scan result, Download (or "Removed by retention"). Protected versions keep the unlock-first behaviour.

## 9. Accessibility, language, components

- WCAG 2.2 AA: one tab stop for the zone button (the hidden input gets `tabIndex=-1` and `aria-hidden`); the whole card accepts drops (`preventDefault` on the card, a drag-depth counter to stop flicker); live region for upload milestones; every icon has a text equivalent; focus returns to the row's menu button after a dialogue closes; contrast from the design tokens only.
- English and French text for every new string, identical keys and parameters, Canadian spelling and OQLF terminology (« téléverser », « NIP », « Glissez des fichiers ici ou »).
- Shared components only: `Card`, `Button`, `ProgressBar`, `Badge`, `RowActions`/`OverflowMenu`, `Dialog`, `RadioGroup`, `TextInput`, `EmptyState`, `StatusMessage`. One new shared component, `FileDropZone`, goes into `packages/ui` (no business dependency) and gets a gallery entry, because a drop zone is a generic control (UI rule 4Z.4).
- Unchanged: the upload manager protocol, the PIN API, permissions, the Authority's decisions, the download route, the record page tabs.

## 10. Decisions for the owner

| ID | Question | Recommendation |
|---|---|---|
| OD-DUX-1 | Row list instead of the table on desktop too? | Yes: one layout for all widths. |
| OD-DUX-2 | Remove completed upload rows automatically once the document is in the list? | Yes; the Upload Centre keeps the history. |
| OD-DUX-3 | Check the PIN rules in the browser before upload (a mirror of the Authority rules, for faster feedback)? | No for now: the server message now arrives within one request, and a mirror can drift from the Authority. |
| OD-DUX-4 | Hide "Clean" and "Ready" on normal rows? | Yes; show them in the version history. |
| OD-DUX-5 | Add `FileDropZone` to the shared UI package and gallery? | Yes. |

## 11. Tests and evidence planned

- Unit (Vitest): row model (badges only for exceptions, friendly types), drop-zone drag depth, upload-row lifecycle including auto-removal, EN/FR key parity.
- Existing documents tests updated, not deleted.
- Browser (Playwright, isolated stack only): file picker and drop, rejected file, Protected upload with a weak then a valid PIN, unlock and download, replace a Protected document, version history, remove; axe at 320/768/1440 px and 200 %/400 % zoom; screenshots for visual review.
- Visual inspection of the running page before calling it done (UI rule 4Z.6).
