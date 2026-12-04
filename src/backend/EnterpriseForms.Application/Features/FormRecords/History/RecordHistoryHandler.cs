using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Application.Features.FormRecords.Ports;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.FormRecords.ListRecords;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;

namespace EnterpriseForms.Application.Features.FormRecords.History;

/// <summary>
/// Phase C6 M2 — trusted record history (architecture §3, AC-1).
/// <list type="bullet">
/// <item><b>Which versions exist</b>, their revision, accepted time, actor and the protection-migration attribution come only
/// from the Authorization Authority (AC-1), which lists them only to a person who may read the whole record now.</item>
/// <item><b>Opening a version</b> resolves its operation from AC-1 (never from business rows) and verifies the exact rows of
/// that operation against the manifest the Authority accepted for it; anything missing, extra or altered fails closed and,
/// as today (AC-4), the Authority quarantines the record.</item>
/// <item><b>Action labels</b> are established by the Authority only for the first revision (created) and protection migrations;
/// otherwise they come from the local activity log (an unverified projection) and are marked as such, and only when the logged
/// actor matches the Authority's actor. Phase C16 AC-3: when the Authority recorded the operation's intent, the label comes from it
/// (source <c>RecordedIntent</c>: an application statement kept in the Authority's journal; a restore's source version is
/// Authority-validated) and the local activity log is no longer needed for that version.</item>
/// </list>
/// Field-share readers, contributors, revoked users and former owners get the same 404 as for a missing record (V1: history
/// needs full read now, so a value someone may no longer read never reaches them through history).
/// </summary>
public sealed class RecordHistoryHandler(VerifiedRecordReader reader, IBusinessStore store, IAuthorizationAuthorityClient authority, TimeProvider clock)
{
    public const int DefaultPageSize = 50;

    public const int MaximumPageSize = 100;

    /// <summary>Upper bound of local activity events read to label one page of versions (labels are optional; missing means "not recorded").</summary>
    public const int MaximumAuditEventsForLabels = 2_000;

    public static class ActionSources
    {
        public const string Authority = "Authority";
        public const string ActivityLog = "ActivityLog";

        /// <summary>Phase C16 AC-3: the intent the application stated at Prepare, recorded in the Authority's journal (restore source Authority-validated).</summary>
        public const string RecordedIntent = "RecordedIntent";
        public const string None = "None";
    }

    /// <summary>
    /// C14 (design §3.3): stable change kinds of a version row; the client renders them from its catalogs (with
    /// <c>restoredFromVersion</c> for <see cref="Restored"/>). <c>ActionLabel</c> stays, in English, until the client has moved.
    /// </summary>
    public static class ChangeKinds
    {
        public const string Created = "Created";
        public const string ProtectionUpdated = "ProtectionUpdated";
        public const string Edited = "Edited";
        public const string SharedEdited = "SharedEdited";
        public const string Submitted = "Submitted";
        public const string Reopened = "Reopened";
        public const string Archived = "Archived";
        public const string Unarchived = "Unarchived";
        public const string DocumentAdded = "DocumentAdded";
        public const string DocumentRemoved = "DocumentRemoved";
        public const string Restored = "Restored";

        public static IReadOnlyList<string> All { get; } = [Created, ProtectionUpdated, Edited, SharedEdited, Submitted, Reopened, Archived, Unarchived, DocumentAdded, DocumentRemoved, Restored];
    }

    /// <summary>C14: where a version row's actor display name comes from (the client renders the two non-directory kinds).</summary>
    public static class ActorNameKinds
    {
        public const string Directory = "Directory";
        public const string UnknownUser = "UnknownUser";
        public const string ProtectionMigrationSystem = "ProtectionMigrationSystem";

        public static IReadOnlyList<string> All { get; } = [Directory, UnknownUser, ProtectionMigrationSystem];
    }

