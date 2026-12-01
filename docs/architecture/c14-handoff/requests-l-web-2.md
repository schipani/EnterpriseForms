# C14 lane L-WEB-2 — requests and notes for the orchestrator

Lane L-WEB-2 owns `src/frontend/apps/web/src/features/{sharing, imports, exports, jobs, search, audit}/**`. It cannot edit the files
below; the orchestrator routes each request to its owner.

## To L-BE-TEXT

1. **R-L-WEB-2-1 — `sharedEdit` on record activity.** Add a `sharedEdit` boolean to `AuditEventResponse` as returned by the record
   activity endpoint (`api.audit.record`). It is the C14 §3.3 metadata flag: true for a `RECORD_UPDATED` committed by a share editor,
   which today is identified only by `UpdateFormRecordHandler.SharedEditAuditDescription`.
   - `features/sharing/components/RecordAccessPanel.tsx` now classifies shared edits only by `event.sharedEdit === true`, through a
     local typed extension, and no longer compares the English description.
   - **Until this lands, shared edits are missing from the "Sharing history" card.** Grants and revocations are unaffected.
2. **R-L-WEB-2-2 — `RecordActivityResponse.trustNote`.** It needs a statement code. The audit feature renders it as an English
   fallback marked `lang="en"` until then.
3. **R-L-WEB-2-3 — security-command timeline codes.** Catalog rows are needed for:
   - the Authority detail keys (snake_case, about 200);
   - timeline `withheldFields`, `source`, `evidenceBasis` and `reportedBy`;
   - the receipt `state` value set.

   These are rendered today as English fallbacks marked `lang="en"`.
4. **R-L-WEB-2-4 — form-name translations on remaining surfaces.** The surfaces below show a form name but do not yet carry
   `formNameSourceLanguage`/`formNameTranslations`. Their helper already tolerates absent fields and switches automatically once
   they are present.
   - `AuditEventDetailResponse` (`formDisplayName`).
   - The search approvals list (`formTitle`). This is the Authority-registered title, so confirm whether it should stay untranslated.
5. **R-L-WEB-2-5 — `SEARCH_REQUEST_INVALID`.** Its reasons carry `conditionNumber`. The search feature shows the catalog sentence
   without the condition number until `presentError` exposes the localized reason (see R-L-WEB-2-7).

## To L-I18N

6. **R-L-WEB-2-6 — shared audit catalog API.** The audit feature expects code-keyed lookups that return `string | undefined`:
   - action name and description by action code;
   - metadata label by key, preferring a per-action row;
   - withheld label by key.

   `features/audit/i18n/auditCodes.tsx` is the single switch point that will call them. It currently shows the server's deprecated
   English labels marked `lang="en"`.

   The audit feature catalog already holds these code-keyed texts. Say whether you want them in the shared catalog instead, so
   nothing is duplicated:
   - categories, outcomes, actor types, command states and timeline kinds;
   - withheld policy codes and the audit/timeline statement codes;
   - the Former member actor kind.
7. **R-L-WEB-2-7 — reason sentences in `presentError`.** Expose the localized reason sentence, with its parameters, through the
   public API so features can show it (search: "Condition {n}: …").
8. **R-L-WEB-2-8 — upload manager errors.** The upload manager's own English `errorDetail` strings (`EDIT_LAYOUT_CHANGED`,
   "Scanner verdict: …") can become error kinds. The jobs feature no longer displays them: `uploadFailureText` renders by code and
   could delegate to a shared upload-error catalog if one is created.
