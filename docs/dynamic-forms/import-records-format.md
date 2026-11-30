# Import records format — `enterpriseforms.import.records.v1` (Phase C13 WP2)

- **Status:** implemented in Phase C13 WP2 (Development/Test only), not independently reviewed, not a production approval. Normative
  design: `docs/architecture/PHASE_C13_WP0_IMPORT_CENTER_PROPOSAL.md` §3.1, §3.7 and §3.11 (review finding B1: no reusable C12 schema
  exists, so this schema is new).
- **Code:** reader `src/backend/EnterpriseForms.Application/Features/Imports/Sources/JsonImportReader.cs`; format detection
  `ImportSourceSniffer.cs`; neutral parsed model `ImportSourceModel.cs`; tests
  `tests/features/EnterpriseForms.Api.ContractTests/C13ImportSourceReaderTests.cs`.
- **Scope:** one JSON document of new records for one target form, with repeating-group entries and child records nested under a
  relationship key. Documents cannot be imported in this format (only from a same-organization C12 archive). Linking to existing records,
  form definitions, historical versions and record history are out of scope.

## 1. Encoding

- RFC 8259 JSON, UTF-8. A leading UTF-8 byte order mark is accepted and ignored. The source is detected from its content: its first
  non-whitespace byte (after an optional BOM) is `{`.
- The whole source is at most 100 MiB (it is scanned whole before it is parsed).
- Invalid UTF-8, a lone surrogate (raw, or escaped such as `"\uD800"`, in a string or a property name), a comment, a trailing comma and any
  content after the root object are refused.

## 2. Schema (closed)

```text
{ "format": "enterpriseforms.import.records.v1", "records": [ Record, ... ] }

Record = {
  "recordKey"?: string (1..256 characters),
  "values"?:   { "<fieldKey>": Value, ... },
  "groups"?:   { "<groupKey>": [ { "<fieldKey>": Value, ... }, ... ] },
  "children"?: { "<relationshipKey>": [ Record, ... ] },
  "owner"?, "ownerTeam"?, "team"?, "shares"?, "roles"?, "classification"?, "organizationId"?, "createdBy"?: any JSON
}

Value = string | number | boolean | null | [ string, ... ]
```

- `format` and `records` are required; `records` may be empty. Every other property of a record is optional.
- The schema is **closed**: any property not listed above, at any level, is refused. Property order does not matter.
- `recordKey` is an intra-source key (used for duplicate detection where the importer configures it, §3.9). It is NFC-normalized and must
  have 1 to 256 characters.
- `values` holds the record's top-level (non-repeating) values. `groups` holds repeating-group entries in source order; an entry's
  occurrence is its 1-based position in its group's array. `children` holds child records, created under this record, per relationship
  key; a child is itself a `Record` and may have its own children.
- Field keys, group keys and relationship keys are NFC-normalized; two keys of one object that are equal after NFC are duplicates.

## 3. Values are invariant wire values

The format carries values exactly as the platform's API wire format does; nothing is parsed with a locale or a parsing preset:

| Field type | JSON value |
|---|---|
| String | a string (NFC-normalized) |
| Integer, Decimal | a number in invariant form (`-12.50`: a decimal point, no grouping); its exact token text is kept, never re-formatted |
| Date | a string `YYYY-MM-DD` (ISO 8601 calendar date, never shifted by a time zone) |
| DateTime | a string ISO 8601 date-time **with an offset** (`2026-11-29T09:30:00-05:00` or `...Z`) |
| Boolean | `true` / `false` |
| Guid | a string in the canonical `D` form |
| Option (single) | a string: the option **key** (never the display text, never an option id) |
| Option (multi-select) | an array of option-key strings |
| any | `null`: an explicit absent value |

- An array may contain only strings; any other member is refused.
- **Field ids and option ids are never accepted in this format** (review finding m8): records are keyed only by `fieldKey` and
  `optionKey`. A key that is not an exact (NFC) match for an identifier of the target but is confusable with one (Unicode TR39 skeleton,
  `confusables.txt` 16.0.0) is refused with `IMPORT_IDENTIFIER_SPOOFED`.
- The reader keeps each value's JSON kind (text, number, boolean, null, list); type and value validation against the target form
  version happen in the dry run, not in the reader.

## 4. Ownership and permission claims are ignored

`owner`, `ownerTeam`, `team`, `shares`, `roles`, `classification`, `organizationId` and `createdBy` are accepted so that a source produced
elsewhere is not refused for carrying them, but their values are **never read or used**. The owner of every root record is the importer
(or the one team the importer chooses for the job, which the Authority validates); children inherit ownership in the Authority (§3.7).
The names of the claims a record carries are reported and recorded as `IMPORT_OWNER_CLAIM_IGNORED`.

## 5. Refusals (the whole source; no partial dry run)

| Code | When |
|---|---|
| `IMPORT_SOURCE_MALFORMED` | invalid UTF-8; not one JSON object; trailing content; a comment or trailing comma; a lone surrogate; an unknown property anywhere; a duplicate property name in any object (compared after unescaping); NFC-equal duplicate keys; a missing or wrong `format`; a missing `records`; a wrong type (for example `records` not an array, a record not an object, a non-string array member, an object as a value); a `recordKey` that is empty or longer than 256 characters |
| `IMPORT_LIMIT_EXCEEDED` | a limit below is exceeded |

A refusal names a structural location (the 1-based record number in the order of section 6), never a value or a key.

## 6. Record order

Records are numbered from 1 in **preorder**: a record comes before its children, children in the order of their relationship keys and
array positions. A child record is reported with its parent's number and its relationship key.

## 7. Limits (engineering defaults, validated as configuration at startup)

| Limit | Default |
|---|---|
| Source size | 100 MiB |
| JSON nesting depth (the root object is depth 1) | 32 |
| JSON tokens | 5,000,000 |
| Records (roots and nested children) | 2,000 |
| Values per record (top-level values plus every group entry's values) | 250 |
| Record tree depth (roots are depth 1) | 8 |

## 8. Example

```json
{
  "format": "enterpriseforms.import.records.v1",
  "records": [
    {
      "recordKey": "case-0001",
      "values": {
        "family_name": "Tremblay",
        "date_of_birth": "1980-04-12",
        "risk_level": "high",
        "languages": ["en", "fr"],
        "prior_count": 2,
        "is_active": true,
        "notes": null
      },
      "groups": {
        "aliases": [
          { "alias_name": "J. Tremblay" },
          { "alias_name": "Jean T." }
        ]
      },
      "children": {
        "accused_addresses": [
          { "recordKey": "case-0001-a1", "values": { "street_line": "100 Main St", "province": "ON" } }
        ]
      },
      "owner": "someone@example.invalid"
    }
  ]
}
```

This produces two records: 1 (the root, which reports the ignored claim `owner`) and 2 (its child under `accused_addresses`, parent 1).
