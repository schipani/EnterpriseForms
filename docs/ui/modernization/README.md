# EnterpriseForms Application-wide UI/UX Modernization — proposal (C-256)

Status: **revision 4 (2026-12-11): visual direction approved by the owner with refinements; OD-UX-1..6 resolved; implementation-readiness report in `08-implementation-readiness.md`. No production component, migration or redesign has been implemented; P0 awaits explicit authorization.** Branch `docs/ux-modernization-proposal` on main `f3b48712` (PR #141 merged). Assignment: owner, 2026-12-11. Lead: Fable; Agent 2 (Sonnet) UI inventory and shared components; Agent 3 (Sonnet) designer and record workflows.

## Visual references and scope rule (owner decisions, 2026-12-11)

- **Visual references** for the whole program: the **redesigned Dashboard** (mockup `01-shell-dashboard`; visual direction approved by the owner in revision 3) and the existing **Countries** page (Organization Settings → Catalogues and Availability → Countries). The standard in `03-visual-design-standard.md` generalizes what these two show.
- **Dashboard redesign is in scope in its original form** (B2): same metrics, data, permissions, widgets, refresh behaviour and interactions as today, re-presented with the shared components and tokens. No new Dashboard functionality.
- **Deficiency-driven scope.** Pages that already meet the standard are preserved, not redesigned (G0). The focus is: record pages and form presentation; Form Designer; field properties and configuration; Activity Log; Documents and document management interfaces (the PR #141 upload experience itself stays as approved); administrative and configuration pages that do not yet meet the standard; and the shared patterns (buttons, action hierarchy, containers, pagination, dialogues, menus, side panels, tables, filters).

## Deliverables

| # | Deliverable | File |
|---|---|---|
| 1 | Inventory of UI patterns and inconsistencies | `01-ui-inventory.md` |
| 2 | Consolidated requirements (with class, owner, priority and owner decisions OD-UX-1..6) | `04-requirements.md` |
| 3 | Application-wide visual design standard | `03-visual-design-standard.md` |
| 4 | Visual mockups | `mockups/*.html` (open in a browser) and `mockups/png/*-1440.png`, `*-390.png` |
| 5 | Shared component architecture | `06-shared-component-architecture.md` (assessment in `05-shared-component-assessment.md`) |
| 6 | Phased plan | `07-implementation-plan.md` §1 |
| 7 | Dependencies, migration, risks | `07-implementation-plan.md` §2–4 |
| 8 | Estimates (best / expected / worst) | `07-implementation-plan.md` §5 |
| 9 | Browser acceptance and accessibility criteria per phase | `07-implementation-plan.md` §6 |
| 10 | Active work packages, conflicts and the recommended P0 execution plan | `07-implementation-plan.md` §8–9 |
| 11 | Implementation-readiness report (revision 4) | `08-implementation-readiness.md` |
| — | Designer and record workflow assessment (Activity Log evidence model, section architecture options, field panel) | `02-designer-record-assessment.md` |

## Mockups

| File | Shows |
|---|---|
| `00-design-standard-sheet` | colour, type, spacing, four action weights, badges, disclosure, container rule |
| `01-shell-dashboard` | standard page frame, navigation unchanged, redesigned dashboard (KPI strip, open widgets, same data and refresh) |
| `02-record-page` | compact record header, toolbar, tabs, open details; variants: information panel, overflow menu, PIN-locked, 390 px |
| `03-activity-log` | filters, server paging, grouped activities, field-level change detail with redaction, trust note as disclosure |
| `04-form-designer-sections` | Add section vs Add field, Documents section, section panel; variants: menus and remove confirmation |
| `05-field-properties-panel` | create mode, maintenance with categories, Security category |
| `06-shared-patterns` | list page, sharing side panel, row menu, confirmation, toast, empty state, skeleton |

The mockups are static HTML using the real token values (`mockups/mock.css` copies `tokens.css`); yellow markers are explained under each mockup. They are not application code.

## What needs backend or API work (everything else is visual or frontend)

- Activity Log: cursor paging, page sizes and filter-bound cursors on the record activity route (D5), changed-field identities in `RECORD_UPDATED` metadata (D7, never values), authorization parity for filters, counts and exports (D14), optional metadata search (D6). Before/after comparisons (D8) use the existing per-revision version view; no new read.
- Record header: optional owner display name on the projection (C3), returned only under the existing directory visibility rule.
- Sections: none for option A; additive `sectionType` only for option B (E5, deferred decision).

## Not in scope

Sealed documents, Thoughts (extension point only), C19, M-2 and other deferred security decisions, any change to security, Authority, permission, encryption, PIN, audit integrity, published forms or historical records.

## Reviewing the gallery locally

```
cd "docs/ui/modernization/mockups"
node serve.mjs 4173
```

Then open <http://127.0.0.1:4173/gallery.html>. The gallery has the seven interactive mockups with desktop (1440 px, scaled to fit) and mobile (390 px) previews, existing-vs-proposed comparisons, the owner decisions with options and recommendations, the shared-component approach for the Dashboard, the concurrency plan and the estimates. Stop the server with Ctrl+C.

Comparisons use captures of a running stack stored in `mockups/existing/` (ignored by git because they show stack data). To refresh them, sign in to a running dev or acceptance stack and capture the routes listed in `gallery.html` (`pairs`) at 1440 and 390 px; the capture script used on 2026-12-11 ran Playwright from `src/frontend` against the acceptance stack on port 8191 with read-only navigation only.
