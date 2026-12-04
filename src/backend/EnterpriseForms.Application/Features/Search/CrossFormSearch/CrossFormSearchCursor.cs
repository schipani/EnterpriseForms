using System.Globalization;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Search.FieldSearch;

namespace EnterpriseForms.Application.Features.Search.CrossFormSearch;

/// <summary>One verified match of a search across forms: the My Records row facts and the form it belongs to.</summary>
public sealed record CrossFormSearchMatch(Guid FormDefinitionId, FieldSearchMatch Match);

/// <summary>
/// Phase C16 — the result of one search across forms, carried between pages as an opaque, expiring token (same protector as the
/// single-form cursor, distinct kind and prefix <c>x.</c>). It is bound to the organization, the user, every Authority catalogue
/// snapshot the result was verified at and their common authorization revision. Each page re-validates every snapshot: any change of
/// authorization or of a record in scope invalidates the whole result (409 <c>SEARCH_SNAPSHOT_CHANGED</c>); nothing is re-evaluated.
/// </summary>
public sealed record CrossFormSearchCursor(Guid OrganizationId, Guid UserId, IReadOnlyList<Guid> SearchCatalogueSnapshotIds, long AuthorizationRevision, string RequestDigest, int PageSize,
    DateTimeOffset ExpiresOn, string ScopeStatement, string ScopeStatementCode, long ScopeRecordCount, long PendingCreationCount, int SearchedFormCount, IReadOnlyList<CrossFormSearchMatch> Matches)
{
    public const string TokenPrefix = "x.";

    private const string Kind = "cross-form-search";

    private const int Version = 1;

    public static bool IsCrossFormToken(string? token) => token is not null && token.StartsWith(TokenPrefix, StringComparison.Ordinal);

    public string Encode(IOpaqueCursorProtector protector, int offset, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(protector);
        var forms = Matches.Select(m => m.FormDefinitionId).Distinct().ToList();
        var payload = new Payload(Kind, Version, OrganizationId, UserId, SearchCatalogueSnapshotIds, AuthorizationRevision, RequestDigest, PageSize, ExpiresOn, ScopeStatement, ScopeStatementCode,
            ScopeRecordCount, PendingCreationCount, SearchedFormCount, forms, Pack(Matches, forms));
        var lifetime = ExpiresOn - now;
        return TokenPrefix + offset.ToString(CultureInfo.InvariantCulture) + "." + protector.Protect(JsonSerializer.Serialize(payload), lifetime > TimeSpan.Zero ? lifetime : TimeSpan.FromSeconds(1));
    }

    /// <summary>Decodes a client token for this caller, or throws the typed refusal (never a widened or foreign result).</summary>
    public static (CrossFormSearchCursor Cursor, int Offset) Decode(IOpaqueCursorProtector protector, string? token, RequestContext context, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(protector);
        ArgumentNullException.ThrowIfNull(context);
        var body = IsCrossFormToken(token) ? token![TokenPrefix.Length..] : null;
        var dot = body?.IndexOf('.', StringComparison.Ordinal) ?? -1;
        if (body is null || token!.Length > FieldSearchCursor.MaximumTokenLength || dot < 1 || !int.TryParse(body.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out var offset))
        {
            throw SearchException.RequestInvalid("this result page is not valid; run the search again", ErrorReason.Of("RESULT_PAGE_INVALID"));
        }

        Payload? payload = null;
        if (protector.Unprotect(body[(dot + 1)..]) is { } json)
        {
            try
            {
                payload = JsonSerializer.Deserialize<Payload>(json);
            }
            catch (JsonException)
            {
                payload = null;
            }
        }

        if (payload is null || payload.K != Kind || payload.V != Version || payload.O != context.OrganizationId || payload.U != context.LocalUserId || payload.X <= now || payload.S is null || payload.F is null)
        {
            throw SearchException.SnapshotChanged();
        }

        var matches = Unpack(payload.M, payload.F);
        if (offset > matches.Count)
        {
            throw SearchException.RequestInvalid("this result page is not valid; run the search again", ErrorReason.Of("RESULT_PAGE_INVALID"));
        }

        return (new CrossFormSearchCursor(payload.O, payload.U, payload.S, payload.R, payload.D, payload.P, payload.X, payload.T, payload.SC, payload.SN, payload.SP, payload.SF, matches), offset);
    }

    private static readonly string[] Statuses = ["Draft", "Submitted", "Archived", "Deleted"];

    private static string Pack(IReadOnlyList<CrossFormSearchMatch> matches, List<Guid> forms)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            writer.Write(matches.Count);
            foreach (var (formId, m) in matches)
            {
                writer.Write((ushort)forms.IndexOf(formId));
                writer.Write(m.FormRecordId.ToByteArray());
                writer.Write(m.CreatedOn.UtcTicks);
                writer.Write(m.ModifiedOn.UtcTicks);
                var status = Array.IndexOf(Statuses, m.RecordStatus);
                writer.Write((byte)(status < 0 ? 255 : status));
                if (status < 0)
                {
                    writer.Write(m.RecordStatus);
                }

                writer.Write(m.CreatedByUserId.ToByteArray());
                writer.Write((m.ParentFormRecordId ?? Guid.Empty).ToByteArray());
            }
        }

        return Convert.ToBase64String(stream.ToArray());
    }

    private static List<CrossFormSearchMatch> Unpack(string packed, IReadOnlyList<Guid> forms)
    {
        try
        {
            using var reader = new BinaryReader(new MemoryStream(Convert.FromBase64String(packed)));
            var count = reader.ReadInt32();
            if (count is < 0 or > FieldSearchLimits.ApprovedMaximumEligibleRecords)
            {
                throw SearchException.SnapshotChanged();
            }

            var matches = new List<CrossFormSearchMatch>(count);
            for (var i = 0; i < count; i++)
            {
                var form = forms[reader.ReadUInt16()];
                var id = new Guid(reader.ReadBytes(16));
                var created = new DateTimeOffset(reader.ReadInt64(), TimeSpan.Zero);
                var modified = new DateTimeOffset(reader.ReadInt64(), TimeSpan.Zero);
                var code = reader.ReadByte();
                var status = code == 255 ? reader.ReadString() : Statuses[code];
                var creator = new Guid(reader.ReadBytes(16));
                var parent = new Guid(reader.ReadBytes(16));
                matches.Add(new CrossFormSearchMatch(form, new FieldSearchMatch(id, created, modified, status, creator, parent == Guid.Empty ? null : parent)));
            }

            return matches;
        }
        catch (Exception ex) when (ex is FormatException or EndOfStreamException or IndexOutOfRangeException or ArgumentException)
        {
            throw SearchException.SnapshotChanged();
        }
    }

    /// <summary>K kind, V version, O organization, U user, S snapshots, R revision, D request digest, P page size, X expiry, T statement, SC/SN/SP/SF statement code and counts, F forms, M matches.</summary>
    private sealed record Payload(string K, int V, Guid O, Guid U, IReadOnlyList<Guid> S, long R, string D, int P, DateTimeOffset X, string T, string SC, long SN, long SP, int SF, IReadOnlyList<Guid> F, string M);
}
