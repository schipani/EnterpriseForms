# C14 lane L-WEB-3 — requests to other owners

Lane L-WEB-3 owns `apps/web/src/features/{dashboard, identity, organizations, teams, support, security-operations,
user-preferences}/**`. The items below need changes in files it does not own; the orchestrator routes each to its owner.

## To L-I18N (`packages/ui`, `packages/i18n`)

1. **Shared controls still build English text** (they appear on L-WEB-3 pages in French):
   - `Collections.tsx` `Pager`: "Showing {from}–{to} of {total} {noun}", "Page {n} of {m}", "No {noun}", "Previous", "Next". Features
     pass a translated noun, but the sentence and its plural need the shared catalog (ideally a plural-aware noun parameter).
   - `Collections.tsx` `KpiTile`: "{label}: loading".
   - `Charts.tsx` `DonutChart` / `ColumnChart`: English defaults and phrases ("legend", "total", "… in total. Use the left and right
     arrow keys …").
   - `PresenceIndicator.tsx`: "Available", "Away", "Offline", "Presence unknown".
   - `SearchableSelect.tsx`: the match count "{n} choice(s)" (the no-match text is already passed in by the features).
   - `FormattingPreview.tsx`: terms "Date and time", "Time zone", "Date only", "Numbers", "Language", the "(… on the sample date)"
     suffix, and the language row shows the raw code (could show the native name with `lang`/`dir`).
2. **Localized time-zone names in the formatter** (design §3.3: "time zones through the formatter's generic zone names plus the IANA
   id"). The lint rule forbids `Intl.DateTimeFormat` outside `packages/ui/src/formatting.ts`, so features cannot compute
   `timeZoneName: "longGeneric"` themselves. Please add e.g. `timeZoneGenericName(ianaId, language): string | undefined` to
   `formatting.ts`. Until then the French interface names a zone by its IANA id and current UTC offset
   (`user-preferences/components/regionalNames.tsx` `timeZoneName`, one place to switch); English keeps the server's English names.
3. **Optional: per-option `lang` on `SelectOption`.** Language pickers must mark each native name with its own `lang`/`dir`
   (AC-C14-26). `Select` options are plain strings, so the user-preference and organization-default language pickers use a
   `RadioGroup` (ten radios). If a list box is preferred, `SelectOption` would need `lang` (and `ItemText` a node).
4. **Glossary additions** used by L-WEB-3 French catalogs: administrateur de la sécurité (Security Administrator); opérateurs de la
   plateforme (Platform Operators); dossier de rétablissement des propriétaires (owner recovery case); opposition (objection); image de
   marque (branding); classifications Public / Interne / Confidentiel / Restreint; projection métier (business projection); barrière
   d'autorisation (authorization gate); accusé d'archivage (archive receipt); ancré (anchored); attestation; projection;
   rapprochement (reconciliation); horloge de 24 heures / de 12 heures (24-hour / 12-hour clock).

## To L-BE-TEXT

5. **Fixed English statements without a code yet** (the client currently renders its own catalog copy for them, so English and
   server wording can drift): dashboard `scopeStatement` (`DashboardSectionHandlers.RecordScopeStatement`), team directory `source`
   (`TeamDirectoryHandlers.Source`), organization overview `OverviewPartStatus.UnavailableReason`,
   `OrganizationOverviewMembers.MemberCountSource`, `OrganizationOverviewAuthentication.StatusExplanation`
   (`OrganizationOverviewHandler.cs`). Please add codes (as for the Security Home and member directory statements) or confirm they are
   fixed constants. The Security Home, incident and member-directory statement codes are now rendered by code (English fallback marked
   `lang="en"` for a missing or unknown code).

## To the owner of `packages/design-tokens`

6. `validateThemePairs` / `ContrastFailure` returns English pair names; the branding page maps them to catalog entries through a fixed
   lookup. A stable pair code beside the English name would avoid relying on English text.

## To L-WEB-1 (`features/form-records`)

7. The dashboard uses `recordStatusLabel` / `RECORD_STATUSES` from `form-records`; it needs to render from your catalog so dashboard
   status labels are French.

## To the orchestrator

8. Form-name surfaces of L-WEB-3 (all routed through `support/i18n/formName.tsx`; dashboard and security-operations re-export it):
   dashboard My Records form filter options and Form column (`RecordListFormOption`, `RecordListItemResponse`), dashboard Forms
   column and the "New record for {form}" / "Design {form}" accessible names (`FormDefinitionSummaryResponse`), notifications record
   link (`NotificationResponse`), Security Home coverage decision form name (`SecurityCoverageDecisionResponse`). Selection starts from
   the user's resolved **language preference** (design §3.5/§3.6; for English and French identical to the interface language), then
   base/regional match, `en`, source; `lang`/`dir` of the text shown; `<bdi>`; absent fields tolerated (`dir="auto"`, no `lang`). If
   the integration wants the interface language as the start instead, it is one line in `FormName`/`useFormNameText`.

## Status after integration 7976ec37 (L-BE-TEXT phase 6, L-I18N phase 3)

- Item 2 (localized zone names): done — `timeZoneGenericName` is used for non-English interfaces (name · IANA id).
- Item 5 (statement codes): done — dashboard `scopeStatementCode`, team directory `sourceCode`, overview `memberCountSourceCode`,
  `status.unavailableReasonCode` and `statusExplanationCode` render from the feature catalogs; Security Home, incident, monitoring
  and member-directory statements render from the shared `statementText`. Still without a code: `TeamDetailResponse.source`
  (the team detail page shows the catalog phrase); please add `sourceCode` there too.
- Item 6 (contrast pairs): still open — `ContrastFailure` exposes only the English `pair`, `foreground`/`background` colour values,
  `kind` and ratios; no stable pair key, so the branding page keeps its fixed English-name lookup.
- `Pager`: the shared summary with the feature's translated plural noun is kept; `summary(range)` was not adopted (English output
  unchanged).
