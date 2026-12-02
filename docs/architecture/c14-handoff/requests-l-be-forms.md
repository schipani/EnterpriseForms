# C14 requests from lane L-BE-FORMS

Phase 2 status (merged `c14/integration` 0e667064): R-BF-1 is done by L-BE-TEXT and the feature-local constants are removed (the
handlers use `AuditActions.FormTranslationsPublished` / `.FormDefinitionTranslationsUpdated`); R-BF-2/3/4 are routed to L-BE-TEXT;
R-BF-6 (no business-DB RLS) is accepted as recorded (G08 open). R-BF-5: the migration is **not** added to
`BusinessSchemaRequirements.RequiredMigrationIds` — the list holds only the E3 envelope migration and no later phase (C10–C13) added its
own, so adding one is not the established pattern. Phase 2 adds no new requests.

# Phase 1 requests

Branch `c14/lane-be-forms`. Requests for files this lane does not own, routed by the orchestrator. Helpers named below are public and on
this branch.

## R-BF-1 → L-BE-TEXT: audit actions (AuditActions + AuditEventCatalog)

Add `AuditActions.FormTranslationsPublished = "FORM_TRANSLATIONS_PUBLISHED"` and
`AuditActions.FormDefinitionTranslationsUpdated = "FORM_DEFINITION_TRANSLATIONS_UPDATED"` (Domain `AuditEvent.cs`) and their
`AuditEventCatalog` entries with the metadata keys of `be-forms-codes.md` §4 (all codes/counts, no withheld text); raise the count in
`AuditExplorerTests.EveryAuditActionHasExactlyOneCatalogEntry` from 124 to 126. **Orchestrator integration point:** then replace
`FormTranslationAuditActions.FormTranslationsPublished` / `.FormDefinitionTranslationsUpdated` by the `AuditActions` constants
(identical values) and delete `Application/Features/FormDefinitions/NameTranslations/FormTranslationAuditActions.cs`.

## R-BF-2 → L-BE-TEXT: test stub (DashboardSecurityMonitoringTests)

`FormDesignerHandlers.ListAsync` now also reads form-name translations. In
`tests/features/EnterpriseForms.Api.ContractTests/DashboardSecurityMonitoringTests.cs` (scope stub near line 260) add:
`nameof(IBusinessScope.GetFormDefinitionTranslationsAsync) => Task.FromResult(new List<FormDefinitionTranslation>()),`
(`PermittedFormsArePagedOnTheServerWithFiltersAndAStableOrder` fails without it; no behaviour change).

## R-BF-3 → L-BE-TEXT (FormRecords, Exports): strip `sourceDigest` from non-designer layouts (AC-C14-09)

`sourceDigest` is designer metadata; record, history, sharing and export layouts must not carry it. Use
`FormLayoutCodec.SerializePresentation(layout)` (identical to `Serialize` except no `sourceDigest`; unchanged output for v1/v2):
- `Application/Features/FormRecords/GetFormRecord/GetFormRecordHandler.cs:103` — today a complete reader receives the raw
  `version.LayoutJson`; use `FormLayoutCodec.SerializePresentation(verified.IsComplete ? verified.Layout : layout)` for both branches.
- `Application/Features/FormRecords/History/RecordHistoryHandler.cs:107` — `version.LayoutJson` →
  `FormLayoutCodec.SerializePresentation(FormLayoutCodec.Parse(version.LayoutJson))` (or the verified layout).
- `Application/Features/Exports/Generation/ExportGenerationService.cs:582` — `FormLayoutCodec.Serialize(projected)` →
  `FormLayoutCodec.SerializePresentation(projected)` (export layout entries; the export's own digests are over these bytes, so this is a
  deliberate, versioned change of the export layout entry for v3 layouts only).
Translations of unauthorized elements are already removed by `AuthorizedRecordLayout.Project/ProjectToSelection` (they travel on the
element); `C14FormsProjectionTests` prove it for the port.

