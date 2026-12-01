using System.Text.Json;
using EnterpriseForms.Domain.Features.Audit;

namespace EnterpriseForms.Application.Features.FormRecords.Ports;

/// <summary>
/// C14 (§3.3, R-L-WEB-2-1): whether a local audit event is a record edit committed by a share editor — from its <c>sharedEdit</c> metadata
/// flag (written by the record update since C14) or, for older events, the update handler's own fixed description constant. Never from
/// displayed text. Null for any action other than <c>RECORD_UPDATED</c>.
/// </summary>
public static class SharedEditClassifier
{
    public static bool? Of(AuditEvent auditEvent)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        if (auditEvent.EventAction != AuditActions.RecordUpdated)
        {
            return null;
        }

        return FlagOf(auditEvent.EventMetadataJson) || string.Equals(auditEvent.EventDescription, UpdateFormRecord.UpdateFormRecordHandler.SharedEditAuditDescription, StringComparison.Ordinal);
    }

    private static bool FlagOf(string? metadataJson)
    {
        if (string.IsNullOrWhiteSpace(metadataJson) || metadataJson.Length > 65_536)
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(metadataJson);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty("sharedEdit", out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