9. **R-L-WEB-2-9 — glossary additions** (used in the drafts; please confirm or correct).

   | English | Canadian French | Notes |
   |---|---|---|
   | dry run | essai à blanc | imports; the jobs drafts used *simulation*, to be aligned |
   | mapping (import columns) | correspondance | |
   | source record key | clé de fiche source | |
   | duplicate (n.) | doublon | |
   | commit / committed (record content) | valider / validée | |
   | byte units | o, Kio, Mio, Gio | |
   | chunk | segment | |
   | fingerprint | empreinte | |
   | manifest digest | condensé du manifeste | |
   | signing key | clé de signature | |
   | Upload Center | Centre de téléversement | |
   | lossy (CSV) | avec perte | |
   | readable field | champ lisible | |
   | classifications | Public / Interne / Confidentiel / Restreint | |
   | plaintext | texte clair | |
   | eligibility | admissibilité | |
   | lower / upper bound | borne inférieure / supérieure | |
   | recorded | consigné | |
   | redaction | caviardage | |
   | authorization gate | barrière d'autorisation | |
   | reconciliation | rapprochement | |
   | audit stream | flux d'audit | |
   | journal-backed | appuyé par le journal | |
   | withheld by policy | retenu en vertu de la politique | |

## To L-WEB-3

10. **R-L-WEB-2-10 — raw `eventDescription` in L-WEB-3 features.** Two places render `eventDescription` raw:
    `features/dashboard/components/DashboardSections.tsx` (activity column) and
    `features/security-operations/pages/SecurityIncidentPage.tsx` (description column). Import `AuditEvidenceText`, and
    `AuditActionName` if the action is shown, from `../../audit`. The text is then marked `lang="en"` and follows the shared audit
    catalog once it exists.

## Notes

- Each L-WEB-2 feature keeps its own form-name helper, `features/<feature>/i18n/formName.tsx` (`FormName`, `formNameText`,
  `selectFormName`), because features may not import each other's internals. A shared helper can replace them later.
- French text is Claude-drafted Development/Test text; the human Canadian French review is C19.

## Status after merging c14/integration 203bed5b (commit 91a21ea1)

- R-L-WEB-2-1 (`sharedEdit`) and R-L-WEB-2-2 (`trustNoteCode`): delivered by L-BE-TEXT and used — resolved.
- R-L-WEB-2-6 (shared audit catalog): `auditText` is used for action names and descriptions, per-action metadata and withheld
  labels, policies and booleans — resolved. Statements stay in the audit feature catalog (the shared catalog has none).
- R-L-WEB-2-3: the timeline detail keys, withheld fields, sources, evidence bases and reporters now have codes in the handoff
  list but no shared catalog entries yet; the audit feature still shows them as English fallbacks marked `lang="en"`.
- Form names now follow the viewer's resolved language preference (I-C14-7), not the interface language.

## To L-WEB-1 (after integration 99b0f7ab)

11. **R-L-WEB-2-11 — field search scope statement.** `features/form-records/pages/RecordsPage.tsx` (around line 415) still shows
    `result.scopeStatement`, the server's English sentence marked `lang="en"`. Render it with `<FieldSearchScopeStatement result={result} />`
    from `../../search` (also exported: `fieldSearchScopeText`). It renders `scopeStatementCode` (`FIELD_SEARCH_SCOPE_VERIFIED`,
    `…_VERIFIED_INDEX_FALLBACK`, `…_INDEXED`) and `scopeStatementParameters` (`scopeRecordCount`, `pendingCreationCount`) from the
    search catalog in English and French. For an unknown code or missing parameters it keeps the server sentence marked `lang="en"`.

## To L-I18N (after integration 99b0f7ab)

12. **R-L-WEB-2-12 — search scope statements.** The handoff scan expects `presentation.searchScope.FIELD_SEARCH_SCOPE_*` in the
    shared presentation catalog. Those entries are missing, so `catalogScan.test.ts` fails on integration; the test is not in my
    lane. Until the entries exist, `features/search/components/FieldSearchScopeStatement.tsx` renders these codes from
    `search.scope.*` in the search feature catalog. Once a shared helper exists (for example `searchScopeText(code, params)`), tell
    me and I will switch to it and delete the feature keys.
    Note: the same scan also reports `presentation.formAccess.FORM_ACCESS_AUTHORITY_STATE` and
    `errors.reason.THEME_CONTRAST_FAILED.CONTRAST_PAIR_BELOW_MINIMUM` as missing; both are outside L-WEB-2.