## R-BF-4 → L-BE-TEXT (several features): `formNameSourceLanguage` + `formNameTranslations` on authorized form-name surfaces (AC-C14-19)

Design §3.5 lists every surface that shows a form name. This lane added them to `FormDefinitionSummaryResponse` (form catalog, designer
lists, dashboard forms page via `FormDesignerHandlers.ListAsync`) and to `RelationshipDefinitionResponse` (child form names in the designer
detail). The remaining surfaces are in features owned by L-BE-TEXT; for each response that returns `FormDefinitionName`, add
`string? FormNameSourceLanguage` and `IReadOnlyDictionary<string, FormNameTranslationResponse>? FormNameTranslations` and fill them with
`FormNameTranslationProjection.LoadAsync(scope, organizationId, definitions, ct)` (one query; `Application/Features/FormDefinitions/NameTranslations`)
**only for forms whose name the caller is already authorized to see**:
`RecordListItemResponse`, `RecordListFormOption` (ListRecords, RecordListIndexedEngine), `RecordProjectionResponse` (GetFormRecord,
History), `ChildRecordHandlers`, `Notifications` (`CollaborationContracts`), `MyAccessEntryResponse` / `AccessRequestHandlers` (Sharing),
audit explorer targets and security overview (Audit), dashboard sections, import and export center responses, `IRecordDisplayDirectory`.

## R-BF-5 → orchestrator: shared persistence files edited by this lane

The C14 migration needed small edits outside `Features/FormDefinitions`: `Application/Common/Persistence/IBusinessStore.cs` and
`Infrastructure/Persistence/BusinessStore.cs` (two form-name translation accessors), `Infrastructure/Persistence/BusinessRuntimeGrants.cs`
(insert-only + column-scoped UPDATE for `form_definition_translations`), the model snapshot, and three FormDefinitions/FormDesigner contract
records in the flat files `StageBContracts.cs` / `VersionComparisonContracts.cs` (additive trailing parameters only). Optional: add
`20261201043134_BusinessC14FormDefinitionTranslations` to `BusinessSchemaRequirements.RequiredMigrationIds` (this build maps the new
`form_definitions` columns; C12/C13 did not add theirs, so left to the orchestrator).

## R-BF-6 → orchestrator / owner: RLS statement of the design (deviation, open question)

Design §3.5 asks for `ENABLE`/`FORCE` RLS on `form_definition_translations` "with the same tenant policies as `form_definitions`". The
business database has **no RLS on any table** today, including `form_definitions` (no policies, no tenant session context), so the
literal requirement cannot be met by copying a policy, and enabling FORCE RLS without a tenant context would block every read. This lane
therefore applied the same protection as `form_definitions` plus more: a tenant-safe composite FK `(tenant_id, form_definition_id)` →
`form_definitions(tenant_id, form_definition_id)` (new unique constraint `uq_form_definitions_tenant_definition`), tenant-scoped store
queries, insert-only runtime grants with column-scoped UPDATE (identity, tenant, form, language and creation columns not updatable, no
DELETE), and a schema-owned guard trigger (identity immutable, soft removal final). Business-DB RLS remains a cross-cutting gap (G08)
for a later decision; not silently claimed here.

## R-BF-7 → L-G21: unsigned form-name translations

`form_definition_translations` rows and the two new `form_definitions` columns are unsigned (like `form_definitions`); the G21 design and
the §11 #82 coverage inventory should list them. v3 layout translations are inside the registered layout digest but not verified at read
time (unchanged gap, `VerifiedRecordReader.cs:221`).

## R-BF-8 → L-PG036 / L-WEB-1 (frontend contract notes, not a file request)

