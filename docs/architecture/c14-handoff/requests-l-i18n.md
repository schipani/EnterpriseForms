# C14 lane L-I18N — requests and notes for the orchestrator

## R-I18N-1 (phase 1, made in the runtime commit; please confirm) — workspace manifests outside the lane's folders

Creating the new workspace package `src/frontend/packages/i18n` necessarily changes the workspace manifests, which are not in
any lane's exclusive ownership list (design §10):

- `src/frontend/package-lock.json`: the two entries npm requires for a new workspace (`packages/i18n`,
  `node_modules/@enterpriseforms/i18n` link) and the new `@enterpriseforms/i18n` dependency lines of the four dependents below.
  Generated with `npm install --package-lock-only --offline`; npm dropped the nested `node_modules/vite/node_modules/fsevents`
  entry, which was restored by hand (the known lockfile gotcha), so the diff is additions only. No external dependency changed.
- `@enterpriseforms/i18n: 0.0.0` added to `dependencies` of `packages/ui/package.json` (the formatting store uses the
  language helpers), `packages/form-designer/package.json` (its catalog), `apps/web/package.json` and
  `apps/platform-console/package.json` (both import the package; L-WEB-1…3 and L-CONSOLE need it declared).

`npm ci` succeeds with the result. If the orchestrator prefers to own these lines, the content can be taken as is.

## Note for L-CONSOLE (no action needed from the orchestrator)

`src/frontend/eslint.config.js` (owned by L-I18N) already exempts exactly one Console module from the Console's
`localStorage` ban: `apps/platform-console/src/i18n/language.ts`, for the per-browser Console language choice (§3.1,
I-C14-8). Put the choice's storage access in that file; `sessionStorage`, `fetch` and `XMLHttpRequest` stay banned there.

## R-I18N-2 (phase 2, made; please confirm) — workspace manifests

`@enterpriseforms/i18n: 0.0.0` added to `packages/app-runtime/package.json` and `packages/upload-manager/package.json`
(both packages are owned by L-I18N; the lockfile gains the two matching dependency lines only; the nested
`vite/node_modules/fsevents` entry npm drops was restored again).

## Notes for L-WEB-1…3 (shared catalogs and error presentation, phase 2)

- `presentError(error)` now returns `title` (catalog, interface language), `detail` (reason sentence from the catalog, or the
  untranslated diagnostic as a fallback), `detailLanguage` (`"en"` for the fallback), `reason`, `reasonParameters`. Render the
  detail with `{...detailLangProps(presented)}` so a fallback is marked `lang="en"`. Never classify by `title`/`detail`.
- Session problems: `useSession().error` is now a structured `SessionProblem` (`kind`, `presented`), not a string.
- Uploads: `UploadItem.errorDetail` is catalog text in the language at failure time; re-render live with
  `uploadFailureText(item.errorCode, item.scanVerdict)` from `@enterpriseforms/upload-manager`.
- Record history: `historyText.t("history.changeKind.<Kind>")`, and `history.changeKind.Restored.withParameters` with
  `{ restoredFromVersion }` when present (`@enterpriseforms/i18n`).
- Audit explorer: `auditText.lookup(\`audit.action.${action}.label\`)`, `.description`, `.metadata.${key}`; `audit.policy.*`,
  `audit.value.yes/no`, `audit.unrecognized.*` (fall back to `audit.unrecognized.label` when an action is unknown).
- Language pickers: `languageChoices(codes?)` gives the ten languages in catalog order with `nativeName`, `lang`, `dir`;
  `Select` options accept `lang`/`dir` per option.
- Client error codes changed: a timeout is now `TIMEOUT` (was `CANCELLED`), an offline browser `OFFLINE`, a body that is not
  Problem Details `UNEXPECTED_RESPONSE` (was `HTTP_<status>`). Code sets such as `SESSION_ENDED` in the export/import runners
  may want `TIMEOUT`/`OFFLINE` treated like `NETWORK_ERROR` (transient).

## Notes for L-BE-TEXT

- The audit catalog is keyed by the action code and the metadata key exactly as in `AuditEventCatalog` (`audit.action.<ACTION>`
  `.label` / `.description` / `.metadata.<key>`, including dotted keys such as `previous.fieldClassification`). The
  stored-safe descriptions (lifecycle transitions, restore, incident, decryption) currently fall back to the static
  description; if phase 2 returns their parts as codes/parameters, list them and L-I18N adds parameterized entries.
- English wording suggestions from the French drafting (optional): MANAGER_AT_MAXIMUM_DEPTH, OPERATOR_EVIDENCE_UNAVAILABLE,
  PROJECTION_DIVERGENCE, UPLOAD_NOT_PROCESSED, HISTORIC_VERSION_UNVERIFIABLE were polished in the client catalog; "the
  Authority" vs "the authorization authority" is mixed in the server meanings; SEARCH_INDEX_QUARANTINED shows the internal
  name SearchProjectionRebuild; TESTING_FAULT_INJECTED and KIND_NOT_RECONCILABLE are developer text.

## Phase 3 — shared catalog API for feature lanes (all from `@enterpriseforms/i18n`; each returns `string | undefined` for an unknown code)

