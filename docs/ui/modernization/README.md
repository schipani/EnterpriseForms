# EnterpriseForms Application-wide UI/UX Modernization — proposal (C-256)

Status: **proposal awaiting owner approval, revision 2 (2026-12-11). No production component, migration or redesign has been implemented.** Branch `docs/ux-modernization-proposal` on main `f3b48712` (PR #141 merged). Assignment: owner, 2026-12-11. Lead: Fable; Agent 2 (Sonnet) UI inventory and shared components; Agent 3 (Sonnet) designer and record workflows.

## Visual references and exclusions (owner decision, 2026-12-11)

- **Visual references** for the whole modernization: the existing **Dashboard** (PG-006) and the **Countries** page (Organization Settings → Catalogues and Availability → Countries). The standard in `03-visual-design-standard.md` generalizes what these two pages already do.
- **The Dashboard is excluded from the program.** Its layout, components, typography, spacing, widgets, interactions and functionality are preserved. No Dashboard redesign activity exists in the scope, plan, estimates or acceptance criteria. Shared component and token changes must leave its appearance and behaviour unchanged; any unavoidable Dashboard change caused by shared-component work is listed in the phase PR and needs separate owner approval before implementation. Dashboard regression tests (screenshots at 320/768/1440, light and dark, plus its existing unit and Playwright tests) run in every phase.
- **Deficiency-driven scope.** Pages that already meet the standard are preserved, not redesigned. The focus is: record pages and form presentation; Form Designer; field properties and configuration; Activity Log; Documents and document management interfaces (the PR #141 upload experience itself stays as approved); administrative and configuration pages that do not yet meet the standard; and the shared patterns (buttons, action hierarchy, containers, pagination, dialogues, menus, side panels, tables, filters).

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
| — | Designer and record workflow assessment (Activity Log evidence model, section architecture options, field panel) | `02-designer-record-assessment.md` |

## Mockups

| File | Shows |
|---|---|
| `00-design-standard-sheet` | colour, type, spacing, four action weights, badges, disclosure, container rule (derived from the Dashboard and Countries references) |
| `02-record-page` | compact record header, toolbar, tabs, open details; variants: information panel, overflow menu, PIN-locked, 390 px |
| `03-activity-log` | filters, server paging, grouped activities, field-level change detail with redaction, trust note as disclosure |
| `04-form-designer-sections` | Add section vs Add field, Documents section, section panel; variants: menus and remove confirmation |
| `05-field-properties-panel` | create mode, maintenance with categories, Security category |
| `06-shared-patterns` | list page, sharing side panel, row menu, confirmation, toast, empty state, skeleton |

The Dashboard has no mockup because it is not changing; use the running application as its reference. The mockups are static HTML using the real token values (`mockups/mock.css` copies `tokens.css`); yellow markers are explained under each mockup. They are not application code.

## What needs backend or API work (everything else is visual or frontend)

- Activity Log: cursor paging and filters on the record activity route (D5), changed-field identities in `RECORD_UPDATED` metadata (D7), optional metadata search (D6), optional before/after read from accepted content revisions for Public/Internal fields (D8).
- Record header: optional owner display name on the projection (C3).
- Sections: none for option A; additive `sectionType` only for option B (E5, deferred decision).

## Not in scope

Sealed documents, Thoughts (extension point only), C19, M-2 and other deferred security decisions, any change to security, Authority, permission, encryption, PIN, audit integrity, published forms or historical records.