- Server writes v3 on every draft save/restore/publish; the client must accept `layoutSchemaVersion: 3`, `sourceLanguage`,
  `titleTranslations`, section/element `translations`, option snapshot `translations` and draft `optionTranslations` (strict shapes in
  `docs/dynamic-forms/layout-schema-v3.md`). Related lists translate `label` only; document collections `label` and `helpText`.
- A draft's option snapshot entries must not carry `translations` (422); keep option translations in `optionTranslations`.
- A translation whose source text is empty is accepted but not counted in completeness; the designer should prune it (design §3.4).
- The client must send NFC text (the server normalizes anyway); the server never trusts a client digest for registration.

## R-BF-9 → orchestrator: review follow-up (M-1, m-1, audit) touched files outside the lane's table

At the orchestrator's direction (AI review follow-up) this lane changed, beyond its own folders: `Application/Common/Persistence/IBusinessStore.cs`
and `Infrastructure/Persistence/BusinessStore.cs` (one additive method, `LockFormDefinitionAsync`, `SELECT … FOR UPDATE` on the form
definition row), the business model snapshot (the `name_translations_revision` concurrency-token annotation removed; no schema change, no
migration), the Authority's `FieldSearchRules.cs` / `CommandPlanner.FieldSearch.cs` (labels and option labels compared under NFC), a new
Authority unit-test file `tests/authority/AuthorizationAuthority.Tests/C14FieldSearchLabelNormalizationTests.cs`, and one new Stage B case
`C14NameTranslationTests.PublishRenameAndVersionBehaviourAreNeverRefusedByAConcurrentNameTranslationWrite` (authored, not run: the
orchestrator runs Stage B).

## R-BF-10 → orchestrator / owner: a form name containing `<` gives a draft that can never be saved (resolved: preserve and escape)

Form names may contain `<`/`>` (`FormDefinitionNameRules`), and a new form's first draft takes its root title (and first section title)
from the name. Layout v3 refuses `<` in the root title (`TEXT_INVALID`, property `title`), and no designer surface edits the root title, so
such a form's draft cannot be saved or published (verified with a contract-level probe: `LAYOUT_INVALID / TEXT_INVALID / title`). Before
C14 the v1/v2 reader accepted `<` in the root title. The same refusal applies on restore/publish of a pre-C14 v1/v2 draft or version whose
title contains `<` or is longer than 200 characters (the latter only reachable through direct API draft writes). Options: (a) derive the
v3 root/section title from the name with `<`/`>` removed (the existing convention of `SnapshotOptionLabel` and of every designer text
input), and apply the same when lifting a v1/v2 title in `ToCurrentVersion`; (b) refuse `<`/`>` in new form names (existing
`FORM_NAME_INVALID`, whose text would need to mention markup); (c) keep refusing. Needs a decision; not changed in this lane.

~~**R-BF-10 resolution (orchestrator interpretation, option a):**~~ withdrawn. The first C14 implementation removed `<` and `>` from
titles derived from the form name (`FormLayoutCodec.DerivedTitle`); the owner did not approve it.

**R-BF-10 resolution (owner disposition 2026-12-01: preserve and escape; option (a) withdrawn):** implemented on `c14x/lane-rbf10`.
No binding requirement mandates character removal (CLAUDE.md requires escaping and no unsanitized rich-text execution), and stored form
names and legitimate display text are never silently altered.

- **Layout v3 reader** (`LayoutReader.Title`, `TextMap(..., isTitle: true)`, `SectionTexts`, `RequirePlainText(..., allowAngleBrackets)`):
  the root `title`, every section `title`, `titleTranslations` and section `translations.<lang>.title` may contain `<` and `>`. Every other
  rule for them is unchanged (200 characters, NFC, translations not empty and without control or format characters except ZWJ/ZWNJ).
  Every other layout text (labels, help, placeholders, section descriptions, option labels, related-list labels and their translations)
  keeps the markup refusal (`TEXT_INVALID`, `TRANSLATION_MARKUP`). v1/v2 are read as before C14 (a v1/v2 root title without any rule)
  except that a v1/v2 section title may now contain `<`/`>` too (delta m-1; reading only, stored bytes and re-serialization unchanged).
