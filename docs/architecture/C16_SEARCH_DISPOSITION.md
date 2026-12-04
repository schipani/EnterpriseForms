# C16 — Search disposition (CLAUDE.md §11 #13, DR-C7-5)

Phase C16, lane L-SRCH, decision OD-AI-11. Development/Testing only; not accepted, not independently reviewed (AI-written).

## §11 #13 — met within ADR-PB-004 limits

Acceptance test 13 asks for field-specific, global substring and semantic concept searches with correctly scoped results. After C16:

| Search | Where | Scope and rules |
|---|---|---|
| Field-specific (string, number, date, Boolean, option) | Advanced Search on one form (C7, unchanged) | Authority-approved Public/Internal fields only |
| Global substring ("All text fields") | My Records with no form selected → Search across forms | Substring (`contains`, case-insensitive) over every text field the Authority approved for the caller with `contains`, in every form the caller may search |
| Semantic concept | Same panel, "A concept" | One typed condition over the fields designers mapped to an organization field concept, restricted to fields the Authority approved for the caller with that operator |

**Within ADR-PB-004.** Confidential and Restricted fields and encrypted fields are never searchable: the Authority never approves them, so
they never take part, whatever a concept mapping says. A mapping of such a field is also refused at design time
(`FIELD_CONCEPT_NOT_COMPATIBLE` / `FIELD_CONCEPT_FIELD_PROTECTED`). Concept mappings are untrusted business metadata: they only choose
candidate fields and confer no search or read permission.

**Trusted path.** Search across forms reuses the C7 V1 verified scan per form: field-predicate authorization from the Authority
capability list first, then for each form the Authority catalogue, batch verification of every record against its accepted head,
evaluation on readable top-level values only (OR across the fields of one form), and a final re-validation of every snapshot. One
authorization revision, one record budget (500), one byte budget and one time budget (15 s) cover the whole search. Records locked by an
access challenge and concealed records are excluded exactly as in V1. Execution evidence is journaled by the Authority for every form
snapshot (field ids, operators, counts; never values), in entries of at most five fields.

**Typed, non-partial failures.** `SEARCH_VERIFICATION_LIMIT` with `limit_kind` `forms` (more than 200 candidate forms or more than 25
searched forms by default; approved ceilings 500 and 50), `fields` (more than 25 candidate fields in one form), `records`, `bytes` or
`time`; `SEARCH_SNAPSHOT_CHANGED` when authorization or content moved; `SEARCH_VERIFICATION_UNAVAILABLE` as in C7. No partial result and
no count of anything outside the searched, discoverable scope is ever returned.

**Not provided (ADR-PB-004):** ranking, fuzzy or full-text-index matching, searching Confidential/Restricted values, repeating sections,
related records, documents, the IX indexed engine for this mode (V1 only), and completeness against a hostile business database beyond
what C7 already proves (G06 stays open).

**Data.** `field_concepts` (organization-scoped, owner FormDesigner) and `field_definitions.field_concept_id` (migration
`BusinessC16FieldConcepts`); audit action `FIELD_CONCEPT_CHANGED`. Routes: `GET/POST /api/v1/field-concepts`,
`PATCH /api/v1/field-concepts/{fieldConceptId}`, `PUT /api/v1/form-definitions/{formDefinitionId}/fields/{fieldDefinitionId}/concept`,
`GET /api/v1/form-records/cross-form-search-capabilities`, `POST /api/v1/form-records/cross-form-search` (later pages through the
existing `POST /api/v1/form-records/field-search/page`).

## DR-C7-5 — Security Administrator coverage view

Already delivered by C8 M4-4 (AC-8.5, C-169): the Security Home "Encryption coverage" card reads the user-plane Authority route
`POST /internal/v1/field-protection/coverage` (Security Administrators only, otherwise 404; counts, attestation ids and times only; no
record ids, no record enumeration, no SpiceDB call, no verifier route). C16 adds nothing to it. Still deferred by owner decision C-169
OD-2: migration status and the "Request verification" action on the card.
