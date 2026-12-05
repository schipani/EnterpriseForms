# C19 deferred verification register (single consolidated list)

Owner direction 2026-12-03 (C-238): development-first testing for C15–C18. During implementation each phase runs compilation,
type checking, targeted tests of changed behaviour, the critical security/authorization tests of the changed area and one focused
end-to-end smoke; hosted CI is the integration gate. Comprehensive verification is consolidated here for Phase C19 (roadmap row
"Integrated functional acceptance"). No test was deleted or weakened; nothing listed here is claimed as passed.

## Not waived by C-238 (still mandatory where they applied before)

| Obligation | Source | Where it runs |
|---|---|---|
| New security boundaries tested when introduced (negative authorization, tenant isolation, fail-closed) | CLAUDE.md §4C.9, §4K, §4L, ADR-PB-003 | Each phase, targeted |
| Hosted CI required checks (build, architecture boundaries, naming, OpenAPI/client drift, unit/contract suites, CodeQL), signed commits, A-24 repository protection | ADR-PB-011, A-24, ruleset | Every PR |
| SEC-P01..SEC-P12 (Stage A) | ADR-PB-003 | Unchanged (Level 3 / release) |
| Full Stage B with release authorization | C-131 | Release preparation / C19 |
| Production evidence, independent review, PRD-1..PRD-7 | PB-12, ADR-PB-002 A-23 | Production gate, not C19 |

## Deferred verification

