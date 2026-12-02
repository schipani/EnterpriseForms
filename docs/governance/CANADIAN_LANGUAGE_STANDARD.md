# Canadian language standard (en-CA and fr-CA)

- **Status:** permanent owner decision **C-229** (2026-12-01). Binding for all future work.
- **Applies to:** every human-readable text of the product and its user-facing documentation: interface catalogues (`en` and
  `fr`), page titles, help and guidance text, notifications, messages shown to people, exports and reports meant for people,
  and documentation written for users, administrators and reviewers.
- **Companion:** the bilingual terminology glossary `src/frontend/packages/i18n/GLOSSARY.md`.
- **Enforcement:** `scripts/ci/check_canadian_spelling.py` with `scripts/ci/canadian-spelling.json` (CI job *Specifications,
  manifest and integrity vectors*, and `scripts/dev/test.ps1` levels 1 and 3).

## 1. Decision

Canadian English (`en-CA`) and Canadian French (`fr-CA`) are the product language standards.

1. Human-readable English is written in **Canadian English**: Canadian spelling with the -ize / -ization endings. It is neither
   American English nor British English.
2. Human-readable French is written in **Canadian French**: natural, professional terminology following the Office québécois
   de la langue française (OQLF) and the Translation Bureau of Canada (TERMIUM Plus) conventions.
3. **Every new user-facing feature ships `en-CA` and `fr-CA` text from the start**, with identical keys and parameters in both
   catalogues. A feature is not complete while its French text is missing.
4. **French quality is assured by the C-233 process (§9):** fresh-context AI linguistic review plus automated checks. There is no
   mandatory human Canadian French review (C-233, 2026-12-02, superseding the earlier C19 human review). Claude-drafted French is
   never described as human-reviewed, human-approved or human-certified.
5. Stable technical identifiers are never renamed to follow this standard (§5).

## 2. Scope

| In scope (follows this standard) | Out of scope (keeps its exact spelling) | Note |
|---|---|---|
| Values of the interface catalogues (`en.ts`, `*.en.ts`, `fr.ts`, `*.fr.ts`) | Catalogue keys, placeholder names, codes | Keys are technical identifiers |
| Page titles, headings, buttons, labels, help text, empty states, errors shown to people | API routes, database tables and columns, serialized property names | See §5 |
| Notifications and messages shown to people, export and report headers meant for people | Error, audit, permission and reason codes; class, method and namespace names | Codes stay stable for clients and evidence |
| User-facing documentation (guides, standards, glossaries, review packages written for people) | Third-party, brand and product names; quotations; external contracts | e.g. the Microsoft Entra admin center |
| New text written by any contributor or agent | User-authored content, record data, documents, form labels written by designers | Never rewritten or translated (CLAUDE.md §4F) |
| | Immutable historical evidence, decision-log entries and signed records | Corrected only by a new entry, never edited |

## 3. Canadian English rules

Canadian English keeps the American -ize / -ization endings and most British -our / -re / doubled-l spellings. Use the left
column; never the middle column.

| Canadian English (use) | Avoid | Note |
|---|---|---|
| catalogue, catalogues, catalogued | `catalog`, `catalogs`, `cataloged` | *Organization Catalogue(s)*, *Catalogue Management*, *Catalogue Availability*, *Catalogue Entry*, *Catalogue Value*, *field catalogue* |
| centre, centres, centred | `center`, `centers`, `centered` | *Import Centre*, *Export Centre*, *Help Centre*, *Upload Centre*; CSS and layout code (`items-center`) is code |
| colour, colours, coloured | `color`, `colors`, `colored` | CSS names such as `color-scheme` are code |
| behaviour, behaviours, behavioural | `behavior`, `behaviors` | `VersionBehavior` and other identifiers stay |
| favourite, favourites | `favorite`, `favorites` | |
| honour, labour, neighbour, rumour, humour, flavour, favour | `honor`, `labor`, `neighbor`, `rumor`, `humor`, `flavor`, `favor` | |
| cancelled, cancelling | `canceled`, `canceling` | *cancel*, *cancels* are unchanged |
| labelled, labelling | `labeled`, `labeling` | *label*, *labels* are unchanged |
| modelled, modelling; travelled, travelling; signalled, totalled, levelled | `modeled`, `modeling`, `traveled`, `traveling`, `signaled`, `totaled`, `leveled` | |
| fulfil, fulfils, fulfilment | `fulfill`, `fulfills`, `fulfillment` | *fulfilled* and *fulfilling* are the same in both |
| enrol, enrols, enrolment | `enroll`, `enrolls`, `enrollment` | *enrolled* and *enrolling* are the same in both |
| instalment, skilful, wilful | `installment`, `skillful`, `willful` | |
| licence (noun) | `license` as a noun | *license* is correct as a verb: *licensed*, *to license* |
| defence, offence, pretence | `defense`, `offense`, `pretense` | |
| grey | `gray` | |
| dialogue | `dialog` in prose | The ARIA role `dialog`, `role="dialog"` and component names such as `Dialog` are code |
| cheque, metre, litre, theatre, fibre | `check` (payment), `meter` (length), `liter`, `theater`, `fiber` | *check* (verify) and a measuring *meter* are correct |
| organization, authorization, localization, recognize, prioritize, analyze | `organisation`, `authorisation`, `localisation`, `recognise`, `prioritise`, `analyse` | Canadian English keeps -ize / -ization |
| program, check (verify) | `programme` | Canadian usage |

