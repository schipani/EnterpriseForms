using System.Text.Json;
using AuthorizationAuthority.Contracts.V1;

namespace AuthorizationAuthority.Application.Features.Content;

/// <summary>
/// Phase C16 AC-3: the accepted versions of the <c>ContentHeadCommitted</c> journal body. Archived and replayed bodies of both versions
/// stay valid for ever (the journal is immutable), so every reader that interprets a checkpoint body checks it here first:
/// <list type="bullet">
/// <item><b>Version 1</b> (every body written before C16): no <c>content_checkpoint_body_version</c>, and neither <c>operation_intent</c>
/// nor <c>restored_from_operation_id</c>.</item>
/// <item><b>Version 2</b>: <c>content_checkpoint_body_version</c> = 2 and both fields present; <c>operation_intent</c> null or a known intent;
/// <c>restored_from_operation_id</c> a UUID exactly when the intent is Restore, otherwise null.</item>
/// </list>
/// Any other shape (an unknown version, a version 1 body carrying version 2 fields, an inconsistent restore source) is not a valid
/// checkpoint body.
/// <para>BL-DOCSEC-01 DS-1: a version 2 body may carry the optional <c>document_security_intents_consumed</c> array (written only when the
/// commit consumed a document intent): a non-empty array of objects, each with a UUID intent and attachment id, a known intent kind and
/// level, a boolean <c>registration_created</c> and a <c>registration_revision</c> that is 1 exactly when a registration was created (null
/// otherwise). It never appears on a version 1 body. It is an optional property rather than a version 3, so every existing version 2 reader
/// keeps accepting the body unchanged; the journal stays complete for a future replay (G14).</para>
/// </summary>
public static class ContentCheckpointBodies
{
    public const int LegacyVersion = 1;

    public const int CurrentVersion = 2;

    public const string VersionProperty = "content_checkpoint_body_version";

    public const string IntentProperty = "operation_intent";

    public const string RestoredFromProperty = "restored_from_operation_id";

    /// <summary>BL-DOCSEC-01 DS-1: the optional array of intents a commit consumed (and the registrations it created).</summary>
    public const string DocumentSecurityProperty = "document_security_intents_consumed";

    /// <summary>The body version of a well-formed checkpoint body, or null when the body is not a valid version 1 or version 2 body.</summary>
    public static int? VersionOf(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var hasVersion = body.TryGetProperty(VersionProperty, out var version);
        var hasIntent = body.TryGetProperty(IntentProperty, out var intent);
        var hasSource = body.TryGetProperty(RestoredFromProperty, out var source);
        var hasDocumentSecurity = body.TryGetProperty(DocumentSecurityProperty, out var documentSecurity);
        if (!hasVersion)
        {
            return hasIntent || hasSource || hasDocumentSecurity ? null : LegacyVersion;
        }

        if (hasDocumentSecurity && !DocumentSecurityEntriesValid(documentSecurity))
        {
            return null;
        }

        if (version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out var number) || number != CurrentVersion || !hasIntent || !hasSource)
        {
            return null;
        }

        string? intentName;
        switch (intent.ValueKind)
        {
            case JsonValueKind.Null:
                intentName = null;
                break;
            case JsonValueKind.String when ContentOperationIntents.All.Contains(intent.GetString()!):
                intentName = intent.GetString();
                break;
            default:
                return null;
        }

        var restore = string.Equals(intentName, ContentOperationIntents.Restore, StringComparison.Ordinal);
        return source.ValueKind switch
        {
            JsonValueKind.Null when !restore => CurrentVersion,
            JsonValueKind.String when restore && source.TryGetGuid(out var id) && id != Guid.Empty => CurrentVersion,
            _ => null,
        };
    }

    private static bool DocumentSecurityEntriesValid(JsonElement entries)
    {
        if (entries.ValueKind != JsonValueKind.Array || entries.GetArrayLength() == 0)
        {
            return false;
        }

        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("document_attachment_intent_id", out var intent) || intent.ValueKind != JsonValueKind.String || !intent.TryGetGuid(out _)
                || !entry.TryGetProperty("file_attachment_id", out var file) || file.ValueKind != JsonValueKind.String || !file.TryGetGuid(out _)
                || !entry.TryGetProperty("intent_kind_name", out var kind) || kind.ValueKind != JsonValueKind.String || !DocumentIntentKinds.All.Contains(kind.GetString()!)
                || !entry.TryGetProperty("document_security_level", out var level) || level.ValueKind != JsonValueKind.String || !DocumentSecurityLevels.IsKnown(level.GetString())
                || !entry.TryGetProperty("registration_created", out var created) || created.ValueKind is not (JsonValueKind.True or JsonValueKind.False)
                || !entry.TryGetProperty("registration_revision", out var revision))
            {
                return false;
            }

            var revisionValid = created.ValueKind == JsonValueKind.True
                ? revision.ValueKind == JsonValueKind.Number && revision.TryGetInt64(out var number) && number == 1
                : revision.ValueKind == JsonValueKind.Null;
            if (!revisionValid)
            {
                return false;
            }

            // BL-DOCSEC-01 DS-2a: a Protected registration created by the commit carries its established protection (verifier material,
            // never a PIN); nothing else may carry one.
            var isProtected = string.Equals(level.GetString(), DocumentSecurityLevels.Protected, StringComparison.Ordinal);
            var hasEstablished = entry.TryGetProperty(EstablishedProperty, out var established);
            if (hasEstablished != (isProtected && created.ValueKind == JsonValueKind.True) || (hasEstablished && !EstablishedValid(established)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>BL-DOCSEC-01 DS-2a: the optional protection body of one consumed-intent entry.</summary>
    public const string EstablishedProperty = "document_protection_established";

    private static bool EstablishedValid(JsonElement established) =>
        established.ValueKind == JsonValueKind.Object
        && established.TryGetProperty("pin_material", out var material) && material.ValueKind == JsonValueKind.Object
        && material.TryGetProperty("pin_protection_lineage_id", out var lineage) && lineage.ValueKind == JsonValueKind.String && lineage.TryGetGuid(out var lineageId) && lineageId != Guid.Empty
        && material.TryGetProperty("pin_secret_verifier", out var verifier) && verifier.ValueKind == JsonValueKind.String
        && material.TryGetProperty("pin_hash_salt", out var salt) && salt.ValueKind == JsonValueKind.String
        && !material.TryGetProperty("document_pin", out _)
        && established.TryGetProperty("pin_credential_revision", out var revision) && revision.ValueKind == JsonValueKind.Number && revision.TryGetInt64(out var number) && number >= 1;
}
