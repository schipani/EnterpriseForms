# C14 lane L-G21 — requests to other lanes

## R-G21-1 → L-BE-FORMS: keep stored v1/v2 layouts byte-stable under the v3 codec

**Why:** the Authority holds `layout-digest/v1` digests (SHA-256 of `FormLayoutCodec.Serialize(FormLayoutCodec.Parse(stored))`) for every
version published since C7 M2. C-188 publication recovery (`FormDesignerHandlers.AuthorityRegistration.cs:83-91`, `IsStagedVersionMismatch`)
and C13 import approval/execution (`ImportCatalog.cs:96-97`, `ImportRules.cs:118-125`) already compare a re-serialized stored layout with
those digests today. If the v3 codec re-serializes a stored v1 or v2 layout to different bytes (for example by writing a default
`sourceLanguage`, empty translation maps, a different property order or different escaping), every existing registration stops matching:
recovery reports `RecoveryBlocked` and imports of those forms fail. See `docs/security/G21_SIGNED_FORM_METADATA_DESIGN.md` §4.2.2.

**Request:** in the C14 codec work, (1) keep `Serialize(Parse(stored))` byte-identical for stored v1 and v2 layouts (omit v3-only
properties when absent; do not stamp a stored version's schema number on re-serialization); (2) add regression vectors with recorded bytes
and SHA-256 digests for at least one v1 and one v2 fixture, alongside the v3 Arabic/Devanagari vectors the C14 design already requires; (3)
keep the pinned `JavaScriptEncoder` explicit in `FormLayoutCodec`.

**Owner of the change:** L-BE-FORMS (`src/backend/**/Features/FormDefinitions/**`, `tests/features/EnterpriseForms.Api.ContractTests/C14Forms*.cs`).