- Errors (`@enterpriseforms/app-runtime`): `presentError(e)` → `title`, `detail`, `detailLanguage`, `reason`, `reasonParameters`,
  **`reasonText`** (the localized reason sentence with formatted parameters); `errorTitle(code)`, `errorReasonText(code, reason, params)`,
  `detailLangProps(presented)`. The English `detail` appears only when neither a catalogued reason nor a catalogued code exists.
- Audit: `auditActionLabel(action)`, `auditActionDescription(action)`, `auditMetadataLabel(key, action?)` (per-action row first),
  `auditWithheldLabel(key, action?)`, `auditPolicyText(policyCode)`, `auditBooleanText(booleanValue)`,
  `auditDescriptionSourceText(code)`, `auditStatementText(code)` (AUDIT_* and COMMAND_TIMELINE_* statements),
  `auditActorNameText(displayNameKind)`.
- Timeline / record activity: `timelineCodeText(kind, code)` with kind `detailKey | withheldField | source | evidenceBasis |
  reportedBy | archiveState | commandState | kind | receiptState`; the activity `trustNoteCode` via `statementText(code)`.
- History: `historyChangeKindText(changeKind, restoredFromVersion?)`, `historyActorNameText(actorNameKind)`.
- Statements: `statementText(code, params?)` (Security Home, incidents, member directory, record activity; `listLimit` etc.).
- Publish impact and comparison: `publishStatementText(code)` (data/scope statements, protection `basisCode`),
  `publishNoticeText(code)`, `noticeSeverityText(severity)`, `comparisonText(kind, code)` with kind `target | changeType |
  significance | aspect | valueKind`, `comparisonValueText(valueKind, beforeValues|afterValues)`, `comparisonLabelMissing()`,
  `classificationText(code)`, `protectionModeText(code)`.
- Authority/BFF coded texts: `authorityText(kind, { code, parameters })` with kind `consequence | warning | keyCustody | statement |
  assuranceMode | environmentNotice | attestationIncompleteReason` (e.g. `PROTECTION_ATTESTATION_COVERAGE`).
- Uploads (`@enterpriseforms/upload-manager`): `uploadFailureText(errorCode, scanVerdict?)`; `UploadItem.errorDetail` is catalog text.
- `packages/ui`: `timeZoneGenericName(ianaId, language?)`; `Pager` accepts `summary(range)`; `SelectOption` accepts `lang`, `dir`,
  `textValue`; field label/help/note/error props accept `ReactNode`; `languageChoices()` (i18n) for native-name pickers.

## Phase 3 — duplicates for L-WEB-2 to remove from `features/audit/i18n`

The shared audit catalog is canonical for action names and descriptions, metadata and withheld labels, withheld policy codes
(`FREE_TEXT`…), the audit/timeline statement codes (`AUDIT_*`, `COMMAND_TIMELINE_*`), the `FormerMember` actor kind, timeline detail
keys, withheld fields, sources, evidence basis, reporters, archive/receipt states, command states and timeline kinds. The audit
feature keeps only its own presentation codes: categories, outcomes and actor types. Glossary: dry run is « simulation » only (the
imports catalog still uses « essai à blanc »); withheld by policy is « non affiché en vertu de la politique ».

## Phase 4 — for L-WEB-2 (failing tests on the merged tree)

`features/audit/i18n/auditCodes.tsx` still uses the phase-2 key scheme: per-action metadata only
(`audit.action.<A>.metadata.<key>`) and the old policy keys (`audit.policy.freeText`, …). Since phase 3 the shared audit catalog holds
the generic label at `audit.metadata.<key>` with per-action overrides only where the label differs, and the policies under their
codes (`audit.policy.FREE_TEXT`, …). Please call the shared helpers instead of building keys: `auditMetadataLabel(key, action)`,
`auditWithheldLabel(key, action)`, `auditPolicyText(policyCode)`, `auditStatementText(code)`, `auditActionLabel(action)`,
`auditActionDescription(action)`. Three tests fail until then: `auditCodes.test.tsx` ("names actions and metadata from the shared
catalog …") and two in `features/audit/i18n/i18n.test.tsx` ("renders a catalogued audit event …", "renders audit presentation codes
in French …").

## Phase 4 — literal-text rule not flipped

`npm run lint` on the merged tree (7976ec37 + phase 4) still reports 917 `enterpriseforms/no-literal-interface-text` warnings in 33
files, all in L-WEB-1 folders (form-designer 590, form-records 253, documents 35, form-catalog 24, related-forms 18; largest:
DesignerPage 108, DesignerInspector 102, FieldSecuritySection 97, RulesTab 68, RecordsPage 68, EditRecordPage 49). The rule stays
`warn` until they are migrated.

## Phase 6 — for L-WEB-2 (R-L-WEB-2-12 answered)

`searchScopeText(scopeStatementCode, scopeStatementParameters)` from `@enterpriseforms/i18n` renders the three
`FIELD_SEARCH_SCOPE_*` statements (plural by `scopeRecordCount`, `pendingCreationCount` formatted) with the search feature's own
wording adopted; it returns `undefined` for an unknown code or missing counts (keep the marked server fallback). The shared keys are
`presentation.statement.FIELD_SEARCH_SCOPE_*` (statements, like the other page statements), not `presentation.searchScope.*`. Switch
`FieldSearchScopeStatement` to it and delete `search.scope.*` from the search catalog.
