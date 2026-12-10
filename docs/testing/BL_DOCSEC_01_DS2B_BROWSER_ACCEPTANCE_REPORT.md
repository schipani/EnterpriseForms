# BL-DOCSEC-01 DS-2b: browser acceptance report

**Status:** reconciled 2026-12-10 against branch `feat/bl-docsec-01-ds2b` (PR #140, head before this report 06b40e86). **Not accepted.** This report states what was executed and what was not. All results come from AI-run automated tests on an isolated Docker stack (`ds2a-accept`). Automated axe results are not human accessibility certification, and no NVDA or VoiceOver review has happened.

## 1. Requirement sources

There is no dedicated DS-2b test matrix. The scope is the DS-2b row of `BL_DOCSEC_01_DOCUMENT_SECURITY_LEVELS_PROPOSAL.md`, the interface in `BL_DOCSEC_01_DS2B_API_CONTRACT.md` and its §4 lifecycle items. This report is the matrix.

## 2. Requirement to test to status

| Requirement | Test(s) | Status |
|---|---|---|
| Organization Document security card with impact preview | Playwright 1, 7a | Pass claimed in commit 3e3648fc ("9/9 on ds2a-accept"); no result log retained |
| Designer Document security group and publish | Playwright 2; DocumentSecuritySection Vitest | Same; Vitest result not recorded |
| Protected upload: PIN begin/commit, mismatch, success | Playwright 3; DocumentCollection.pin Vitest | Pass claimed; the weak-PIN rule sentence is not browser-verified (see §4) |
| Unlock dialog, generic wrong-PIN message, lifetimes, download | Playwright 4; documentPin Vitest | Pass claimed |
| PIN change, protect, remove with acknowledgement | Playwright 5; documentPin Vitest | Pass claimed |
| Readmit after lockout | documentPin Vitest; Playwright 5 only if the button is present | Component test only; browser step conditional |
| Replace and version-history download of a locked document | Playwright 6; Vitest | Pass claimed |
| Axe at 320/768/1440 px and 200%/400% zoom | Playwright 7a (policy card), 7b (upload dialog) | Pass claimed for these two surfaces only |
| French (fr-CA) | Playwright 8 (upload dialog, PIN panel) | Pass claimed for those surfaces only |
| Export withholding inventory | ds2b-lifecycle.spec.ts (2 tests); Vitest | Written; browser run not logged |
| Partial-import acknowledgement | ds2b-lifecycle.spec.ts; ImportCenterPage Vitest | Written; browser run not logged; migration variant needs a separate job id |
| Offboarding exclusion inventory and two-approver acknowledgement | e2e-console/ds2b-offboarding-inventory.spec.ts (3 tests); OrganizationOffboarding Vitest | **Written, not executed** (needs a seeded offboarding case on the isolated stack) |
| Revoke refused while retained versions are unverified | Console spec test 3; Vitest | **Not executed** |
| Frontend typecheck, lint, unit tests | CI and local | 1670 unit tests passed locally; typecheck and lint clean |

The "4/4 lifecycle" figure stated earlier in the session is not supported by a retained log and is not repeated here.

## 3. Still to execute (isolated stack only, no shared environment, no Stage B)

1. Re-run `ds2b-document-security.spec.ts` with a retained log.
2. Run `ds2b-lifecycle.spec.ts` with the seeded job and persona variables and retain the result.
3. Seed an offboarding case and an unverified-retained-versions case on `enterpriseforms-sectest`, then run `ds2b-offboarding-inventory.spec.ts` against console port 5192.
4. Record Vitest pass counts per suite.
5. Write and run: axe at five viewports plus fr-CA for the Unlock, PIN-command, readmit and PIN-panel dialogs; a deterministic readmit browser test; an assertion for the unlock-after-sign-out behaviour (§4); "Processed (not committed)" on replace-on-draft.
6. Decide whether the step-up confirmation must be a shared `packages/ui` component (it is currently inside the web application's PinCommandDialog).
7. Stage B: only with explicit owner authorization. The Stage B run on 2026-12-10 was stopped at 19 failures that are unclassified (§5).
8. NVDA and VoiceOver manual review: open.

## 4. Observed findings (not fixed here)

- Weak PIN at upload: the Authority answers 503 AUTHORITY_UNAVAILABLE instead of the PIN-rule code, so the rule sentence cannot be verified.
- An unlock appeared to survive sign-out and sign-in. The browser test observes this and tolerates either outcome, so it cannot fail on it.
- Replace on a draft shows an unprocessed state string; no test asserts the wording.

## 5. Stage B status

A full Stage B run on the isolated `enterpriseforms-sectest` stack was stopped by the assistant after about six hours with 19 failures. Three download tests were repaired by sending a live-session header (uncommitted, not re-run). The C13 and C14 migration-order tests look stale, the search-index and benchmark tests are timing-sensitive, and none of this is classified as pre-existing or regression yet.