- **No stripping:** `DerivedTitle` is deleted. A new form's first draft (`FormDesignerHandlers.FirstDraftLayout`) takes its root and section
  titles from the form name verbatim (NFC through `ToCurrentVersion`, as before R-BF-10); `ToCurrentVersion` keeps a lifted v1/v2 root
  title verbatim (byte-identical to the pre-R-BF-10 code). The lift stays deterministic: a restored draft compares equal to the lifted
  current version (`SameAsPublished`; publishing it unchanged is `NO_DRAFT_CHANGES`). A v1/v2 root title over 200 characters is still
  refused (TEXT_INVALID, see m-2).
- **Stage A create route** (`CreateFormDefinitionHandler.StageALayoutJson`, v1): the root title is the form name verbatim (v1 has always
  accepted any root title), and so is the section title (delta m-2): the layout is byte-identical to the pre-C14 one for every name. A
  version written by this route before the fix (on main) for a name containing `<` failed closed with LAYOUT_INVALID; it now reads,
  restores and publishes as v3 with both titles preserved (delta m-1).
- **Safety:** titles are display text only. Stored layouts serialize them as JSON escapes (`JavaScriptEncoder.Default`: `\u003C`, `\u003E`,
  `\u0026`, `\u0022`), never raw markup; no server surface produces HTML; every web surface renders them as React text children or
  attributes (no `dangerouslySetInnerHTML`/`innerHTML` in `apps/` or `packages/`). Exports carry titles only inside `layouts/*.json`
  (JSON, never CSV cells; formula neutralization unchanged). Audit publish metadata carries counts only.
- **Web client:** the renderer schema (`packages/form-renderer/src/layout.ts`, `titleText`, `translatedText(…, true)`) and the PG-036 check
  (`translationTextProblem(…, { allowAngleBrackets })`, used for `title`/`sectionTitle` rows) mirror the server; the designer's section
  title inputs (inspector and canvas rename) no longer strip `<`/`>`.
- **Catalogue:** `LAYOUT_INVALID.TEXT_INVALID` now reads "The text {property} can have at most {maxLength} characters and, except in a
  title, no markup" (fr: « Le texte {property} peut compter au plus {maxLength} caractères et, sauf dans un titre, aucun balisage »); the
  reason code is unchanged.
- **Form-name and description translations** (orchestrator follow-up): the relational name-translation rules now match the source form name
  and description, which may contain `<`/`>`: `TRANSLATED_NAME_INVALID` / `TRANSLATED_DESCRIPTION_INVALID` no longer refuse them
  (`FormDesignerHandlers.NameTranslations.PlainText`). NFC, length (200 / 2 000), the name rule (no control characters), line breaks only
  in a description, and the refusal of format characters except ZWNJ/ZWJ are unchanged. The PG-036 name editor mirrors this
  (`nameTranslationProblems`). Both catalogue texts (en, fr) no longer mention markup. The Stage B case `C14NameTranslationTests` now
  refuses a tab instead of `<b>…</b>` (authored, not run).
- **Digests and vectors:** no Authority-registered layout digest depends on the removed behaviour (a stored v3 version could never hold `<`
  in a title; stored stripped titles re-serialize identically); no test vector contains a stripped title.
- **Tests:** `C14FormsDesignerTranslationTests` (form named `A<B> & <script>alert(1)</script> "q"` saves and publishes with both titles
  verbatim; a v2 version with `<`/`>`/`&` in its root title restores verbatim and compares unchanged; only titles and their translations
  accept angle brackets; the Stage A layout reads back); vitest `titleText.test.tsx` (renderer legend `textContent` equals the title, no
  element created), `formName.test.tsx`, `translations.test.tsx`, `zodV4Migration.test.ts`.