Terms that are the same in Canadian and American English (*program*, *check* as a verb, *analyze*, *tire*, *curb*,
*aluminum*) are not changed. When a word is ambiguous (for example *license* noun or verb, *meter* unit or device), the
person writing decides from the meaning; the automated check flags it for review and never rewrites it.

## 4. Canadian French rules

- **Register and sources:** formal *vous*; plain administrative language; OQLF usage first, then TERMIUM Plus.
- **Canadian terminology:** see the glossary. Examples:

| English source | Canadian French (use) | Note |
|---|---|---|
| upload / download | téléverser, téléversement / télécharger, téléchargement | never *télécharger* for upload, never *uploader* |
| email | courriel | never *e-mail* or *mail* |
| sign in / sign-in | se connecter / connexion | never *login* or *se loguer* |
| Import Centre / Export Centre / Help Centre / Upload Centre | Centre d'importation / Centre d'exportation / Centre d'aide / Centre de téléversement | page names: capitalized |
| catalogue | catalogue | *catalogue des champs*, *Catalogue de l'organisation*, *Gestion des catalogues* |
| record | fiche | *enregistrement* is the act of saving |
| identifier, id | identifiant | Microsoft Entra's own *ID d'objet* stays |
| mapping (import) | mise en correspondance | never *correspondance* alone |
| Authorization Authority | Autorité d'autorisation, l'Autorité | a proper name: capitalized |
| business (database, projection) | métier | never *d'affaires* in this sense |
| dialogue box | boîte de dialogue | |
| schedule | horaire, calendrier | avoid the European *planning* |

- **Typography:** non-breaking space (U+00A0) before `:` and inside « guillemets »; narrow non-breaking space (U+202F) before
  `;`, `?` and `!`; French quotation marks « … », never straight or curly English quotes.
