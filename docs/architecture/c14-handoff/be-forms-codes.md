# C14 handoff — L-BE-FORMS error codes, reasons and presentation codes

Lane L-BE-FORMS (FormDefinitions and FormDesigner features), C14 design §3.3 and §10 (OD-C14-12 B). Consumer: **L-I18N**, which writes an
`en` and a `fr` catalog entry for every code and reason below and for every presentation code in the later sections. Wire contract,
parameter types and the raising pattern are those of `be-text-codes.md` ("Wire contract", "Raising a reason"): `title` is the code,
`reason` the sub-code, `reason_parameters` the typed safe parameters (`number`, `boolean`, `key`, `code`, `id`), `detail` an English
diagnostic only. Policy as in `be-text-codes.md`: every user-correctable site of a code with more than one cause (`LAYOUT_INVALID`,
`INVALID_REQUEST`, `LIMIT_EXCEEDED`, `PRECONDITION_FAILED`, `PRECONDITION_REQUIRED`) carries a reason; a single-meaning code, an
authorization refusal (`NOT_FOUND`, `FORBIDDEN`: never refined, non-disclosure) and a system failure keep the code alone.

The coverage scan `C14TextCoverageScanTests.FormsFeatureCodesAndReasonsAreListedInAHandoffList` fails when a code or a reason (with its
exact parameter set) emitted under `Features/FormDefinitions` or `Features/FormDesigner` is missing from this list and `be-text-codes.md`.
Meanings use `{parameter}` placeholders.

## Codes and reasons

