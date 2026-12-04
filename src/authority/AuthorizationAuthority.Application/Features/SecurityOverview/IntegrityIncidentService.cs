using System.Text.Json;
using System.Text.RegularExpressions;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Audit;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Journal;

namespace AuthorizationAuthority.Application.Features.SecurityOverview;

/// <summary>
/// Phase C16 (SD-1): the Authority side of security incident investigation.
/// <list type="bullet">
/// <item><b>Query</b> (read-only, <c>view_security_incidents</c>): the organization's <c>IntegrityVerificationFailed</c> content-journal
/// entries, so the business triage copy can be cross-checked against the hash-chained, archived journal and census detections (made
/// without a business request) become visible. Record identifiers are returned to the business, which discloses them only for records
/// the viewer may discover.</item>
/// <item><b>RecordIncidentDisposition</b> (<c>administer_security</c>): one audit-journal entry per investigation change (status,
/// investigator, SHA-256 of the resolution text, business incident revision, actor), so the investigation history is tamper-evident
/// independently of business PostgreSQL. It changes no authorization or content state and never lifts a record quarantine.</item>
/// <item><b>Dispositions</b> (read-only, <c>view_security_incidents</c>): the journaled dispositions of one incident.</item>
/// </list>
/// No note text, resolution text or record content ever reaches the Authority.
/// </summary>
public sealed partial class IntegrityIncidentService(IAuthorityStore store, IOrganizationPermissionCheck permissions, TimeProvider clock)
{
    public const string IntegrityFailureEventKind = "IntegrityVerificationFailed";

    public const string DispositionEventKind = "SecurityIncidentDispositionRecorded";

    public const int MaximumPageSize = 50;

    public const int DispositionLimit = 100;

    /// <summary>The business triage statuses (SecurityIncidentStatuses); Resolved and FalsePositive close an incident.</summary>
    public static readonly IReadOnlyList<string> IncidentStatuses = ["Open", "Investigating", "Resolved", "FalsePositive"];