- **Capitalization:** French sentence case; proper names (*Autorité d'autorisation*, *Console de plateforme*) and page names
  (*Centre d'importation*) keep their capitals.
- **Keys and parameters** are identical to the English catalogue; plural forms follow French rules (0 and 1 are singular).

## 5. Technical compatibility rules

Never rename, re-spell or translate, even when it contains an American spelling:

- catalogue keys (for example `formCatalog.title`, `audit.descriptionSource.Catalog`), placeholder names and parameter sets;
- API routes (`/api/v1/catalog/...`), OpenAPI operation and property names, serialized JSON property names;
- database tables, columns, migrations and seeded codes;
- error, reason, audit-action, permission and policy codes; enum values;
- class, method, namespace, file, folder, component and CSS class names (`Dialog`, `VersionBehavior`, `items-center`);
- ARIA roles and HTML or CSS names (`role="dialog"`, `color-scheme`);
- third-party, brand and product names and their documented terms (Microsoft Entra admin center, Azure);
- external contracts, conformance vectors, immutable evidence and decision-log entries;
- user-authored content: record values, documents, form labels and options written by designers.

A spelling change to a human-readable value never requires a key, code or contract change. When an English value changes,
update the tests that assert it in the same change (vitest, Playwright, .NET contract tests).

## 6. Regional formatting is a separate setting

The interface language is not a geography, currency, jurisdiction or format preference:

- **Interface language** (English or French) selects the catalogue. Canadian English and Canadian French are the product's
  interface language standards.
- **Regional formatting** (time zone, date format, number format, currency) follows the user's and organization's settings
  (CLAUDE.md §4E/§4F). A French interface does not imply a Quebec time zone or a `fr-CA` number format, and an English
  interface does not imply Canadian formatting.
- **Form languages** (the ten supported languages of designer-authored form translations, CLAUDE.md §4F) are preserved as
  international languages. This standard does not change form translations, language codes or the language catalogue.
- Organizations outside Canada still receive Canadian English and Canadian French interface text; their regional formats are
  their own.

## 7. Enforcement

- **Automated check:** `python scripts/ci/check_canadian_spelling.py` scans the string *values* of every English interface
  catalogue (files `en.ts` and `*.en.ts` under `src/frontend/apps` and `src/frontend/packages`) and the user-facing documents
  listed in `scripts/ci/canadian-spelling.json`. It matches whole words, case-insensitively, prints `file:line`, the word and
  the Canadian form, and exits non-zero on any finding. It never rewrites anything.
- **What it skips:** catalogue keys, comments, import specifiers and placeholder names; dependencies, build output,
  generated code and evidence folders; inline code, fenced code blocks and HTML comments in documents; in bilingual documents,
  the configured non-English table columns and *italic* French examples.
- **Dictionary (`variants`):** American and British spellings mapped to the Canadian form. Add a variant when a new one is
  found; a variant is one lower-case word.
- **Allowlist (`allowlist`):** exact, case-sensitive phrases that legitimately contain a variant (technical identifiers, brand
  or third-party terms, quotations). Prefer rewording; add an allowlist phrase only with a reason in the pull request. A single
  line may also carry the marker `canadian-spelling: allow` with a reason.
- **Documents (`documents`):** every new user-facing document is added to the list when it is written. Historical documents,
  evidence and decision records are not added (they are immutable).
- **Self-tests:** `python -m unittest scripts/ci/test_check_canadian_spelling.py`.
- **French:** the C14 catalogue scan tests check key and parameter parity and French typography; the glossary governs
  terminology and §9 (C-233) defines the quality process; there is no human review gate.

## 8. Acceptance and verification for future work packages

Every work package that adds or changes human-readable text:

1. writes English in Canadian English and French in Canadian French, following the glossary, with identical keys and
   parameters in `en` and `fr`;
2. runs the Canadian spelling check and the C14 catalogue tests, and records the results;
3. updates every test that asserts changed text;
4. adds any new user-facing document to `scripts/ci/canadian-spelling.json`;
5. records new terms in the glossary (English, French, the forms to avoid and a note);
6. follows the §9 process (C-233) and never claims a human-reviewed, human-approved or human-certified translation;
7. leaves technical identifiers, codes, routes, keys and user-authored content unchanged (§5).

## 9. Linguistic quality process (owner decision C-233, 2026-12-02)

**Decision.** There is no mandatory human Canadian French linguistic review. C-233 supersedes the earlier mandatory human review
(OD-C14-9 A "mandatory human review before production (C19)", the human-French part of AC-C14-17, C-229 item 4 and the C19
roadmap and production-readiness wording). It removes only that gate. It does **not** waive manual NVDA and VoiceOver testing,
accessibility requirements, independent security review, legal or regulatory obligations, formal product acceptance, production
authorization or any other human approval. If an external legal or contractual requirement ever mandates human linguistic
certification, it is recorded as a separate decision (none is known). The owner accepts the residual linguistic-quality limitation.

**Actual assurance level: AI-reviewed plus automated checks. It is not human-certified.** An AI review is not equivalent to human
linguistic certification and must never be described as human-reviewed, human-approved or human-certified, in the product, the
documentation or evidence. French is Canadian French (`fr-CA`), not European French. Technical identifiers and immutable historical
evidence are preserved (§5). No external translation service is used and no protected or user-authored content is sent anywhere.

**Process for every work package that adds or changes French (or English) interface text:**

1. A fresh-context AI linguistic review focused on Canadian French (terminology, register, grammar, typography).
2. A separate AI consistency review against the approved bilingual glossary (`src/frontend/packages/i18n/GLOSSARY.md`).
3. Automated translation-key completeness (every `fr` catalogue has exactly the `en` keys).
4. Automated interpolation-parameter consistency (identical placeholders in `en` and `fr`).
5. Automated Canadian English spelling enforcement (`scripts/ci/check_canadian_spelling.py`).
6. Automated detection of unintended English interface text in the French rendering.
7. Verification of pluralization (`Intl.PluralRules`, French singular for 0 and 1) and regional formatting (dates, numbers, units).
8. English and French browser verification of the affected pages.
9. Verification of accessible names and language metadata (`lang`/`dir`) in both languages.
10. A targeted review of security, privacy, consent, authorization and administrative terminology.

Each work package records which steps ran and their results, labels the reviews as AI reviews, and lists any step not yet
automated as a known gap (the automated steps with open gaps are tracked in the work package register).
