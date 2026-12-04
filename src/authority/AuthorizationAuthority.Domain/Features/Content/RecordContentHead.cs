namespace AuthorizationAuthority.Domain.Features.Content;

/// <summary>The single trusted current content commitment of a registered record (A8). Revision 0 means "no content accepted yet".</summary>
public sealed class RecordContentHead
{
    public Guid RecordContentHeadId { get; set; }

    public Guid OrganizationId { get; set; }

    public Guid FormRecordId { get; set; }

    public long CommittedContentRevision { get; set; }

    public Guid? CommittedOperationId { get; set; }

    public Guid? CurrentRecordManifestCommitId { get; set; }

    public byte[] CommittedManifestRoot { get; set; } = [];

    public int SignatureKeyVersion { get; set; }

    public int ManifestSchemaVersion { get; set; } = 1;

    public bool ContentHeadQuarantined { get; set; }

    public string? QuarantineReasonCode { get; set; }

    public DateTimeOffset ContentHeadModifiedOn { get; set; }

    /// <summary>
    /// Phase C16 (OD-AI-9): set once when an approved retention purge disposed the record's content. Afterwards the head is not
    /// verified (the business rows are gone by design): reads answer <c>RECORD_PURGED</c>, never an integrity failure, and no write is
    /// accepted. The manifests, leaves and journal entries stay (immutable evidence).
    /// </summary>
    public DateTimeOffset? ContentHeadPurgedOn { get; set; }
}
