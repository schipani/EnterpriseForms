using System.Text.Json;
using AuthorizationAuthority.Contracts.V1;

namespace AuthorizationAuthority.Application.Features.DocumentSecurity;

/// <summary>One organization journal entry as replay reads it (stream, stream revision, kind, body).</summary>
public sealed record DocumentPinReplayEntry(string StreamName, long StreamRevision, string EventKind, JsonElement Body);

/// <summary>The protection of one document as rebuilt by replay (the registration's PIN columns; never a PIN).</summary>
public sealed record ReplayedDocumentProtection(
    Guid FileAttachmentId,
    Guid? FormRecordId,
    string DocumentSecurityLevel,
    string? PinProtectionStateName,
    Guid? PinProtectionLineageId,
    long RegistrationRevision,
    long PinCredentialRevision,
    string? PinSecretVerifierBase64,
    string? PinHashSaltBase64,
    int? PinHashParametersVersion,
    int? PinProtectionKeyVersion,
    string? PinProtectionKeyVersionReference);

/// <summary>The rebuilt state: every replayed document's protection and the per-user blocks (user, lineage).</summary>
public sealed record DocumentPinReplayState(IReadOnlyDictionary<Guid, ReplayedDocumentProtection> Protections, IReadOnlySet<(Guid AuthorityUserId, Guid PinProtectionLineageId)> Blocks);

/// <summary>
/// BL-DOCSEC-01 DS-2a (§5.8): the pure replay of the DS-2a event kinds. Input entries of any stream and order are sorted by the replay order
/// key (recorded authorization revision, stream rank authorization &lt; content &lt; audit, stream revision), a total order because every
/// write of an organization happens under its row lock. Every event is applied idempotently (a registration change only when its
/// registration revision is newer; a re-computation only at the same revisions), so replaying a prefix twice or a sequence with
/// duplicated entries yields the same state. Kinds: <c>SecurityCommandCommitted</c> of the four owner commands (authorization),
/// <c>ContentHeadCommitted</c> with <c>document_protection_established</c> (content), and <c>DocumentPinVerifierRecomputed</c>,
/// <c>DocumentPinUserBlocked</c> and <c>DocumentPinProtectionPurged</c> (audit). Other entries are ignored. No I/O; G14 wires it into recovery.
/// </summary>
public static class DocumentPinReplay
{
    private static readonly string[] OwnerCommandKinds =
    [
        nameof(SecurityCommandKind.ProtectDocument), nameof(SecurityCommandKind.ChangeDocumentPin), nameof(SecurityCommandKind.UnprotectDocument), nameof(SecurityCommandKind.ReadmitDocumentPinUser),
    ];

    /// <summary>The replay order key of one entry (an entry without a recorded authorization revision sorts by its stream position only).</summary>
    public static (long AuthorizationRevision, int StreamRank, long StreamRevision) OrderKey(DocumentPinReplayEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var revision = entry.StreamName == "authorization"
            ? Long(entry.Body, "committed_authorization_revision")
            : Long(entry.Body, "authorization_revision");
        var rank = entry.StreamName switch
        {
            "authorization" => 0,
            "content" => 1,
            _ => 2,
        };
        return (revision ?? 0, rank, entry.StreamRevision);
    }

    public static DocumentPinReplayState Replay(IEnumerable<DocumentPinReplayEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var protections = new Dictionary<Guid, ReplayedDocumentProtection>();
        var blocks = new HashSet<(Guid, Guid)>();
        foreach (var entry in entries.OrderBy(OrderKey))
        {
            switch (entry.StreamName, entry.EventKind)
            {
                case ("authorization", "SecurityCommandCommitted"):
                    ApplyOwnerCommand(entry.Body, protections, blocks);
                    break;
                case ("content", "ContentHeadCommitted"):
                    ApplyEstablished(entry.Body, protections);
                    break;
                case ("audit", "DocumentPinVerifierRecomputed"):
                    ApplyRecomputed(entry.Body, protections);
                    break;
                case ("audit", "DocumentPinUserBlocked"):
                    blocks.Add((Guid(entry.Body, "authority_user_id")!.Value, Guid(entry.Body, "pin_protection_lineage_id")!.Value));
                    break;
                case ("audit", "DocumentPinProtectionPurged"):
                    ApplyPurged(entry.Body, protections, blocks);
                    break;
            }
        }

        return new DocumentPinReplayState(protections, blocks);
    }

