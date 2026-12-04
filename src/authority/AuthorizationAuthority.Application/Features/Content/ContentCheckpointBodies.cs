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
/// </summary>
public static class ContentCheckpointBodies
{
    public const int LegacyVersion = 1;

    public const int CurrentVersion = 2;

    public const string VersionProperty = "content_checkpoint_body_version";

    public const string IntentProperty = "operation_intent";

    public const string RestoredFromProperty = "restored_from_operation_id";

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
        if (!hasVersion)
        {
            return hasIntent || hasSource ? null : LegacyVersion;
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
}