    /// <summary>The change kind of each local activity action that changes content.</summary>
    public static readonly IReadOnlyDictionary<string, string> LocalChangeKinds = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [AuditActions.RecordUpdated] = ChangeKinds.Edited,
        [AuditActions.RecordSubmitted] = ChangeKinds.Submitted,
        [AuditActions.RecordReopened] = ChangeKinds.Reopened,
        [AuditActions.RecordArchived] = ChangeKinds.Archived,
        [AuditActions.RecordUnarchived] = ChangeKinds.Unarchived,
        [AuditActions.DocumentReady] = ChangeKinds.DocumentAdded,
        [AuditActions.DocumentRemoved] = ChangeKinds.DocumentRemoved,
        [AuditActions.RecordVersionRestored] = ChangeKinds.Restored,
    };

    public async Task<RecordVersionListResponse> ListAsync(RequestContext context, Guid formRecordId, long? afterRevision, int? pageSize, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (afterRevision is < 0)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "after must be zero or a positive version number") { Reason = ErrorReason.Of("AFTER_REVISION_INVALID") };
        }

        var page = await authority.GetContentHistoryAsync(context.ToDelegatedUser(), context.OrganizationId, formRecordId, afterRevision, Math.Clamp(pageSize ?? DefaultPageSize, 1, MaximumPageSize), cancellationToken).ConfigureAwait(false);
        var (names, labels, restoredFrom, sharedEdits) = await DescribeAsync(context, formRecordId, cancellationToken).ConfigureAwait(false);
        var imported = await ImportedProvenanceAsync(context, formRecordId, names, cancellationToken).ConfigureAwait(false);
        return new RecordVersionListResponse(formRecordId, page.CurrentContentRevision, page.Entries.Select(e => WithProvenance(ToItem(e, names, labels, restoredFrom, sharedEdits), imported)).ToList(), page.NextAfterRevision, page.AuthorizationRevision);
    }

    /// <summary>
    /// Phase C17 (review C17-m13): the imported-provenance markers of the record by content revision (a projection of what the import recorded;
    /// it never changes the Authority's facts of the version). Only for a record the caller may already read (the history read is checked first).
    /// </summary>
    private async Task<IReadOnlyDictionary<long, RecordVersionImportProvenanceResponse>> ImportedProvenanceAsync(RequestContext context, Guid formRecordId, IReadOnlyDictionary<Guid, string> names, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var rows = await scope.GetImportedRecordRevisionsAsync(context.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
        return rows.GroupBy(r => r.ContentRevision).ToDictionary(g => g.Key, g =>
        {
            var row = g.First();
            return new RecordVersionImportProvenanceResponse(row.MigrationImportJobId, row.SourceOrganizationId, row.SourceContentRevision, row.SourceActorKindName, row.SourceAcceptedOn,
                row.MappedActorUserId, row.MappedActorUserId is { } mapped ? names.GetValueOrDefault(mapped) : null);
        });
    }

    private static RecordVersionItemResponse WithProvenance(RecordVersionItemResponse item, IReadOnlyDictionary<long, RecordVersionImportProvenanceResponse> imported) =>
        imported.TryGetValue(item.ContentRevision, out var provenance) ? item with { ImportedProvenance = provenance } : item;

    public async Task<RecordVersionViewResponse> ViewAsync(RequestContext context, Guid formRecordId, long contentRevision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (contentRevision < 1)
        {
            throw new BusinessException("VERSION_NOT_FOUND", 404, "this version does not exist");
        }

        // The operation of the requested revision comes from the Authority's accepted history (which also re-checks full read).
        var page = await authority.GetContentHistoryAsync(context.ToDelegatedUser(), context.OrganizationId, formRecordId, contentRevision - 1, 1, cancellationToken).ConfigureAwait(false);
        var entry = page.Entries.FirstOrDefault(e => e.ContentRevision == contentRevision)
                    ?? throw new BusinessException("VERSION_NOT_FOUND", 404, "this version does not exist");
        if (!entry.VerifiableNow)
        {
            throw new BusinessException("HISTORIC_VERSION_UNVERIFIABLE", 503, "this version can't be verified with the keys that are accepted now");
        }

        var verified = await reader.ReadHistoricAsync(context, formRecordId, entry.CommittedOperationId, cancellationToken).ConfigureAwait(false);
        if (!verified.IsComplete || verified.Verification.CommittedContentRevision != entry.ContentRevision || verified.Verification.CommittedOperationId != entry.CommittedOperationId)
        {
            // Defensive: the Authority verified something other than the revision AC-1 named. Release nothing.
            throw new BusinessException("INTEGRITY_VERIFICATION_FAILED", 423, "the verified revision does not match the requested version");
        }

        var (names, labels, restoredFrom, sharedEdits) = await DescribeAsync(context, formRecordId, cancellationToken).ConfigureAwait(false);
        RecordProjectionSummaryResponse summary;
        LocalizedFormName? localizedName;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            var row = await scope.FindFormRecordAsync(context.OrganizationId, formRecordId, cancellationToken).ConfigureAwait(false);
            localizedName = (await FormNameLocalization.LoadAsync(scope, context.OrganizationId, [verified.Definition.FormDefinitionId], cancellationToken).ConfigureAwait(false)).GetValueOrDefault(verified.Definition.FormDefinitionId);
            summary = new RecordProjectionSummaryResponse(RecordListQuery.ReferenceFor(formRecordId), row?.CreatedOn, row?.ModifiedOn, names.GetValueOrDefault(verified.Header.CreatedByUserId), verified.Header.CreatedByUserId == context.LocalUserId);
            AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.RecordVersionViewed, "earlier record version opened (verified, read-only)", formRecordId, verified.Definition.FormDefinitionId,
                metadata: new { viewedContentRevision = entry.ContentRevision, operationId = entry.CommittedOperationId, currentContentRevision = page.CurrentContentRevision });
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        // Values are formatted (and protected values decrypted) only now, after verification and for a full reader; a key that is
        // unavailable fails the whole request rather than showing part of the version.
        var record = await verified.ToRecordResponseAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
        var options = verified.Options.GroupBy(o => o.FieldDefinitionId).ToDictionary(g => g.Key, g => g.Select(o => new FieldOptionResponse(o.FieldOptionId, o.OptionKey, o.OptionDisplayText, o.OptionSortOrder, o.IsActive)).ToList());
        var fields = verified.Fields
            .Select(f => new FieldDefinitionResponse(f.FieldDefinitionId, f.FieldKey, f.FieldDisplayName, f.FieldDescription, f.FieldDataType, f.FieldClassification, f.LifecycleStatus, options.GetValueOrDefault(f.FieldDefinitionId, []), f.FieldDefinitionRevision, f.FieldProtectionMode, f.ProtectionPolicyRevision, f.OptionSelectionMode, GroupDefinitionId: f.GroupDefinitionId))
            .ToList();
        // Phase C16 (C16-AIR-02): document versions whose ciphertext an approved purge disposed, as the Authority recorded them.
        var disposedVersions = (verified.Verification.RetentionDisposedAttachmentVersions ?? []).Select(d => (d.FileAttachmentId, d.AttachmentVersionNumber)).ToHashSet();

        var documents = verified.AuthorizedAttachments
            .OrderBy(a => a.UploadedOn)
            .Select(a => new DocumentSummaryResponse(a.FileAttachmentId, a.FieldDefinitionId, a.OriginalFileName, a.VersionNumber, a.DetectedContentType, a.PlaintextSizeBytes, a.ScanVerdict, "Ready", a.UploadedOn, a.UploadedByUserId, true)
            {
                IsDisposedByRetention = disposedVersions.Contains((a.FileAttachmentId, a.VersionNumber)),
            })
            .ToList();
        var version = verified.LayoutVersion;
        var projection = new RecordProjectionResponse(
            record,
            verified.Definition.FormDefinitionName,
            new FormVersionResponse(version.FormVersionId, version.VersionNumber, version.LayoutSchemaVersion, FormLayoutCodec.SerializePresentation(verified.Layout), version.ChangeReason, version.RestoredFromFormVersionId, version.PublishedOn, version.PublishedByUserId),
            fields,
            documents,
            [], // related (child) records have their own versions and are not part of this one
            new RecordPermissionsResponse(true, false, false, false, true),
            verified.Header.ParentFormRecordId,
            verified.Header.FormRelationshipDefinitionId,
            string.Empty, // read-only: no edit precondition is ever issued for an earlier version
            summary,
            null,
            new RecordLifecycleStateResponse(verified.Header.RecordStatus, verified.Header.SubmittedOn, [], false))
        {
            FormNameSourceLanguage = localizedName?.SourceLanguage,
            FormNameTranslations = localizedName?.Translations,
        };
        var importedProvenance = await ImportedProvenanceAsync(context, formRecordId, names, cancellationToken).ConfigureAwait(false);
        return new RecordVersionViewResponse(WithProvenance(ToItem(entry, names, labels, restoredFrom, sharedEdits), importedProvenance), projection, page.CurrentContentRevision)
        {
            RetentionDisposedValueCount = verified.Verification.RetentionDisposedItems?.Count ?? 0, // Phase C16 (DR-C7-4)
        };
    }

    private async Task<(Dictionary<Guid, string> Names, Dictionary<long, (string Action, Guid? Actor, string Description)> Labels, Dictionary<long, long> RestoredFrom, HashSet<long> SharedEdits)> DescribeAsync(RequestContext context, Guid formRecordId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var names = (await scope.GetUsersAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false)).ToDictionary(u => u.UserId, u => u.DisplayName);
        var events = await scope.GetRecordAuditEventsAsync(context.OrganizationId, formRecordId, MaximumAuditEventsForLabels, cancellationToken).ConfigureAwait(false);
        var labels = new Dictionary<long, (string, Guid?, string)>();
        var restoredFrom = new Dictionary<long, long>(); // C14: source version of each restore, from the metadata (never the text)
        var sharedEdits = new HashSet<long>(); // C14: edits flagged sharedEdit in the metadata
        foreach (var audit in events.Where(e => e.FormRecordId == formRecordId && string.Equals(e.EventOutcome, "Success", StringComparison.Ordinal) && LocalLabels.ContainsKey(e.EventAction)))
        {
            if (ContentRevisionOf(audit.EventMetadataJson) is { } revision)
            {
                // A restore names its source version in the label (still from the activity log, marked as such).
                var source = audit.EventAction == AuditActions.RecordVersionRestored ? ContentRevisionOf(audit.EventMetadataJson, "sourceContentRevision") : null;
                var description = source is { } sourceRevision
                    ? "Restored version " + sourceRevision.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : audit.EventDescription;
                if (labels.TryAdd(revision, (audit.EventAction, audit.ActorUserId, description)))
                {
                    if (source is { } restored)
                    {
                        restoredFrom[revision] = restored;
                    }

                    if (audit.EventAction == AuditActions.RecordUpdated && FlagOf(audit.EventMetadataJson, "sharedEdit"))
                    {
                        sharedEdits.Add(revision);
                    }
                }
            }
        }

        return (names, labels, restoredFrom, sharedEdits);
    }

    /// <summary>Phase C16 AC-3: the change kind of each Authority-recorded operation intent.</summary>
    public static readonly IReadOnlyDictionary<string, string> IntentChangeKinds = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Edit"] = ChangeKinds.Edited,
        ["Submit"] = ChangeKinds.Submitted,
        ["Reopen"] = ChangeKinds.Reopened,
        ["Archive"] = ChangeKinds.Archived,
        ["Unarchive"] = ChangeKinds.Unarchived,
        ["Restore"] = ChangeKinds.Restored,
    };

    /// <summary>Phase C16 AC-3: deprecated English labels of the recorded intents (the client renders <c>changeKind</c>).</summary>
    private static readonly Dictionary<string, string> IntentLabels = new(StringComparer.Ordinal)
    {
        ["Edit"] = "Edited",
        ["Submit"] = "Submitted",
        ["Reopen"] = "Reopened",
        ["Archive"] = "Archived",
        ["Unarchive"] = "Unarchived",
        ["Restore"] = "Restored an earlier version",
    };

    /// <summary>Local activity actions that change content, with the label shown (marked as coming from the activity log).</summary>
    public static readonly IReadOnlyDictionary<string, string> LocalLabels = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [AuditActions.RecordUpdated] = "Edited",
        [AuditActions.RecordSubmitted] = "Submitted",
        [AuditActions.RecordReopened] = "Reopened",
        [AuditActions.RecordArchived] = "Archived",
        [AuditActions.RecordUnarchived] = "Unarchived",
        [AuditActions.DocumentReady] = "Document added",
        [AuditActions.DocumentRemoved] = "Document removed",
        [AuditActions.RecordVersionRestored] = "Restored an earlier version",
    };

    /// <summary>
    /// Builds one version row. Actor, time, revision and current marker are Authority facts. The action is an Authority fact
    /// for the first revision ("Created") and a protection migration; otherwise it is the local activity label for the same
    /// revision, used only when the logged actor is the Authority's actor, and reported with source <c>ActivityLog</c>.
    /// </summary>
    public static RecordVersionItemResponse ToItem(ContentHistoryEntry entry, IReadOnlyDictionary<Guid, string> names, IReadOnlyDictionary<long, (string Action, Guid? Actor, string Description)> labels, IReadOnlyDictionary<long, long>? restoredFrom = null, IReadOnlySet<long>? sharedEdits = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(labels);
        string? label = null;
        string? changeKind = null;
        long? restoredFromVersion = null;
        var source = ActionSources.None;
        if (entry.ActorKind == "ProtectionMigration")
        {
            (label, changeKind, source) = ("Protection update (system)", ChangeKinds.ProtectionUpdated, ActionSources.Authority);
        }
        else if (entry.ContentRevision == 1)
        {
            (label, changeKind, source) = ("Created", ChangeKinds.Created, ActionSources.Authority);
        }
        else if (entry.ActorKind == "User" && entry.OperationIntent is { } intent && IntentChangeKinds.TryGetValue(intent, out var intentKind))
        {
            // Phase C16 AC-3: the Authority-recorded intent. A shared edit is still told apart by the local flag (same actor only).
            var sharedEdit = intentKind == ChangeKinds.Edited && sharedEdits is not null && sharedEdits.Contains(entry.ContentRevision)
                && labels.TryGetValue(entry.ContentRevision, out var flagged) && flagged.Actor == entry.ActorAuthorityUserId;
            changeKind = sharedEdit ? ChangeKinds.SharedEdited : intentKind;
            restoredFromVersion = intentKind == ChangeKinds.Restored ? entry.RestoredFromContentRevision : null;
            label = changeKind == ChangeKinds.Restored && restoredFromVersion is { } from
                ? "Restored version " + from.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : sharedEdit ? "Shared fields edited" : IntentLabels[intent];
            source = ActionSources.RecordedIntent;
        }
        else if (entry.ActorKind == "User" && labels.TryGetValue(entry.ContentRevision, out var local) && local.Actor == entry.ActorAuthorityUserId)
        {
            // C14: a shared edit is told apart by its sharedEdit metadata flag; events recorded before the flag by the server's own
            // fixed audit description constant (never by displayed text).
            var sharedEdit = local.Action == AuditActions.RecordUpdated
                && ((sharedEdits is not null && sharedEdits.Contains(entry.ContentRevision)) || string.Equals(local.Description, UpdateFormRecord.UpdateFormRecordHandler.SharedEditAuditDescription, StringComparison.Ordinal));
            label = sharedEdit
                ? "Shared fields edited"
                : local.Action == AuditActions.RecordVersionRestored && local.Description.StartsWith("Restored version ", StringComparison.Ordinal)
                    ? local.Description
                    : LocalLabels[local.Action];
            changeKind = sharedEdit ? ChangeKinds.SharedEdited : LocalChangeKinds[local.Action];
            if (changeKind == ChangeKinds.Restored && restoredFrom is not null && restoredFrom.TryGetValue(entry.ContentRevision, out var restored))
            {
                restoredFromVersion = restored;
            }

            source = ActionSources.ActivityLog;
        }

        // C14: ActorNameKind says which actor names are the client's to render; the English ones are deprecated fallbacks.
        var (actorName, actorNameKind) = entry.ActorKind switch
        {
            "User" when entry.ActorAuthorityUserId is { } id => names.TryGetValue(id, out var known) ? (known, ActorNameKinds.Directory) : ("Unknown user", ActorNameKinds.UnknownUser),
            "ProtectionMigration" => ("System (field protection update)", ActorNameKinds.ProtectionMigrationSystem),
            _ => ((string?)null, (string?)null),
        };
        return new RecordVersionItemResponse(entry.ContentRevision, entry.AcceptedOn, entry.ActorKind, entry.ActorKind == "User" ? entry.ActorAuthorityUserId : null, actorName, entry.IsCurrent, entry.VerifiableNow, label, source, changeKind, restoredFromVersion, actorNameKind);
    }

    /// <summary>A boolean metadata flag (false when absent, not a boolean, or the metadata is not valid JSON).</summary>
    private static bool FlagOf(string metadataJson, string property)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrEmpty(metadataJson) ? "{}" : metadataJson);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.True;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static long? ContentRevisionOf(string metadataJson, string property = "contentRevision")
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrEmpty(metadataJson) ? "{}" : metadataJson);
            return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var revision)
                ? revision
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
