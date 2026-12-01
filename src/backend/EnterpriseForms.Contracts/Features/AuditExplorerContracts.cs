namespace EnterpriseForms.Contracts.Features;

// ---- C8 M4-2: PG-054 audit explorer and PG-055 audit event detail (AC-8 §6). Security Auditors only (Authority view_audit);
// every page and detail is authorized and recorded by the Authority before any row is read (AC-8.3). Rows are the business
// audit projection, never independently verified (AUD-C7-01/G24 open). No record titles, values, file names, field keys or
// labels, free text or share scopes; record and field identifiers only. ----

/// <summary>Who performed the event: the local user id with its directory display name (D8-67a), and the actor type.</summary>
/// <summary>C14: <c>DisplayNameKind</c> is <c>Directory</c> (a directory name) or <c>FormerMember</c> (rendered by the client; the English is a deprecated fallback).</summary>
public sealed record AuditExplorerActorResponse(Guid? UserId, string? DisplayName, string ActorType, string? DisplayNameKind = null);

public sealed record AuditExplorerTargetResponse(string? EntityType, Guid? EntityId);

/// <summary>
/// The event envelope. <c>ActionLabel</c> comes from the redaction catalog (C14: deprecated English fallback; the client renders <c>Action</c>); <c>Recognized</c> is false for an action not in the
/// catalog (forged or newer), which is then shown as this envelope only. <c>FieldDefinitionId</c> is an id only (no key or label).
/// <c>Evidence</c> is always <c>BusinessProjection</c>.
/// </summary>
public sealed record AuditExplorerEventResponse(Guid AuditEventId, DateTimeOffset OccurredOn, long Sequence, string Category, string Action, string ActionLabel, bool Recognized, string Outcome,
    AuditExplorerActorResponse Actor, AuditExplorerTargetResponse Target, Guid? FormDefinitionId, string? FormDisplayName, Guid? FormRecordId, Guid? FieldDefinitionId, Guid CorrelationId, int SchemaVersion, string Evidence,
    string? FormNameSourceLanguage = null, IReadOnlyDictionary<string, FormNameTranslationResponse>? FormNameTranslations = null);

/// <summary>
/// The Authority's evidence for this response: the audit-stream revision of its AuditAccessAuthorized entry. Delivery is business-reported.
/// C14: <c>StatementCode</c> is the stable code the client renders; <c>Statement</c> is a deprecated English fallback.
/// </summary>
public sealed record AuditAccessEvidenceResponse(long AuthorityJournalRevision, string Statement, string? StatementCode = null);

/// <summary>
/// One page, newest first by event time with the sequence as tie-break (not commit order). <c>NextCursor</c> is opaque and bound
/// to the caller, the organization and these filters; every page is authorized and recorded again.
/// </summary>
/// C14: <c>OrderingStatementCode</c> and <c>EvidenceStatementCode</c> are rendered by the client; the statements are deprecated English fallbacks.
public sealed record AuditExplorerPageResponse(IReadOnlyList<AuditExplorerEventResponse> Items, string? NextCursor, int PageSize, string OrderingStatement, string EvidenceStatement, AuditAccessEvidenceResponse AccessEvidence,
    string? OrderingStatementCode = null, string? EvidenceStatementCode = null);

/// <summary>
/// An allowlisted metadata value. <c>Kind</c>: Identifier, Count, Status, Code or DirectoryName (no free text in M4). C14: the client
/// labels it from <c>Key</c> (the catalog key); <c>Label</c> is a deprecated English fallback. <c>BooleanValue</c> is set for a boolean
/// item and is its authoritative value (the client renders it); <c>Value</c> "Yes"/"No" is then a deprecated English fallback.
/// </summary>
public sealed record AuditMetadataItemResponse(string Key, string Label, string Kind, string Value, bool? BooleanValue = null);

/// <summary>
/// A metadata item present but withheld by policy: its label and the policy only, never the value or its length. C14: <c>Key</c>
/// (the catalog key) and <c>PolicyCode</c> (FREE_TEXT, DESIGN_LABEL, DESIGN_DIFF, RECORD_SCOPE, UNEXPECTED_SHAPE) are rendered by
/// the client; <c>Label</c> and <c>Policy</c> are deprecated English fallbacks.
/// </summary>
public sealed record AuditWithheldMetadataResponse(string Label, string Policy, string? Key = null, string? PolicyCode = null);

/// <summary>A link to a normal application route that authorizes on its own (seeing the link grants nothing). C14: the client labels it from <c>Relation</c>; <c>Label</c> is a deprecated English fallback.</summary>
public sealed record AuditEventLinkResponse(string Relation, string Label, string Href);

/// <summary>Archive receipt of the business row: always <c>None</c> until AUD-C7-01/G24.</summary>
public sealed record AuditReceiptResponse(string State, string Reason);

/// <summary>
/// The event detail. C14: <c>DescriptionSource</c> is <c>Catalog</c> (the client renders the action's catalog description from
/// <c>Event.Action</c>; <c>Description</c> is its deprecated English fallback) or <c>StoredEvidence</c> (<c>Description</c> is the
/// event's original stored text, immutable evidence in its source language, shown unaltered as a labelled fallback marked
/// <c>lang="en"</c>). The statement codes are rendered by the client; the statements are deprecated English fallbacks.
/// </summary>
public sealed record AuditEventDetailResponse(AuditExplorerEventResponse Event, string Description, IReadOnlyList<AuditMetadataItemResponse> Metadata, IReadOnlyList<AuditWithheldMetadataResponse> WithheldMetadata,
    IReadOnlyList<AuditEventLinkResponse> Links, AuditReceiptResponse Receipt, string OrderingStatement, string EvidenceStatement, AuditAccessEvidenceResponse AccessEvidence,
    string? DescriptionSource = null, string? OrderingStatementCode = null, string? EvidenceStatementCode = null);