| Id | Phase | Item | Deferred from |
|---|---|---|---|
| C19-V-01 | C10–C18 | Full Stage B, all seven groups, fresh stack, release authorization | C-131, C-238 |
| C19-V-02 | C10–C18 | Full Playwright suite (web + Platform Console), English and French | C-238 |
| C19-V-03 | C10–C18 | PB-14 viewport 320/768/1440, 200 %/400 % zoom, automated axe on every new page | PB-14, C-238 |
| C19-V-04 | C8–C18 | Manual NVDA/VoiceOver, product/design sign-off (BUILD-06, PB14-32) | PB-14, roadmap C19 |
| C19-V-05 | C14–C18 | Bilingual (en-CA/fr-CA) screen review of every new page; Arabic RTL checks | C-229, C-233, roadmap C19 |
| C19-V-06 | C10–C18 | §11 #1…#82 register completed with results | roadmap C19 |
| C19-V-07 | C15 | Stage B classes for the challenge role matrix (§4C.9: owner, owning-team member, Reader, Contributor, Manager, Designer-only, SystemAdministrator-only, other tenant, new user) — Authority unit tests and one smoke class cover the gate in C15 | C15 |
| C19-V-08 | C15 | Challenge enforcement on every content path end to end (values, history, versions, documents incl. streaming, child records, exports, imports, search) — enforced centrally in the Authority, unit-tested per path in C15 | C15 |
| C19-V-09 | C15 | Unlock expiry and revocation UX across tabs; lockout UX under real timing | C15 |
| C19-V-10 | C14b | Open C14b items in WP-0 §18.9/§18.10a that are verification, not implementation | C-237 |
| C19-V-11 | C15 | Browser checks of the locked state, unlock dialog, record security card (incl. managers-only card in the locked state, ancestor line, rate-limit message): NVDA/VoiceOver, 320/768/1440, 200 %/400 % zoom, fr-CA rendering | C15 |
| C19-V-12 | C15 | Real-time unlock expiry (15 min), logout invalidation, record-wide 20/hour lockout, two-level ancestor unlock UX | C15 |
| C19-V-13 | C15 | V1 and indexed search over mixed locked/unlocked records; export preview refusal for a scope containing a locked record; locked child in a parent's related list | C15 |
| C19-V-14 | C15 | Migration and guard triggers of the three Authority challenge tables on a long-lived database; ancestor edge query performance at PB-09 volumes | C15 |
| C19-V-15 | G21-F-01 | Playwright `form-version-behavior.spec.ts` and `form-version-acceptance.spec.ts` with the owner persona; Stage B version-behaviour classes | PR #116 |
| C19-V-16 | C18 | Playwright + axe of `/help` and `/app/help` at 320/768/1440 px and 200 %/400 % zoom; public `/help` reachable without a session in a real browser | C18 |
| C19-V-17 | C18 | NVDA/VoiceOver pass over the help contents, search and article view; bilingual visual check of the Help pages and the new account-menu item (full header and compact bar) | C18 |
| C19-V-18 | C18 | Help content accuracy review against the running integrated release (permission wording, upload limits text, Advanced Search availability); exclusion-rule content review recorded per article | C18 |
| C19-V-19 | C15 outstanding | Stage B: Required/setup-required, Concealed enumeration omission (lists, indexed My Records, V1 and indexed search counts, exports, related lists, My Access), unlock-before-rotate, two-person recovery with real sessions and the 30-minute window | PR #119 |
| C19-V-20 | C15 outstanding | Real PostgreSQL: `record_security_policies` / `record_challenge_recovery_requests` CHECK, triggers and partial unique index (Approved→Withdrawn, lazy expiry); gate cost with Required policies at PB-09 volumes | PR #119 |
| C19-V-21 | C15 outstanding | Browser, PB-14 and bilingual checks of the designer/organization policy cards, record security card states and the passphrase recovery page | PR #119 |
| C19-V-22 | C16 | Stage B / real PostgreSQL: Authority form archive state and `ck_resource_lifecycle_state`; retention purge end to end (Authority-held scope and legal holds, worker credential, purge role grants, business freeze triggers, crash between Authority purge and row deletion, blob deletion); attachment-version and field-history disposal; AbandonRecordRegistration; import operator key release and MAC rotation; AC-3 body v2 archive delivery and replay; restore with selections and documents (re-encryption against Vault/Azurite); nested repeating groups create/edit with the migration applied | PR #120 |
| C19-V-23 | C16 | Cross-form and concept search against real Authority/SpiceDB (protected mapped field never matched; Authority-listed candidate forms); search cost at the ceilings (PB-09) | PR #120 |
| C19-V-24 | C16 | Security operations with real SpiceDB (`view_security_summary`, `view_security_incidents`, security auditor), journaled incident dispositions and notes, PG-057/PG-059 | PR #120 |
| C19-V-25 | C16 | Browser, PB-14 (320/768/1440, 200 %/400 %, axe, NVDA/VoiceOver) and bilingual review of: PG-013, PG-014, PG-018, PG-062, PG-063, PG-064, PG-067, PG-057, PG-059, import operations, version comparison and restore selection, field lifecycle and archive dialogs, nested repeating sections, resize handle (Chromium, Firefox, WebKit, RTL), search concepts, dark mode on every screen | PR #120 |
| C19-V-26 | C16 | Load-sensitive contract tests sweep (readiness probe, lockout timing and others) | PR #120 |
| C19-V-27 | C17 | Stage B end to end: offboarding (owner request → two-operator stages in the Platform Console → freeze → governance export → hold evaluation/re-evaluation → revoke → worker disposition with the retention-worker credential → Authority-verified report → receipt); sign-in refusal and receipt-only access after revoke; R-8 related-form trees | PR (C17) |
| C19-V-28 | C17 | Real PostgreSQL: offboarding disposal SQL, purge-role grants (users, tenants, operational tables), case/grant/approval guard triggers beyond the replay test (`OffboardingReplayPostgresTests` ran on a disposable PostgreSQL 18 container) | PR (C17) |
| C19-V-29 | C17 | Data-governance export generation and download through the real generator with the Authority (Stage B); full-generator migration round trip; cross-organization migration with target approval; identity mapping and owner transfers on real packages | PR (C17) |
| C19-V-30 | C17 | Browser, PB-14 and bilingual review of PG-077 (owner offboarding), PG-078 (data-governance grants), PG-079 (Console offboarding cases), the Export Centre intent choice and the migration import flow | PR (C17) |
| C19-V-31 | UI consistency | Browser runs after the shared-control correction: `c14-pg036-translations.spec.ts`, `c14b-languages.spec.ts`, `security-audit.spec.ts`, `c14-french-pages.spec.ts` from test 58 (incl. the keyboard form-language choice); PB-14 viewport/zoom and NVDA/VoiceOver of `ToggleButtonGroup` and `Select` language marking on PG-036, the designer and Security Home | UI consistency PR |
| C19-V-32 | BL-LANG-01 | Browser, PB-14 and bilingual review of the language entitlement surfaces: Platform Console new-organization language checklist and organization Languages card, PG-044 LANGUAGE panel (awaiting enablement, non-permitted absent), user language preference, form source-language, translation-target and display-language pickers across an organization permitted for en, fr, es, it; NVDA/VoiceOver of the checklist | BL-LANG-01 (C-245) |
| C19-V-33 | BL-UX-02 | Catalogues and Availability workspace (PG-044): the remaining sections (Time Zones, Regions, Date Formats, Number Formats, List Items, Form Dropdowns) in the PB-14 browser matrix with axe in English and French; NVDA/VoiceOver over the expandable sidebar item, the switches, the sticky save bar and the review and leave dialogues; Arabic right-to-left check of the sidebar and switches; large-catalogue paging and search at PB-09 volumes; product/design sign-off against the approved prototype | BL-UX-02 |
| C19-V-34 | BL-UX-02a | Catalogue Dependencies sections (PG-045) and the Data Protection spacing: NVDA/VoiceOver over the second expandable sidebar item, the section headings and the leave dialogue; dark-mode and Arabic right-to-left inspection of the sections; the dependent-list editor with a large association set; product/design sign-off | BL-UX-02a |
| C19-V-35 | BL-LANG-02 | If approved and implemented: all five interface locales in the PB-14 matrix (320/768/1440 px, 200 %/400 % zoom, axe), NVDA/VoiceOver with the voices for `en-GB` and `fr-FR`, French long-label wrapping, visual review of every overlay-touched page, browser-language matrices, pre-sign-in language picker, single-locale organizations (`en-GB`-only, `en-US`-only, `fr-FR`-only), cross-tab and organization-switch behaviour, Arabic right-to-left regression, help pages, Interface languages section and Console checklist, staged activation/restore/rollback exercise | BL-LANG-02 proposal §20.3, §21 |

