# BL-UX-02 Catalogue Management UX Redesign and Hierarchical Navigation

Owner-approved backlog item (2026-12-04, High, Development/Test). Presentation only: PG-044 (Organization → Catalogues and
Availability) changes from one long page of repeated cards into a compact workspace. No backend, schema, authorization, integrity or
entitlement behaviour changed. Implemented; formal acceptance pending; not a production claim.

## Scope (owner restriction, binding)

The approved prototype screenshots are references for PG-044 **only**. Changed: the Catalogues and Availability page and its
sections, the expandable child links beneath that one item of the existing Organization sidebar, the routes of those sections,
backward-compatible shared-component additions that page needed, its en-CA/fr-CA text, and its tests and documents. Not changed: the
global header, the main navigation, any other Organization sidebar item or settings page, the Dashboard, My Records, Forms and the
Form Designer, Uploads, Notifications, the Platform Console, and global typography, colours, spacing, branding or layout.

## What the owner sees

- **Sidebar.** Catalogues and Availability expands in place (indented links, chevron, `aria-expanded`) while one of its sections is
  open: Countries, Languages, Provinces and Territories, Time Zones, then the remaining catalogue types that already existed
  (Regions, Date Formats, Number Formats, List Items, Form Dropdowns). Elsewhere it is collapsed. Catalogue Dependencies (PG-045) is
  unchanged and is not one of the sections.
- **Routes.** `/app/organization/catalogs/<section>` (`countries`, `languages`, `provinces-territories`, `time-zones`, `regions`,
  `date-formats`, `number-formats`, `lists`, `form-options`). The base address redirects to `countries`; bookmarks, back, forward and
  refresh work. The segment `catalogs` is a stable identifier (C-229).
- **One catalogue at a time.** Compact rows: name and code, badges (organization default, not offered by the application, will be
  enabled or disabled), the counts of references the server reports, and an availability switch with Enabled / Disabled in words.
  Search (server-side), All / Enabled / Disabled filters (plus Awaiting enablement for languages), page size and paging (server
  cursors), Enable shown / Disable shown (only the rows listed), a compact Preview dialogue reusing the existing catalogue picker.
- **Provinces and Territories** is filtered by country and starts on the organization's own country when it is offered.
- **Languages** keep the BL-LANG-01 model: only permitted languages are listed, a language awaiting enablement says so, English
  always stays available and its switch is disabled with the reason written beside it.
- **Staged changes.** Every availability choice is staged in a workspace store that outlives a section, so the owner moves between
  sections without losing choices; each section keeps its own search, filter, country and page. A sticky bar shows the count and
  catalogues; Review and save lists every change, requires the existing audit reason, and asks for a replacement when an organization
  default is being disabled. Leaving the workspace (another page or closing the tab) with unsaved changes asks first.

## Saving (what is and is not atomic)

Saving sends the existing `POST /api/v1/organization/catalog-options/bulk-update` once, with the expected head revision of every
changed catalogue, an Idempotency-Key (reused only for a transport retry of the same payload) and any default replacements: the
server applies all of it or none. The one exception is enabling a language that was awaiting enablement, which the Authority accepts
as a separate final step; the review dialogue says so and the client does not claim a single atomic change for that case. A refused or
failed save keeps every change; a stale refusal (412, 428, `CATALOG_POLICY_CHANGED`) is followed by a fresh read that clears the
outdated changes with a notice, and the conflict explanation stays on the page. The server still decides every permission,
revision, default and emptiness question.

## Shared components

- `Switch` (new, `packages/ui`): native `button role="switch"`, 40 px control height, state by knob side, fill and check mark and
  visible text. Nothing else uses it yet.
- `SideNavLayout` item `children` (optional, `GroupedSideNav`): an item without `children` renders exactly as before; only the
  Organization navigation passes children, and only for Catalogues and Availability.
- `OrganizationLayout` `showPageHeader` (optional, default true): the catalogue sections supply the page's single `h1` themselves.
- Navigation icons added to the shared set (additions only).

## Verification

Vitest (workspace store, staging, review, conflict and failure paths, language and province behaviour, navigation, route table,
fr-CA rendering, axe), real-browser Playwright against the isolated Testing stack (the rewritten PG-044 specs and the
accessibility matrix for Countries, Languages and Provinces and Territories in English and French at 1440, 768 and 320 px and at 200 %
and 400 % zoom), and visual inspection of the running application at 1440, 768 and 320 px against the approved prototype.
Remaining checks are in the C19 register (C19-V-33).

## Left as it was

The earlier per-catalogue card components remain only where PG-045 still uses them (country and subdivision cards, the dependency
editor); the other cards are no longer rendered by any page and can be removed in a later clean-up.

## Known limits (focused review, 2026-12-04)

- Each list of list items has its own default, so the review asks for one replacement per list; a staged change is still capped only by the server (2000 changes per command), which refuses a larger save with a typed error.
- If the final language-acceptance step fails after the policy command committed, the refetch drops the now-applied staged changes of that type with the generic "changed since you chose them" notice; the data is correct, the wording is not specific. Recorded in C19-V-33.

## Follow-up: Catalogue Dependencies sections and Data Protection spacing (BL-UX-02a, 2026-12-05)

Presentation only, owner-requested after reviewing the redesign.

- **Catalogue Dependencies (PG-045)** now uses the same hierarchical navigation. The sidebar item expands (while one of its sections is open)
  to the three functional sections the page already had, and only the selected one is shown:
  *Countries by Region* (`/app/organization/catalogs/dependencies/countries-by-region`), *Provinces, Territories and States by Country*
  (`.../subdivisions-by-country`) and *Organization Dependent Lists* (`.../dependent-lists`). The base address redirects to the first.
  Each section has the breadcrumb, h1 with icon and description of a Catalogues and Availability section.
- **Reused:** the optional `children` of the side-nav item, the country and subdivision policy cards and the dependent-list editor, the shared
  `OwnerOnly`. They gain an optional `embedded` presentation (the page header supplies title and description) and report unsaved changes
  through a no-op-without-provider hook (`unsavedChanges.tsx`). The availability switch and the staged workspace save of PG-044 were
  deliberately **not** copied: the dependency editors keep their own draft, reason and save, so mutation semantics are unchanged.
- **Leaving a section with unsaved changes** asks first (the same Stay / Leave dialogue), because moving between sections now unmounts the draft.
- **Data Protection:** the two policy cards are stacked in a `gap-4` wrapper on that page only (previously touching).
- **Not changed:** the Catalogues and Availability workspace, the other Organization pages, the global header and navigation, global styles,
  the backend, schemas and security policies.
