# BL-LANG-01 — Organization language pack entitlements (C-245)

Owner-directed backlog item (2026-12-04; High; Development/Test). Strictly an availability and entitlement enhancement: the C14 localization
engine, translation catalogues, form translations and the §4F fallback chain are unchanged. No new language packs, no new interface languages.

## 1. Model

`platform-supported (the ten, reference catalogue)` → `platform-permitted for the organization` → `organization-enabled` → `user-selectable`.

* **Permitted set** — Authority-held (`organization_language_entitlements`, one row per organization, revisioned). Written only on the platform
  plane (Platform Console credential + active operator assertion), audited on the organization's audit stream before the response. No row =
  unrestricted (all ten permitted, none awaiting): every existing organization keeps its effective configuration without a data migration.
* **Awaiting enablement** — permitted languages the organization has not yet accepted. Newly permitted languages (and every permitted language
  other than `en` and the default language of an organization onboarded with an explicit set) start awaiting, so **permitting never enables**.
  Awaiting is cleared only by the organization's localization manager (`manage_organization_localization`).
* **Organization enablement** — the existing C14b `LANGUAGE` policy (disabled rows, absent = enabled) is the only org-level switch; PG-044 and
  its bulk endpoint are reused. A language is **effective** iff permitted ∧ ¬awaiting ∧ ¬disabled by the LANGUAGE policy.
* **User-selectable** — whatever the one effective-availability seam (`IOrganizationCatalogState`, LANGUAGE type) reports; every picker and every
  write path (preferences, form source language, translation target, preview/display language, imports, exports) already consumes it.

## 2. Invariants (Authority-enforced; the business repeats them for clear errors, never as the sole check)

1. `en` is always permitted and never awaiting (§4F fallback; existing "en cannot be disabled").
2. The permitted set is non-empty, a subset of the ten supported languages, and contains the organization's default language.
3. The default language (ORGANIZATION_DEFAULTS, or `en` without settings) must be effective: not awaiting, not disabled; refused otherwise
   (`LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION` / existing `DEFAULT_DISABLED`).
4. Withdrawing a language that is the default is refused (`LANGUAGE_ENTITLEMENT_DEFAULT_REQUIRED`) — no invalid effective configuration.
5. An organization manager cannot enable a language that is not permitted (`LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION`). The Authority enable
   command acts only on the organization of the verified delegated actor binding, needs the localization-manage permission, and is refused
   while the organization is quarantined or its gate is closed. Narrowing the permitted set while the organization has no committed defaults
   head is refused (`CATALOG_HEAD_MISSING`): the default language cannot be verified.
6. Stored data is never changed: translations, published form versions, historical records, user preference rows and form source languages stay as
   stored. A language that is no longer effective resolves through the existing fallback (disabled-language behaviour of C14b, OD-C14b-6);
   existing translations stay visible read-only (“Disabled by organization”); re-permitting and re-enabling restores them.
7. Update rule: `awaiting' = (awaiting ∩ permitted') ∪ (permitted' ∖ permitted)`; the previous permitted set of a row-less organization is all ten.

## 3. Surfaces

* **Platform Console** — new-organization form: “Languages available to this organization” (checklist; default language and English forced on;
  frozen into the onboarding statement as `PermittedLanguageCodes`, omitted ⇒ unrestricted); organization page (PG-072 detail): same checklist
  with save, justification, revision conflict message. The console's own interface language (en/fr) is untouched.
* **Authority** — platform-plane `GET/PUT /api/internal/v1/platform/organizations/{id}/language-entitlement`; business-workload
  `POST /api/internal/v1/organization-catalogs/language-entitlement/enable` (delegated manager); `OrganizationCatalogHeads.LanguageEntitlement`
  carries the read side to the business in the existing batched head read (one call, no new round trip). Onboarding initialization writes the row.
* **Business** — `OrganizationCatalogState` merges non-effective languages into the LANGUAGE disabled set (the seam); PG-044 LANGUAGE panel lists
  permitted languages only, shows “Awaiting enablement”, enabling an awaiting language calls the Authority enable command then the existing bulk
  policy; direct API enabling of a non-permitted language is refused server-side; changing the default language to a non-effective one is refused.
* **Web (Organization Administration)** — the existing PG-044 catalogue page LANGUAGE panel (shared components), en-CA/fr-CA text.

## 4. Residuals (recorded, not hidden)

* The entitlement row is Authority state outside the security-command journal: an AuthorityDb restore from an older backup would restore an older
  entitlement (not an authorization rollback; narrowing is re-applied by the platform operator). Journal replay for it is a production item.
* Enabling = the existing LANGUAGE policy command first (all validation, stale-revision and idempotency checks), then the Authority accept
  command as the last step. A failure between them leaves the policy row removed but the language still awaiting (still unavailable); a retry
  replays the policy command idempotently and accepts. An accept-only request (no policy row to remove) is checked against the entitlement
  revision read with the request, not against the caller's LANGUAGE head revision; a retry after a lost successful response reports
  `CATALOG_NO_CHANGE`.
* The platform operation is a single-operator audited action (no two-person approval); acceptable for configuration of availability only.
* Review residuals (recorded): the PG-044 policies listing cursor is not bound to the entitlement revision (a page boundary may straddle an entitlement change; the next request re-reads the effective state); the entitlement GET is a read and is not audited; permitting/accepting does not by itself notify the organization's administrators.