    [GeneratedRegex("^[0-9a-f]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex DigestPattern();

    public async Task<IntegrityIncidentPage> QueryAsync(VerifiedActor actor, IntegrityIncidentQueryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (request is null || request.OrganizationId == Guid.Empty || request.CorrelationId == Guid.Empty || request.PageSize is < 1 or > MaximumPageSize || request.BeforeStreamRevision is <= 0)
        {
            throw AuthorityException.Invalid("integrity incidents: organization, correlation id, page_size 1..50 and a positive before_stream_revision are required");
        }

        await RequireAsync(actor, request.OrganizationId, RequestedAction.ViewSecurityIncidents, request.CorrelationId, cancellationToken).ConfigureAwait(false);
        await using var snapshot = await store.BeginReadOnlySnapshotScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await snapshot.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        var incidents = Incidents(snapshot);
        var rows = await incidents.GetJournalEntriesOfKindAsync(state.OrganizationId, JournalStreamNames.Content, IntegrityFailureEventKind, request.BeforeStreamRevision, request.PageSize + 1, cancellationToken).ConfigureAwait(false);
        var tally = await incidents.CountJournalEntriesOfKindAsync(state.OrganizationId, JournalStreamNames.Content, IntegrityFailureEventKind, cancellationToken).ConfigureAwait(false);
        var page = rows.Where(r => r.OrganizationId == state.OrganizationId && r.JournalStreamName == JournalStreamNames.Content && r.JournalEventKind == IntegrityFailureEventKind)
            .Take(request.PageSize).ToList();
        var items = page.Select(Incident).Where(i => i is not null).Select(i => i!).ToList();
        var next = rows.Count > request.PageSize && page.Count > 0 ? page[^1].JournalStreamRevision : (long?)null;
        return new IntegrityIncidentPage(state.OrganizationId, items, next, tally.EntryCount, state.ContentIntegrityRevision, request.CorrelationId);
    }

    public async Task<IncidentDispositionRecorded> RecordDispositionAsync(VerifiedActor actor, RecordIncidentDispositionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ValidateDisposition(request);
        await RequireAsync(actor, request.OrganizationId, RequestedAction.AdministerSecurity, request.CorrelationId, cancellationToken).ConfigureAwait(false);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var entry = AuditJournal.Append(scope, state, DispositionEventKind, new IncidentDispositionBody(
            request.SecurityIncidentId,
            request.IncidentStatusName,
            request.AssignedToUserId,
            request.ResolutionExplanationDigestHex,
            request.IncidentRevision,
            bound.AuthorityUserId,
            bound.Binding.IdentityBindingId,
            request.CorrelationId,
            request.SecurityIncidentNoteId,
            request.InvestigationNoteDigestHex), clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new IncidentDispositionRecorded(state.OrganizationId, request.SecurityIncidentId, entry.JournalStreamRevision, Convert.ToHexStringLower(entry.JournalEventDigest), request.CorrelationId);
    }

    public async Task<IncidentDispositionHistory> DispositionsAsync(VerifiedActor actor, IncidentDispositionQueryRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (request is null || request.OrganizationId == Guid.Empty || request.CorrelationId == Guid.Empty || request.SecurityIncidentId == Guid.Empty)
        {
            throw AuthorityException.Invalid("incident dispositions: organization, correlation id and incident id are required");
        }

        await RequireAsync(actor, request.OrganizationId, RequestedAction.ViewSecurityIncidents, request.CorrelationId, cancellationToken).ConfigureAwait(false);
        await using var snapshot = await store.BeginReadOnlySnapshotScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await snapshot.ReadOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false) ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false);
        var rows = await Incidents(snapshot).GetIncidentDispositionEntriesAsync(state.OrganizationId, DispositionEventKind, request.SecurityIncidentId, DispositionLimit, cancellationToken).ConfigureAwait(false);
        var items = rows.Where(r => r.OrganizationId == state.OrganizationId && r.JournalStreamName == JournalStreamNames.Audit && r.JournalEventKind == DispositionEventKind)
            .Select(r => Disposition(r, request.SecurityIncidentId)).Where(d => d is not null).Select(d => d!)
            .OrderByDescending(d => d.JournalStreamRevision).ToList();
        return new IncidentDispositionHistory(state.OrganizationId, request.SecurityIncidentId, items, request.CorrelationId);
    }

    public static void ValidateDisposition(RecordIncidentDispositionRequest? request)
    {
        if (request is null || request.OrganizationId == Guid.Empty || request.CorrelationId == Guid.Empty || request.SecurityIncidentId == Guid.Empty || request.IncidentRevision < 1
            || request.IncidentStatusName is null || !IncidentStatuses.Contains(request.IncidentStatusName, StringComparer.Ordinal) || request.AssignedToUserId == Guid.Empty)
        {
            throw AuthorityException.Invalid("incident disposition: organization, correlation id, incident id, a known status and a positive incident revision are required");
        }

        var closed = request.IncidentStatusName is "Resolved" or "FalsePositive";
        if (request.ResolutionExplanationDigestHex is { } digest && (!closed || !DigestPattern().IsMatch(digest)))
        {
            throw AuthorityException.Invalid("incident disposition: only a closing status carries a resolution digest, the 64-character lower-case hex SHA-256 of its resolution text");
        }

        // C16-AIR-13: an investigation note is journaled as its id and the SHA-256 of its text (never the text), both or neither.
        if ((request.SecurityIncidentNoteId is null) != (request.InvestigationNoteDigestHex is null) || request.SecurityIncidentNoteId == Guid.Empty
            || (request.InvestigationNoteDigestHex is { } note && !DigestPattern().IsMatch(note)))
        {
            throw AuthorityException.Invalid("incident disposition: a note entry carries the note id and the 64-character lower-case hex SHA-256 of its text");
        }
    }

    private async Task RequireAsync(VerifiedActor actor, Guid organizationId, RequestedAction action, Guid correlationId, CancellationToken cancellationToken)
    {
        var decision = await permissions.CheckAsync(actor, new PermissionCheckRequest(organizationId, new ResourceRef(ResourceKind.Organization, organizationId), action), correlationId, cancellationToken).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            throw new AuthorityException(AuthorityErrorCodes.Forbidden, 403, false, action == RequestedAction.AdministerSecurity
                ? "incident dispositions are recorded by Security Administrators"
                : "security incidents are available to Security Administrators and Security Auditors");
        }
    }