| Code | Reason | Parameters | English meaning | Owner |
|---|---|---|---|---|
| `AUTHORITY_UNAVAILABLE` | — | — | The Authorization Authority could not be reached; nothing was changed. Try again | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `CLASSIFICATION_BELOW_FLOOR` | — | — | The classification is below the organization's minimum | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `CONTINUATION_INVALIDATED` | — | — | The protection reconciliation must start again (internal worker state) | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `DECLASSIFICATION_REQUIRED` | — | — | Removing encryption needs an approved declassification first | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `DRAFT_REVISION_CONFLICT` | — | — | The draft was changed by someone else; reload and compare | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_CONCEPT_EXISTS` | — | — | A concept with this key already exists | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_CONCEPT_REVISION_CONFLICT` | — | — | The concept was changed by someone else; reload and try again | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_KEY_EXISTS` | — | — | A field with this key already exists; re-add the existing field instead | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_KEY_IMMUTABLE` | — | — | A field key never changes | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_PROTECTION_DOWNGRADE_REFUSED` | — | — | The Authority refused to remove this field's encryption | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_PROTECTION_REQUIRED` | — | — | This field must stay encrypted | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_REVISION_CONFLICT` | — | — | The field was changed by someone else; reload and try again | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_RETIRED` | — | — | A retired field is still placed in the draft; remove it from the layout or reinstate it before publishing (the field keys are in the problem's field list) | L-BE-FORMS (FormDesigner, Phase C16) |
| `FIELD_SCOPE_CHANGE_REFUSED` | — | — | This field cannot move into or out of a section that allows multiple entries | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_SCOPE_CHANGE_REFUSED` | `FIELD_HAS_VALUES` | `fieldKey:key` | {fieldKey} already holds values, so it stays in its section | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_SCOPE_CHANGE_REFUSED` | `FIELD_IS_DOCUMENT` | `fieldKey:key` | Document fields cannot be placed in a section that allows multiple entries | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_SCOPE_CHANGE_REFUSED` | `FIELD_PUBLISHED` | `fieldKey:key`, `versionNumber:number` | {fieldKey} is part of published version {versionNumber}, so it stays in its section | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_TYPE_IMMUTABLE` | — | — | A field's data type never changes | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FORBIDDEN` | — | — | You do not have permission to do this | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FORM_DEFINITION_MODIFIED_CONCURRENTLY` | — | — | The form was changed by someone else; reload and try again | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FORM_PUBLICATION_PENDING` | — | — | The previous version is not yet registered with the Authority; retry its registration, then publish again | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `GROUP_KEY_EXISTS` | — | — | A repeating group with this key already exists on the form | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `IDEMPOTENCY_KEY_REQUIRED` | — | — | The request needs an Idempotency-Key header | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | — | — | The request is not valid | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | — | — | The layout is not valid | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LIMIT_EXCEEDED` | — | — | A limit was reached | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `MIGRATION_IN_PROGRESS` | — | — | A protection migration of this field is in progress | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `MIGRATION_NOT_RETRYABLE` | — | — | This protection migration cannot be retried | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `NOT_FOUND` | — | — | Not found | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `NO_DOWNGRADE_TO_CANCEL` | — | — | There is no encryption removal to cancel | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `NO_DRAFT` | — | — | This form has no draft | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `NO_DRAFT_CHANGES` | — | — | The draft is identical to the current version; nothing to publish | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `NO_PROTECTION_CHANGE` | — | — | The field already has this protection | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `NO_PROTECTION_DECISION` | — | — | The Authority has no protection decision for this field yet | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `OPTION_LIST_EXISTS` | — | — | An option list with this name already exists | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `OPTION_LIST_REVISION_CONFLICT` | — | — | The option list was changed by someone else; reload and try again | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `OPTION_MANAGED_BY_LIST` | — | — | The options of this field come from a shared list; change the list instead | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `PLAINTEXT_DOWNGRADE_NOT_PERMITTED` | — | — | The organization does not permit storing this field without encryption | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `PLAINTEXT_NOT_PERMITTED` | — | — | The organization does not permit unencrypted fields of this classification | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `PRECONDITION_FAILED` | — | — | The resource changed in the meantime; reload and try again | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `PRECONDITION_REQUIRED` | — | — | The request needs an If-Match header with the current version | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `RECONCILIATION_IN_PROGRESS` | — | — | A protection reconciliation of this field is in progress | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `RELATIONSHIP_CYCLE` | — | — | The related form list would create a cycle of forms | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `RELATIONSHIP_KEY_EXISTS` | — | — | A related form list with this key already exists on the form | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `VERSION_CONFLICT` | — | — | Another version was published meanwhile; reload and try again | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `VERSION_NOT_FOUND` | — | — | Version not found | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `APPROVAL_REFERENCE_REQUIRED` | `maxLength:number` | A governance approval reference of 1 to {maxLength} characters is required | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `CHANGE_REASON_INVALID` | `maxLength:number`, `minLength:number` | Give a reason of {minLength} to {maxLength} characters | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `CLASSIFICATION_UNKNOWN` | — | The classification must be Public, Internal, Confidential or Restricted | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `DECLASSIFICATION_NOT_ENCRYPTED` | — | Declassification applies only to an encrypted field (documents are always encrypted) | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `DECLASSIFICATION_NOT_LOWER` | `classification:code` | The field is already {classification}; declassification must lower the classification | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `DECLASSIFICATION_TARGET_INVALID` | — | A field can only be declassified to Public or Internal | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `DOCUMENTS_IN_REPEATING_SECTION` | — | Document collections cannot be placed in a section that allows multiple entries | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `FIELD_CONCEPT_DATA_TYPE_INVALID` | — | Choose the concept's data type: text, whole number, decimal number, date, date and time, or yes/no | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `FIELD_CONCEPT_DESCRIPTION_INVALID` | `maxLength:number` | The concept description can have at most {maxLength} characters, without markup | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `FIELD_CONCEPT_KEY_INVALID` | `maxLength:number` | The concept key needs 1 to {maxLength} lower-case letters, digits or underscores, starting with a letter | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `FIELD_CONCEPT_NAME_INVALID` | `maxLength:number` | The concept name needs 1 to {maxLength} characters, without markup | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `FIELD_CONCEPT_STATUS_INVALID` | — | A concept is active or retired | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `FIELD_DEFINITIONS_INVALID` | `maxCount:number` | Give 1 to {maxCount} fields with unique snake_case keys and display names | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `FIELD_DEFINITION_INVALID` | `maxLength:number` | Give a snake_case key, a display name of at most {maxLength} characters and a supported data type | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `FIELD_DISPLAY_INVALID` | `maxDescriptionLength:number`, `maxLength:number` | The display name needs 1 to {maxLength} characters and the description at most {maxDescriptionLength} | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `FIELD_NOT_ENCRYPTED` | — | The field is not encrypted (documents are always encrypted) | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `FIELD_NOT_LIST_BOUND` | — | This field does not use a shared option list | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `FORM_ACCESS_CHANGE_INVALID` | `maxCount:number`, `maxLength:number`, `minLength:number` | Give 1 to {maxCount} access changes and a reason of {minLength} to {maxLength} characters | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `FORM_NAME_INVALID` | `maxLength:number` | The form name is required: at most {maxLength} characters, without control characters | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `GROUP_DEFINITION_INVALID` | `maxLength:number` | Give a snake_case group key and a display name of at most {maxLength} characters | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `GROUP_NOT_IN_FORM` | — | The repeating group does not belong to this form | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `GROUP_PARENT_NOT_IN_FORM` | — | The parent repeating group does not belong to this form | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `NAME_SOURCE_LANGUAGE_UNSUPPORTED` | — | The language of the form name must be one of the ten form languages | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `OPTIONS_INVALID` | `maxCount:number` | A dropdown needs 1 to {maxCount} options with unique snake_case keys and display texts | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `OPTIONS_NOT_DROPDOWN` | — | Only dropdown fields have options | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `OPTION_CHANGES_INVALID` | `maxCount:number` | Send at most {maxCount} changes, one per option key | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `OPTION_INVALID` | `maxLength:number` | An option needs a snake_case key and a display text of 1 to {maxLength} characters without markup | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `OPTION_KEY_EXISTS` | `optionKey:key` | The option key {optionKey} already exists (keys never change) | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `OPTION_KEY_IMMUTABLE` | — | Option keys never change; deactivate the option and add a new one | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `OPTION_LIST_DESCRIPTION_INVALID` | `maxLength:number` | The description can have at most {maxLength} characters, without markup | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `OPTION_LIST_EMPTY` | — | The option list has no items | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `OPTION_LIST_INVALID` | `maxDescriptionLength:number`, `maxLength:number` | An option list needs a name of at most {maxLength} characters and a description of at most {maxDescriptionLength}, without markup | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `OPTION_LIST_ITEMS_INVALID` | `maxCount:number` | An option list needs 1 to {maxCount} items with unique snake_case keys and display texts | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `OPTION_LIST_NAME_INVALID` | `maxLength:number` | The list name needs 1 to {maxLength} characters, without markup | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `OPTION_SETTINGS_NOT_DROPDOWN` | — | Option selection modes and shared option lists apply to dropdown fields only | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `PROTECTION_MODE_UNKNOWN` | — | The protection mode must be Standard or ApplicationEncrypted | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `RELATIONSHIP_DEFINITION_INVALID` | `maxCount:number` | Give a snake_case key, a display name, 0 <= minimum <= maximum <= {maxCount} and a different child form | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `SOURCE_LANGUAGE_UNSUPPORTED` | — | The source language must be one of the ten form languages | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `TRANSLATED_DESCRIPTION_INVALID` | `languageCode:code`, `maxLength:number` | The {languageCode} description can have at most {maxLength} characters, without control, bidirectional or other invisible format characters | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `TRANSLATED_NAME_INVALID` | `languageCode:code`, `maxLength:number` | The {languageCode} form name is required: at most {maxLength} characters, without control, bidirectional or other invisible format characters | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `TRANSLATION_INVALID_UNICODE` | `languageCode:code` | The {languageCode} text is not valid Unicode | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `TRANSLATION_IN_SOURCE_LANGUAGE` | `languageCode:code` | The name is already in {languageCode}; a translation cannot be added or changed in the source language | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `TRANSLATION_LANGUAGE_DUPLICATE` | `languageCode:code` | The language {languageCode} appears twice | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `TRANSLATION_LANGUAGE_UNSUPPORTED` | — | A translation language must be one of the ten form languages | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `TRANSLATION_TOO_MANY` | `maxCount:number` | Give at most {maxCount} translations, one per language | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `VERSION_BEHAVIOR_UNKNOWN` | — | The version behaviour must be Historical, Latest or Hybrid | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `INVALID_REQUEST` | `FIELD_LIFECYCLE_UNKNOWN` | — | The field lifecycle must be Available, Deprecated or Retired | L-BE-FORMS (FormDesigner, Phase C16) |
| `INVALID_REQUEST` | `VERSION_REFERENCE_INVALID` | `property:key` | The {property} reference must be a version id or "draft" | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `BEHAVIOUR_ON_NON_FIELD` | — | Rules, read-only and "show in form" apply to fields only | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `BOOLEAN_EXPECTED` | `property:key` | The layout setting {property} must be true or false | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `CLEAR_WHEN_HIDDEN_WITHOUT_RULE` | `fieldKey:key` | Field {fieldKey}: clearing the value when hidden needs a visibility rule | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `COLUMN_PLACEMENT_OUTSIDE_GRID` | — | The start column and width extend beyond the four-column grid | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `COLUMN_SPAN_INVALID` | — | The width must be 1 to 4 columns | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `COLUMN_START_INVALID` | — | The start column must be 1 to 4 | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `CONTROL_INCOMPATIBLE` | `control:code`, `dataType:code`, `fieldKey:key` | Field {fieldKey}: the control {control} cannot be used for a {dataType} field | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `CONTROL_KIND_MISMATCH` | `fieldKey:key` | Field {fieldKey}: the element kind does not match the field's data type | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `CONTROL_UNKNOWN` | `control:code` | The control {control} is not supported | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `DEFAULT_OPTION_INACTIVE` | `fieldKey:key`, `optionKey:key` | Field {fieldKey}: the default {optionKey} is deactivated; choose an active option | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `DEFAULT_OPTION_KEYS_INVALID` | — | The default selections must be a list of option keys | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `DEFAULT_OPTION_UNKNOWN` | `fieldKey:key`, `optionKey:key` | Field {fieldKey}: the default {optionKey} is not an option of this field | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `DEFAULT_SELECTION_SINGLE` | `fieldKey:key` | Field {fieldKey} allows one selection, so it can have only one default | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `DOCUMENT_SECURITY_SETTINGS_INVALID` | — | The document security settings of a document field are not valid | L-BE-FORMS (FormDefinitions, FormDesigner; BL-DOCSEC-01 DS-1) |
| `LAYOUT_INVALID` | `ELEMENT_KIND_UNKNOWN` | `kind:code` | The element kind {kind} is not supported | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `FIELD_GROUP_MISMATCH` | `fieldKey:key`, `inRepeatingSection:boolean`, `sectionKey:key` | Field {fieldKey} cannot be placed in section {sectionKey}: a field belongs to its repeating section, or to none, for life | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `FIELD_NOT_IN_FORM` | — | The layout places a field that does not belong to this form | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `FIELD_PLACED_TWICE` | — | A field can be placed only once in the layout | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `GRID_COLUMNS_INVALID` | — | A section has a four-column grid | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `HIDDEN_FIELD_REQUIRED` | `fieldKey:key` | Field {fieldKey} is not shown in the form, so it cannot be required | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `LAYOUT_EMPTY` | — | A published version needs at least one element | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `LAYOUT_NOT_AN_OBJECT` | — | The layout is not a valid layout object | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `LAYOUT_NOT_DETERMINISTIC` | — | The layout could not be stored in its canonical form | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `LAYOUT_SCHEMA_VERSION_UNSUPPORTED` | — | The layout schema version must be 1, 2 or 3 | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `LAYOUT_TOO_LARGE` | `maxBytes:number` | The layout is larger than {maxBytes} bytes | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_DEPENDENCY_INVALID` | — | The dependent-choices setting must name exactly one other dropdown field as its parent | L-BE-FORMS (FormDefinitions, FormDesigner); C14b WP-A1 |
| `LAYOUT_INVALID` | `OPTION_DEPENDENCY_REQUIRES_SCHEMA_3` | — | Dependent choices from an organization list need layout schema version 3 | L-BE-FORMS (FormDefinitions, FormDesigner); C14b WP-A1 |
| `LAYOUT_INVALID` | `OPTION_FILTER_CYCLE` | — | Dropdown dependencies cannot form a cycle | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_FILTER_GROUP_MISMATCH` | `fieldKey:key`, `parentFieldKey:key` | Field {fieldKey} can depend on a dropdown of the same repeating section or outside repeating sections, not on {parentFieldKey} | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_FILTER_INVALID` | — | The dependent-dropdown settings are not valid | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_FILTER_NOT_DROPDOWN` | — | Only dropdowns can filter their choices by another dropdown | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_FILTER_OPTION_UNKNOWN` | `fieldKey:key`, `optionKey:key` | Field {fieldKey}: {optionKey} is not an option of this dropdown | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_FILTER_PARENT_INVALID` | `fieldKey:key` | Field {fieldKey}: the field its choices depend on must be a dropdown placed in this layout | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_FILTER_PARENT_OPTION_UNKNOWN` | `fieldKey:key`, `optionKey:key`, `parentFieldKey:key` | Field {fieldKey}: {optionKey} is not an option of {parentFieldKey} | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_FILTER_SELF` | `fieldKey:key` | Field {fieldKey} cannot filter its choices by itself | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_FILTER_TOO_LARGE` | `maxCount:number` | A dependent dropdown can map at most {maxCount} options | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_SETTINGS_NOT_DROPDOWN` | `fieldKey:key` | Field {fieldKey}: default selections and option snapshots apply to dropdown fields only | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_SNAPSHOT_INVALID` | `maxCount:number` | The option snapshot must be a list of at most {maxCount} options | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_TRANSLATIONS_NOT_DROPDOWN` | `fieldKey:key` | Field {fieldKey}: option translations apply to dropdown fields only | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_TRANSLATIONS_NOT_FIELD` | `kind:code` | Option translations apply to dropdown fields only, not to a {kind} element | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_TRANSLATIONS_ON_SNAPSHOT` | `fieldKey:key` | Field {fieldKey}: a draft keeps option translations in optionTranslations, not on the option snapshot | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_TRANSLATIONS_TOO_MANY` | `maxCount:number` | Option translations can cover at most {maxCount} options | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_TRANSLATION_DUPLICATE` | — | Option translations name an option twice | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_TRANSLATION_KEY_INVALID` | — | Option translations must be keyed by option ids | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `OPTION_TRANSLATION_UNKNOWN_OPTION` | `fieldKey:key` | Field {fieldKey}: option translations name an option this field does not have | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `PATTERN_INVALID` | — | The pattern is not a valid regular expression | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `PROTECTION_BELOW_CLASSIFICATION` | — | Confidential and Restricted fields must be encrypted | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `PROTECTION_INVALID` | — | The protection must name a classification and a protection mode | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `READ_ONLY_FIELD_REQUIRED` | `fieldKey:key` | Field {fieldKey} is read-only, so it can be required only if it is a dropdown with a default selection | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RELATED_LIST_PLACED_TWICE` | — | A related form list can be placed only once in the layout | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RELATIONSHIP_NOT_IN_FORM` | — | The layout places a related form list that does not belong to this form | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `REPEATING_SECTION_ELEMENT_NOT_ALLOWED` | `sectionKey:key` | Section {sectionKey} allows multiple entries; document collections and related form lists cannot be placed in it | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `REPEAT_GROUP_NOT_IN_FORM` | `sectionKey:key` | Section {sectionKey}: the repeating group does not belong to this form | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `GROUP_NESTING_CYCLE` | — | Repeating sections cannot repeat inside themselves | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `GROUP_NESTING_TOO_DEEP` | `maxDepth:number` | Repeating sections can be nested at most {maxDepth} levels deep | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `GROUP_PARENT_MISMATCH` | `sectionKey:key` | Section {sectionKey}: the section it repeats inside cannot change | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `GROUP_PARENT_NOT_PLACED` | `sectionKey:key` | Section {sectionKey} repeats inside a section that is not in this layout; place that section first | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `REPEAT_GROUP_PLACED_TWICE` | — | A repeating group can be placed by one section only | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `REPEAT_INVALID` | — | The multiple-entries settings are not valid | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `REPEAT_LIMITS_INVALID` | `maxCount:number` | A section allowing multiple entries needs 0 <= minimum <= maximum <= {maxCount} | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `REPEAT_MINIMUM_REQUIRED` | — | When people cannot add entries, the section needs a minimum of at least one entry | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `REQUIRED_WITHOUT_ACTIVE_OPTION` | `fieldKey:key` | Field {fieldKey} is required but has no active option to choose | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_CONDITION_INVALID` | — | A rule condition is not valid | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_CYCLE` | — | Rules cannot depend on each other in a cycle | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_FIELD_REQUIRED` | — | A rule comparison needs the field it reads | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_GROUP_INVALID` | `maxCount:number`, `operator:code` | The {operator} group needs 1 to {maxCount} conditions ("not" takes exactly one) | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_OPERATOR_NOT_ALLOWED` | `dataType:code`, `fieldKey:key`, `operator:code`, `sourceFieldKey:key` | Field {fieldKey}: the operator {operator} cannot be used on {sourceFieldKey} ({dataType}) | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_OPERATOR_UNKNOWN` | `operator:code` | The rule operator {operator} is not supported | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_SELF_REFERENCE` | `fieldKey:key` | Field {fieldKey}: a rule cannot read the field it controls | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_SOURCE_GROUP_MISMATCH` | `fieldKey:key`, `inRepeatingSection:boolean`, `sourceFieldKey:key` | Field {fieldKey}: a rule cannot read {sourceFieldKey} across repeating sections | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_SOURCE_NOT_IN_FORM` | `fieldKey:key`, `ruleKind:code` | Field {fieldKey}: the {ruleKind} rule reads a field that does not belong to this form | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_SOURCE_NOT_PLACED` | `fieldKey:key`, `ruleKind:code`, `sourceFieldKey:key` | Field {fieldKey}: the {ruleKind} rule reads {sourceFieldKey}, which must be a field placed in this layout | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_TOO_DEEP` | `maxDepth:number` | Rule conditions can be nested at most {maxDepth} levels deep | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_TOO_LARGE` | `maxCount:number` | A rule can contain at most {maxCount} conditions | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_TYPE_MISMATCH` | `dataType:code`, `fieldKey:key`, `ruleKind:code` | Field {fieldKey}: {ruleKind} rules do not apply to a {dataType} field | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_VALUES_INVALID` | `maxCount:number`, `operator:code` | The {operator} comparison needs 1 to {maxCount} values | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_VALUE_NOT_TEXT` | `property:key` | Rule value {property} must be text (numbers, dates and yes/no in their invariant form) | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_VALUE_REQUIRED` | `property:key` | The rule needs a value ({property}) | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_VALUE_TOO_LONG` | `maxLength:number`, `property:key` | Rule value {property} can have at most {maxLength} characters | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `RULE_VALUE_TYPE_MISMATCH` | `dataType:code`, `fieldKey:key`, `sourceFieldKey:key` | Field {fieldKey}: the value compared with {sourceFieldKey} does not fit its type ({dataType}) | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `SECTION_COUNT_INVALID` | `maxCount:number` | A layout needs 1 to {maxCount} sections | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `SECTION_ELEMENT_COUNT_EXCEEDED` | `maxCount:number` | A section can contain at most {maxCount} elements | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `SECTION_KEY_DUPLICATE` | `sectionKey:key` | The section key {sectionKey} is used twice | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `SOURCE_LANGUAGE_UNSUPPORTED` | — | The source language must be one of the ten form languages | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `SPACING_TOKEN_UNKNOWN` | `property:key` | The spacing {property} is not supported | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TEXT_INVALID` | `maxLength:number`, `property:key` | The text {property} can have at most {maxLength} characters and, except in a title, no markup | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TEXT_INVALID_UNICODE` | — | A layout text is not valid Unicode | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TEXT_NOT_NFC` | `property:key` | A stored layout text ({property}) is not normalized; the stored layout was altered | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TEXT_REQUIRED` | `property:key` | The text {property} is required | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TRANSLATIONS_REQUIRE_SCHEMA_3` | `property:key` | Translations ({property}) can only be saved in a version 3 layout | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TRANSLATION_EMPTY` | `property:key` | A translation ({property}) cannot be empty; remove it instead | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TRANSLATION_FORMAT_CHARACTER` | `codePoint:number`, `property:key` | A translation ({property}) cannot contain control, bidirectional or other invisible format characters; text direction comes from the language | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TRANSLATION_LANGUAGE_DUPLICATE` | `property:key` | A language appears twice in the translations ({property}) | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TRANSLATION_LANGUAGE_EMPTY` | `property:key` | Each translated language needs at least one text ({property}); remove the language instead | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TRANSLATION_LANGUAGE_UNSUPPORTED` | `property:key` | A translation language ({property}) must be one of the ten form languages | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TRANSLATION_MARKUP` | `property:key` | A translation ({property}) cannot contain markup | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TRANSLATION_SAME_AS_SOURCE` | `languageCode:code`, `property:key` | A translation ({property}) cannot be in the source language {languageCode} | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TRANSLATION_SHAPE_INVALID` | `property:key` | The translation ({property}) must be a text with an optional source digest | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TRANSLATION_SOURCE_DIGEST_INVALID` | `property:key` | The source digest ({property}) must be 64 lowercase hexadecimal characters | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TRANSLATION_TEXT_NOT_ALLOWED` | `property:key` | The text {property} cannot be translated here | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `TRANSLATION_TOO_LONG` | `maxLength:number`, `property:key` | A translation ({property}) can have at most {maxLength} characters | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `UPLOAD_POLICY_OUTSIDE_CEILINGS` | `maxBytes:number`, `maxCount:number` | The upload settings exceed the limits: at most {maxCount} files of {maxBytes} bytes | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `UUID_EXPECTED` | `property:key` | The layout setting {property} must be an id | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LAYOUT_INVALID` | `VALIDATION_BOUNDS_INCONSISTENT` | — | The validation limits are inconsistent (a minimum above its maximum, or out of range) | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LIMIT_EXCEEDED` | `FIELD_LIMIT_REACHED` | `maxCount:number` | A form can have at most {maxCount} fields | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LIMIT_EXCEEDED` | `GROUP_LIMIT_REACHED` | `maxCount:number` | A form can have at most {maxCount} repeating groups | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `LIMIT_EXCEEDED` | `OPTION_LIMIT_REACHED` | `maxCount:number` | A list can have at most {maxCount} options | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `PRECONDITION_FAILED` | `NAME_TRANSLATIONS_STALE` | — | The form name translations changed in the meantime; reload them and try again | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `PRECONDITION_REQUIRED` | `NAME_TRANSLATIONS_ETAG_REQUIRED` | — | Reload the form name translations and try again (the version they are based on is missing) | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_CONCEPT_NOT_COMPATIBLE` | `FIELD_CONCEPT_FIELD_PROTECTED` | — | Only a Public or Internal field in standard storage can be mapped to a concept; Confidential, Restricted and encrypted fields are never searchable | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_CONCEPT_NOT_COMPATIBLE` | `FIELD_CONCEPT_RETIRED` | — | A retired concept cannot receive new mappings | L-BE-FORMS (FormDefinitions, FormDesigner) |
| `FIELD_CONCEPT_NOT_COMPATIBLE` | `FIELD_CONCEPT_TYPE_MISMATCH` | — | The field's storage type differs from the concept's | L-BE-FORMS (FormDefinitions, FormDesigner) |

## Presentation codes (not errors)

Codes the FormDefinitions/FormDesigner responses carry beside a deprecated English text (the client renders the code; the English stays
for older clients and diagnostics only).

| Field | Code | English text (deprecated fallback) |
|---|---|---|
| `PublishImpactResponse.dataStatementCode` | `PUBLISH_PRESERVES_STORED_VALUES` | Publishing creates a new immutable version. It never deletes or changes stored values: values of fields that are no longer in the layout are kept, and existing records are only checked against the new version when they are next edited with it. |
| `PublishRecordImpactResponse.scopeStatementCode`, `VersionBehaviorImpactResponse.scopeStatementCode` | `COUNTS_DISCOVERABLE_RECORDS_APPROXIMATE` | Counts cover only records you can discover, and are approximate: they come from listing details in the application database, not from verified record reads. Records you cannot discover are never counted, and no field values are inspected. |
| `FieldProtectionVerificationResponse.basisCode` | `PROTECTION_MIGRATION_VERIFICATION_BASIS` | Checked by the migration worker against the Authorization Authority's accepted version of each record the business database lists. The result is stored in the business database: it is not protected against a database administrator, and records missing from the business database are not covered (security finding G19). |
| `FieldProtectionReconciliationResponse.basisCode` | `PROTECTION_RECONCILIATION_BASIS` | Reconciled by the Worker's separate field-protection verifier against the Authorization Authority's complete record population for this form, including records no user can open. … The copy shown here is stored in the business database. |
| `PublishImpactResponse.blockedReasonCode` + `blockedSubReason` | the error code and reason of the refusal (rows above) | `blockedReason` (English detail) |

Publish-impact notice codes (`PublishImpactNoticeResponse.code`; `items` carry each element's stable id, label and option label; the
English `elementLabels` composition is deprecated): `NEW_REQUIRED_FIELDS`, `VALIDATION_TIGHTENED`, `OPTIONS_NO_LONGER_AVAILABLE`,
`LIMITS_TIGHTENED`, `ELEMENTS_REMOVED`, `READ_ONLY_OR_HIDDEN`, `PROTECTION_CHANGED`, `REPEATING_SECTIONS_CHANGED`, `PRESENTATION_ONLY`,
`NO_CHANGES`, and (C14b, D9-9b) `OPTIONS_DISABLED_BY_ORGANIZATION`, `DEFAULT_OPTION_UNAVAILABLE`, `REQUIRED_WITHOUT_AVAILABLE_OPTION`; severities `Attention`, `Information`.

Comparison (D9-9a, `LayoutChangeResponse` / `LayoutChangeDetailResponse`):
- Targets `Form`, `Section`, `Field`, `DocumentCollection`, `RelatedFormList`; change types `Added`, `Removed`, `Modified`, `Moved`;
  significance `Presentation`, `Behaviour`, `Structure`. `labelMissing` replaces the English placeholder "(no label)".
- Aspects: `Title`, `Description`, `Label`, `HelpText`, `Placeholder`, `Control`, `Placement`, `Position`, `Section`, `Required`,
  `MinLength`, `MaxLength`, `Pattern`, `Minimum`, `Maximum`, `MinDate`, `MaxDate`, `ReadOnly`, `ShowInForm`, `ClearWhenHidden`,
  `VisibleWhen`, `RequiredWhen`, `OptionFilter`, `DefaultOptions`, `Protection`, `OptionAdded`, `OptionRemoved`, `OptionRelabelled`,
  `OptionDeactivated`, `OptionReactivated`, `OptionOrder`, `UploadPolicy`, `SummaryFields`, `Repeat`, `RepeatLimits`, `RepeatGroup`,
  `Kind`, `Element`, and (C14) `SourceLanguage`, `TitleTranslation`, `DescriptionTranslation`, `LabelTranslation`, `HelpTextTranslation`,
  `PlaceholderTranslation`, `OptionLabelTranslation` (each with `languageCode`), and (C14b, D9-9b) `OptionDisabledByOrganization` (value kind
  AVAILABILITY; current organization availability, snapshots unchanged).
- Value kinds (`valueKind`, with typed `beforeValues` / `afterValues`; the English `before`/`after` of these aspects are deprecated):
  `BOOLEAN` [value: boolean] (Required, ReadOnly, ShowInForm, ClearWhenHidden), `PRESENCE` [present: boolean] (VisibleWhen, RequiredWhen,
  OptionFilter), `AVAILABILITY` [available: boolean] (OptionDeactivated, OptionReactivated), `PLACEMENT` [columnSpan: number,
  startOnNewRow: boolean, columnStart: number, absent when not pinned], `REPEAT` [minOccurrences, maxOccurrences: number; allowAdd,
  allowRemove, allowReorder: boolean], `UPLOAD_POLICY` [allowMultiple: boolean, maxFiles: number, maxFileSizeBytes: number,
  allowedContentTypes: media types joined by ","], `PROTECTION` [classification: code, protectionMode: code]. Every other aspect's
  `before`/`after` is the designer's own value (label, key, number, ISO date, language code) and has no value kind.

## Audit actions

`FORM_TRANSLATIONS_PUBLISHED` and `FORM_DEFINITION_TRANSLATIONS_UPDATED` are in `AuditActions` and `AuditEventCatalog` (L-BE-TEXT, merged
in `c14/integration` 0e667064); the FormDesigner handlers emit them through those constants. Metadata keys (codes and counts only, never
text): `FORM_TRANSLATIONS_PUBLISHED` — `versionNumber`, `sourceLanguage`, `previousSourceLanguage`, `translationLanguages`,
`translationLanguageCount`, `translatedTextCount`, `translatableTextCount`, `changedTranslationCount`;
`FORM_DEFINITION_TRANSLATIONS_UPDATED` — `languagesAdded`, `languagesChanged`, `languagesRemoved`, `previousNameSourceLanguage`,
`nameSourceLanguage`, `nameTranslationsRevision`.

Phase C16: the FormDesigner field-concept handlers emit `FIELD_CONCEPT_CHANGED` (in `AuditActions` and `AuditEventCatalog`) with codes, ids
and revisions only: `conceptChange` (`Created`, `Updated`, `Retired`, `Reactivated`, `FieldMapped`, `FieldUnmapped`), `conceptDataType`,
`fieldConceptId`, `previousFieldConceptId`, `fieldConceptRevision`, `fieldDefinitionRevision`.

## Deprecated fallbacks remaining by design

The Authority's protection attestation `coverageStatement` and `incompleteReason` (`FieldProtectionAttestationResponse`) are Authority
text copied verbatim; they need codes from the Authority (L-BE-TEXT / Authority owner), not from this lane.
