# C14 lane L-WEB-1 — requests and notes for the orchestrator

Lane L-WEB-1 owns `apps/web/src/features/{form-designer (except translations/** and the D9-9a additions), form-records, related-forms,
documents, form-catalog}/**`. Everything below concerns files the lane does not own, or information other lanes need.

## Shared form-name helper (for every lane; no action required)

`features/form-catalog/formName.tsx`, exported from the `form-catalog` public entry:

- `FormName({ form, description? })` — renders the form's catalog name (or description) chosen by the §4F chain, starting from the user's
  resolved language preference (any of the ten): preference → base/regional match → `en` → source text. A translation in the name source
  language ("same as source") is never shown. The text shown is in `<bdi lang dir>` (`dir="auto"` when the response does not say its
  language).
- `formNameText(form, preference?)`, `useFormNameText(form)` — plain text for string-only places (aria labels, document title,
  string-only props).
- `resolveFormName`, `resolveFormDescription`, `fallbackChain`, `shownTextAttributes`, `usePreferenceLanguage`.
- `childFormNameSource(relationship)` — adapts `childFormDefinitionName` / `childFormNameSourceLanguage` / `childFormNameTranslations`.
- `FORM_NAME_SLOT` + `FormNameMessage({ message, form })` — put the bidi-isolated name element inside one catalog message
  (`t("x.y.z", { name: FORM_NAME_SLOT })`).
- `SourceLanguageSelect`, `languageChoicesFrom` — the ten languages in catalog order with native names, each option with its own
  `lang`/`dir`.

`FormNameSource` is structural (`formDefinitionName` required, the translation properties optional), so any response carrying a form name
can be passed. Note: L-WEB-2 added per-feature `i18n/formName.tsx` helpers (audit, exports, imports, jobs, search, sharing); the
orchestrator may want them consolidated on this one (same chain).

## R-WEB1-1 — L-I18N (`packages/ui`): text props that can carry a form name

`PageHeader.title`, `Dialog.title`, `DataTable.caption` / column `header` and `StatusMessage.title` are `string`. Where they show a form
name (record workspace and editor headings, new record/child pages, child list column header and dialogs), the lane can only pass the
plain text chosen by the chain (`formNameText`), so the name is not marked with its own `lang`/`dir` there (AC-C14-05/19). Request:
accept `ReactNode` for `PageHeader.title` and `Dialog.title` (keeping the accessible name as text), so `<FormName>` can be used.

## R-WEB1-2 — L-BE-TEXT / L-BE-FORMS: server prose without a code (shown marked `lang="en"` until codes exist)

- `FieldSearchResponse.scopeStatement` (My Records advanced search results).
- `FormDraftResponse.dataStatement`, `PublishRecordImpactResponse` scope statement, `blockedReason` for layout codes (PublishReview).
- `VersionBehaviorImpactResponse.scopeStatement` (VersionBehaviorDialog).
- `FormAccessResponse.source` (FormAccessPanel; a fixed English sentence).
- Field protection `verification.basis`, `reconciliation.basis`, `attestation.coverageStatement` (FieldSecuritySection).
- `LayoutChangeDetailResponse.before/after` for the aspects Placement, Repeat and UploadPolicy are English phrases built by
  `FormLayoutComparison.cs` (`PlacementText`, `RepeatText`, `UploadText`); they are inserted into localized comparison sentences. If
  `beforeValues/afterValues` (now in the contract) carry these structurally, the comparison text can render them — that is D9-9a
  territory (L-PG036).
- `tryParseLayout` errors (`packages/form-renderer`) are English technical diagnostics; shown marked `lang="en"`.

## R-WEB1-3 — L-PG036: `describeCondition` (`packages/form-renderer`)

The rule summaries in the designer's Rules overview and inspector use `describeCondition`, which returns English; they are marked
`lang="en"` for now. A localized (or code-based) description from the package would let them follow the interface language.

## Note — form-designer catalog size

The merged `form-designer` feature catalog holds about 984 entries (limit 1 000 per catalog file, checked on the merged `en.ts`). New
form-designer interface text should go into a second catalog directory (e.g. `features/form-designer/components/i18n/`) or reuse keys.

## Note — failing shared-catalog coverage test (not this lane's files)

After merging `c14/integration` (7976ec37), `packages/i18n/src/catalogScan.test.ts` › "handoff coverage" › "every audit action, metadata
key, presentation, statement and Authority text code has en and fr entries" fails (codes listed in `be-text-codes.md` without shared
catalog entries). It belongs to L-I18N's shared catalogs; every other test of the lane's folders and `packages/i18n` passes.
