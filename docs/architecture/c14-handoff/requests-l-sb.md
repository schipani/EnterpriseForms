# C14 handoff — requests from verification lane L-SB (focused Stage B)

## R-SB-1 — export manifest does not record `labelLanguage` (OD-C14-8 A, AC-C14-13)

- **Finding:** on `c14/integration` `0d7c9684` no backend code writes `labelLanguage` (no match in `src/`; also absent from
  `c14/lane-be-text` and `c14/lane-be-forms`). WP-0 §3.7 and OD-C14-8 A (approved) require the export manifest to record
  `labelLanguage` = the form's source language; AC-C14-13 lists it.
- **Owner:** Exports feature (`src/backend/**/Features/Exports/**`, L-BE-TEXT) and the shared signed manifest
  `src/shared/EnterpriseForms.Integrity/Exports/ExportManifestV1.cs` (manifest schema change; the manifest is signed, so this is a
  versioned additive field and the CSV renderer/verifier must accept it).
- **Expected:** for each exported form (or the manifest root when one form), `labelLanguage` equals that form's layout
  `sourceLanguage` of the exported version — never the requester's interface or form display language.
- **Test waiting for it:** `C14ExportLabelTests.TheExportManifestRecordsTheLabelLanguageOfTheSourceLabels` (searches `manifest.json` for
  any `labelLanguage` property and requires `en` for the Accused form). It fails until this is implemented.

## R-SB-2 — no Testing-only unhandled-exception hook (information)

The focused Stage B cannot exercise the unhandled-exception 500 path (AC-C14-04 "an injected unhandled exception"): the stack's only fault
hook (`X-Testing-Fault`) raises a business 503. Coverage stays with the contract tests (`C14TextProblemDetailsTests`). If the owner wants
it on the real stack, L-BE-TEXT would need a Testing-only (startup-refused elsewhere) checkpoint that throws a non-business exception.