    private static IIntegrityIncidentScope Incidents(IAuthorityScope scope) =>
        scope as IIntegrityIncidentScope ?? throw new AuthorityException(AuthorityErrorCodes.AuthorityNotReady, 503, true, "the store cannot read integrity incidents");

    /// <summary>Maps one content-journal incident body (user, verifier or workload observation); a malformed body is skipped, never guessed.</summary>
    public static IntegrityJournalIncident? Incident(SecurityJournalEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (Body(entry.JournalEventBodyJson) is not { } body || body.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var record = Id(body, "form_record_id");
        var revision = Long(body, "committed_content_revision");
        var code = Text(body, "failure_reason_code");
        if (record is null || revision is null || code is null)
        {
            return null;
        }

        var user = Id(body, "observed_by_user_id");
        var workload = Text(body, "observed_by_workload_name");
        return new IntegrityJournalIncident(record.Value, revision.Value, code, user is null && workload is not null ? IntegrityIncidentObserverKinds.Workload : IntegrityIncidentObserverKinds.User,
            user, user is null ? workload : null, Id(body, "correlation_id"), entry.JournalStreamName, entry.JournalStreamRevision, Convert.ToHexStringLower(entry.JournalEventDigest),
            entry.ArchiveDeliveryState, entry.JournalCreatedOn);
    }

    /// <summary>Maps one disposition body; it must name <paramref name="securityIncidentId"/> (the SQL filter is re-checked here).</summary>
    public static IncidentDispositionEntry? Disposition(SecurityJournalEntry entry, Guid securityIncidentId)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (Body(entry.JournalEventBodyJson) is not { } body || body.ValueKind != JsonValueKind.Object || Id(body, "security_incident_id") != securityIncidentId)
        {
            return null;
        }

        var status = Text(body, "incident_status_name");
        var revision = Long(body, "incident_revision");
        var actor = Id(body, "actor_authority_user_id");
        if (status is null || revision is null || actor is null)
        {
            return null;
        }

        var digest = Text(body, "resolution_explanation_digest_hex");
        return new IncidentDispositionEntry(entry.JournalStreamRevision, entry.JournalCreatedOn, status, Id(body, "assigned_to_user_id"), digest is not null, digest, revision.Value, actor.Value,
            Convert.ToHexStringLower(entry.JournalEventDigest), entry.ArchiveDeliveryState, Id(body, "security_incident_note_id"), Text(body, "investigation_note_digest_hex"));
    }

    private static JsonElement? Body(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("body", out var body) ? body.Clone() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static Guid? Id(JsonElement body, string name) =>
        body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && Guid.TryParseExact(value.GetString(), "D", out var id) ? id : null;

    private static long? Long(JsonElement body, string name) =>
        body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private static string? Text(JsonElement body, string name) =>
        body.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>The journaled disposition (snake_case through the canonical journal serializer). No free text.</summary>
    private sealed record IncidentDispositionBody(
        Guid SecurityIncidentId,
        string IncidentStatusName,
        Guid? AssignedToUserId,
        string? ResolutionExplanationDigestHex,
        long IncidentRevision,
        Guid ActorAuthorityUserId,
        Guid ActorIdentityBindingId,
        Guid CorrelationId,
        Guid? SecurityIncidentNoteId = null,
        string? InvestigationNoteDigestHex = null);
}