## Deferred implementation recorded at the same time (not verification; listed so nothing is lost)

| Id | Item | Owner milestone |
|---|---|---|
| C15-D-01 | **Delivered (C-241).** Form-designer minimum `challengePolicy` and organization-mandated challenge (Authority anchoring under G21; code hook `IsChallengeMandatory`) | C16 or G21 implementation |
| C15-D-02 | **Delivered (C-241).** Concealed discovery mode (§4C.5, §11 #37) | C16 |
| C15-D-03 | **Delivered (C-241).** Dual-control break-glass reset for an inaccessible passphrase (§4C.5); today a lost passphrase is recovered only by the owner rotating it | C16 |
| C15-D-04 | Server pepper for challenge hashes | PRD-3 |
| C15-D-05 | Real provider step-up and PG-005 FIDO2 handoff | PRD-1 |
| C15-D-06 | Challenge state replay in coordinated recovery (state is Authority-held, not journal-replayed) | G14 / PRD-5 |
| C15-D-07 | Timing non-inference and IP-keyed throttling behind real ingress | PRD-4 |
| C15-D-08 | Unlocks bound to a per-record revision (V1 binds the organization authorization revision; any security change ends all unlocks, which is safe but frequent) | backlog |
| C15-D-09 | Content Commit does not re-check the unlock (Prepare does) | backlog |
| C15-D-10 | Chains deeper than 16 levels are locked with no unlock; interactive related-record linking has no Authority depth bound | backlog |
| C15-D-11 | Batch verification walks each record's chain separately (3–5x queries once any challenge exists); batch it per request | PB-09 measurement |
| C15-D-12 | Verify rate limit and hashing limit are per Authority instance | PRD-4 |
| C15-D-13 | Configure idempotency remembers only the latest key; revoke-unlocks has no Authority idempotency; business audit may record a replayed configure twice | backlog |
| C15-D-14 | Legacy field/document items without an identity row are denied organization-wide once any challenge exists (development data only) | backlog |
| C15-D-15 | **Delivered (C-241).** Search screen shows the "passphrase-protected records not searched" count in the English statement only; no localized notice | C16 |
| C15-D-16 | Bearer-only (no session) callers can never unlock; Stage B proves unlocks only through cookie personas of the seeded organization | by design |
| C15-D-17 | Discover continuation offsets shift when a record is unlocked or its concealment changes between pages (skip or duplicate; nothing disclosed) | backlog |
| C15-D-18 | Record security policies and recovery requests are Authority-held but not journal-replayed; an AuthorityDb restore from an older backup reverts Required/Concealed floors (with C15-D-06) | G14 / PRD-5 |
| C15-D-19 | Recovery reason is plaintext operational security metadata without a retention rule (classification and retention to be set; help text discourages personal data) | C16 retention follow-up / PRD |
| C15-D-20 | Once any Required policy exists, content items without a resolvable record (pre-R-53 identity rows) are denied organization-wide; backfill or document | backlog |
| C15-D-21 | Owner opening an access request by id for a Concealed record not unlocked gets 404 instead of the lock prompt (fails closed) | backlog |
| C15-D-22 | Recovery decision replays return the current request state (not the original answer) and write the business audit event again | backlog |
| C16-D-01 | Retention eligibility for import/export job metadata and resolved access requests is still selected in BusinessDb (scope, cut-offs and holds come from the Authority; no Authority facts exist for those categories) | backlog / PRD |
| C16-D-02 | Retention-worker credential does not require mTLS outside Development/Test | PRD-3 |
| C16-D-03 | Authority retention migration Down does not restore the previous authorization-update guard | backlog |
| C16-D-04 | Rolling deployment order: deploy the Authority before the business API (nested-group commit rule; content acceptance rules version not bumped, Commit re-derives the rule) | release runbook |
| C16-D-05 | Search request types remain hand-written in the web client (generated nullable/int64 shapes) | backlog |
| C16-D-06 | Investigation notes stay plaintext administrative metadata with on-screen disclosure (SD-4, OD-AI-12); now journaled as digests | residual |
| C16-D-07 | Purge does not list object storage; an object under a record's prefix that no business row names stays orphaned (storage interface has no listing) | backlog |
| C16-D-08 | Purge request carries every attachment-version row and the Authority reads leaves per commit; may exceed request limits or hold the organization lock at PB-09 sizes | PB-09 / PRD-4 |
| C16-D-09 | First-upgrade facts seeded from current registration time for fields re-published before the migration (pre-production data); retention-less scope silently ignores the fact | backlog |
| C16-D-10 | Legal-hold release is a one-person act (step-up, journaled) while purge is two-person; offboarding-basis proposals gated only in C17 | residual |
| C16-D-11 | Unsalted note/resolution digests allow confirming a guessed note (informational) | residual |
| C17-D-01 | Revoke security command is attributed to the requesting owner's binding; operators are recorded in the payload and journal body (schema change to `security_commands` needed) | backlog |
| C17-D-02 | Migration package history values are verified on read but not bound per value by the seal (needs canonical row bytes in the package; format change) | backlog |
| C17-D-03 | Bound export job metadata and case owners' identity bindings are not deleted automatically after the receipt access window (listed on the receipt) | backlog |
| C17-D-04 | A clean offboarding ends Retained because the tenant row, security incidents and retention administration records are kept; whether they are designated evidence (allowing Disposed) is a retention/legal policy decision | **owner decision** |
| C17-D-05 | Governance exports exclude passphrase-protected records (counted, listed for manual review on the receipt); never bypasses a challenge | owner awareness |
| C17-D-06 | Governance exports capped at 2,000 records (configurable to 10,000); PB-09 100K-record organizations not supported | PB-09 / PRD-4 |
| C17-D-07 | Disposition counts for business-only categories come from the business report (labelled); Authority-verifiable categories are verified | residual |
