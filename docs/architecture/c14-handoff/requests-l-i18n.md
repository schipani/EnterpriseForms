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