    private static void ApplyOwnerCommand(JsonElement body, Dictionary<Guid, ReplayedDocumentProtection> protections, HashSet<(Guid, Guid)> blocks)
    {
        if (Text(body, "command_kind") is not { } kind || !OwnerCommandKinds.Contains(kind) || !body.TryGetProperty("normalized_payload", out var payload))
        {
            return;
        }

        var attachment = Guid(payload, "file_attachment_id")!.Value;
        var revision = Long(payload, "registration_revision")!.Value;
        protections.TryGetValue(attachment, out var current);
        if (current is not null && current.RegistrationRevision >= revision)
        {
            return; // already applied
        }

        var lineage = Guid(payload, "pin_protection_lineage_id");
        var next = new ReplayedDocumentProtection(attachment, Guid(payload, "form_record_id") ?? current?.FormRecordId, Text(payload, "document_security_level")!, Text(payload, "pin_protection_state_name"), lineage,
            revision, Long(payload, "pin_credential_revision")!.Value, current?.PinSecretVerifierBase64, current?.PinHashSaltBase64, current?.PinHashParametersVersion, current?.PinProtectionKeyVersion,
            current?.PinProtectionKeyVersionReference);
        if (payload.TryGetProperty("pin_material", out var material) && material.ValueKind == JsonValueKind.Object)
        {
            next = WithMaterial(next, material);
        }
        else if (payload.TryGetProperty("pin_material_cleared", out var cleared) && cleared.ValueKind == JsonValueKind.True)
        {
            next = next with { PinSecretVerifierBase64 = null, PinHashSaltBase64 = null, PinHashParametersVersion = null, PinProtectionKeyVersion = null, PinProtectionKeyVersionReference = null };
        }

        protections[attachment] = next;
        if (lineage is { } blockedLineage && payload.TryGetProperty("inferred_blocked_authority_user_ids", out var inferred) && inferred.ValueKind == JsonValueKind.Array)
        {
            // AI review m-6: blocks the command recorded for crashed tenth failures before it reset the counts.
            foreach (var blockedUser in inferred.EnumerateArray())
            {
                blocks.Add((blockedUser.GetGuid(), blockedLineage));
            }
        }

        if (kind == nameof(SecurityCommandKind.ReadmitDocumentPinUser) && Guid(payload, "readmitted_authority_user_id") is { } user && lineage is { } readmittedLineage)
        {
            blocks.Remove((user, readmittedLineage));
        }
    }

    private static void ApplyEstablished(JsonElement body, Dictionary<Guid, ReplayedDocumentProtection> protections)
    {
        if (!body.TryGetProperty("document_security_intents_consumed", out var consumed) || consumed.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var record = Guid(body, "form_record_id");
        foreach (var item in consumed.EnumerateArray())
        {
            if (!item.TryGetProperty("document_protection_established", out var established) || established.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var attachment = Guid(item, "file_attachment_id")!.Value;
            var revision = Long(item, "registration_revision") ?? 1;
            if (protections.TryGetValue(attachment, out var current) && current.RegistrationRevision >= revision)
            {
                continue;
            }

            var material = established.GetProperty("pin_material");
            protections[attachment] = WithMaterial(
                new ReplayedDocumentProtection(attachment, record, DocumentSecurityLevels.Protected, Text(established, "pin_protection_state_name") ?? DocumentPinProtectionStates.Active,
                    Guid(material, "pin_protection_lineage_id"), revision, Long(established, "pin_credential_revision")!.Value, null, null, null, null, null),
                material);
        }
    }

    private static void ApplyRecomputed(JsonElement body, Dictionary<Guid, ReplayedDocumentProtection> protections)
    {
        var attachment = Guid(body, "file_attachment_id")!.Value;
        if (protections.TryGetValue(attachment, out var current)
            && current.RegistrationRevision == Long(body, "registration_revision") && current.PinCredentialRevision == Long(body, "pin_credential_revision")
            && body.TryGetProperty("pin_material", out var material) && material.ValueKind == JsonValueKind.Object)
        {
            protections[attachment] = WithMaterial(current, material);
        }
    }

    private static void ApplyPurged(JsonElement body, Dictionary<Guid, ReplayedDocumentProtection> protections, HashSet<(Guid, Guid)> blocks)
    {
        if (body.TryGetProperty("removed_protections", out var removed) && removed.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in removed.EnumerateArray())
            {
                var attachment = Guid(item, "file_attachment_id")!.Value;
                var revision = Long(item, "registration_revision")!.Value;
                protections.TryGetValue(attachment, out var current);
                if (current is not null && current.RegistrationRevision >= revision)
                {
                    continue;
                }

                protections[attachment] = new ReplayedDocumentProtection(attachment, Guid(body, "form_record_id") ?? current?.FormRecordId, DocumentSecurityLevels.Secured, DocumentPinProtectionStates.Removed,
                    Guid(item, "pin_protection_lineage_id"), revision, Long(item, "pin_credential_revision")!.Value, null, null, null, null, null);
            }
        }

        if (body.TryGetProperty("cleared_pin_protection_lineage_ids", out var lineages) && lineages.ValueKind == JsonValueKind.Array)
        {
            var cleared = lineages.EnumerateArray().Select(l => l.GetGuid()).ToHashSet();
            blocks.RemoveWhere(b => cleared.Contains(b.Item2));
        }
    }

    private static ReplayedDocumentProtection WithMaterial(ReplayedDocumentProtection protection, JsonElement material) => protection with
    {
        PinProtectionLineageId = Guid(material, "pin_protection_lineage_id") ?? protection.PinProtectionLineageId,
        PinSecretVerifierBase64 = Text(material, "pin_secret_verifier"),
        PinHashSaltBase64 = Text(material, "pin_hash_salt"),
        PinHashParametersVersion = (int?)Long(material, "pin_hash_parameters_version"),
        PinProtectionKeyVersion = (int?)Long(material, "pin_protection_key_version"),
        PinProtectionKeyVersionReference = Text(material, "pin_protection_key_version_reference"),
    };

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static long? Long(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private static Guid? Guid(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) ? id : null;
}
