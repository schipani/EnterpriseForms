namespace EnterpriseForms.Domain.Features.Imports;

/// <summary>
/// Phase C16 (OD-AI-10): the Worker's bookkeeping of one record id it nominated to the Authority's <c>AbandonRecordRegistration</c>
/// transition — an untrusted BusinessDb hint, never a decision. It only keeps the sweeper from nominating the same id every sweep: a
/// terminal answer (<c>Abandoned</c>, <c>AlreadyAbandoned</c>) is final; a <c>NotEligible</c> answer is checked again after the configured
/// interval. A planted or altered row can only delay an abandonment (availability), never cause one: the Authority decides from its facts.
/// </summary>
public sealed class RecordRegistrationAbandonmentCheck
{
    public Guid RecordRegistrationAbandonmentCheckId { get; set; }

    public Guid TenantId { get; set; }

    public Guid FormRecordId { get; set; }

    /// <summary><c>Abandoned</c>, <c>AlreadyAbandoned</c> or <c>NotEligible</c> (the Authority's last answer).</summary>
    public string AbandonmentOutcomeName { get; set; } = string.Empty;

    /// <summary>The Authority's reason code of the last answer.</summary>
    public string AbandonmentReasonCode { get; set; } = string.Empty;

    /// <summary>The Authority's AbandonRecordRegistration command (an Abandoned answer only).</summary>
    public Guid? AbandonmentSecurityCommandId { get; set; }

    public DateTimeOffset AbandonmentCheckedOn { get; set; }

    public int AbandonmentCheckCount { get; set; }

    /// <summary>Set once the business freed the record's child-list slot and recorded the audit event (terminal answers only).</summary>
    public DateTimeOffset? BusinessCleanupCompletedOn { get; set; }

    public static bool IsTerminal(string outcomeName) => outcomeName is "Abandoned" or "AlreadyAbandoned";
}
