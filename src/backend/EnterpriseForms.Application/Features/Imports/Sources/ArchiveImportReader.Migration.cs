using System.Globalization;
using System.Text.Json;
using EnterpriseForms.Application.Features.Exports.ArtifactFormat;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Integrity;
using EnterpriseForms.Integrity.Exports;

namespace EnterpriseForms.Application.Features.Imports.Sources;

/// <summary>
/// Phase C17 (C17_MIGRATION_PACKAGE_FORMAT.md §9; OD-AI-15): the reader of a governance <c>JsonArchive</c> (<c>MigrationPackage</c> or
/// <c>FullTenantAuthorized</c>, manifest schema 3). The same hardened container checks as the C13 archive (stored entries, names, order,
/// CRCs), then: the ES256 statement against the pinned Authority keys; a governance intent; the SHA-256 of <c>manifest.json</c>; the manifest
/// bound to the statement; every entry listed, sized and (JSON) hashed; the organization binding — a package of another organization is
/// accepted only when its signed governance block names the importing organization as its target <b>and</b> records the target
/// organization's approval (the Authority checked both against the grant before it signed). A valid signature establishes origin and
/// integrity only: it confers no permission, ownership, relationship or identity in the importing organization.
/// </summary>
public static partial class ArchiveImportReader
{
    private const string DefinitionFormsPrefix = "definitions/forms/";
    private const string DefinitionVersionsPrefix = "definitions/versions/";
    private const string IdentitiesEntryName = "identities/principals.json";
    private const string HistoryPrefix = "history/";
    private const int MigrationManifestSchemaVersion = 3;
    private const int MaximumMigrationForms = 100;
    private const int MaximumMigrationVersions = 2000;
    private const int MaximumMigrationHistoryRevisions = 20_000;

    /// <summary>Unknown members are tolerated (the bytes are authenticated by the signed manifest digests); duplicates are not.</summary>
    private static readonly JsonSerializerOptions MigrationEntryOptions = new(JsonSerializerDefaults.Web)
    {
        AllowDuplicateProperties = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        AllowTrailingCommas = false,
        MaxDepth = 64,
    };

    private sealed record MigrationManifestGovernance(Guid? TargetOrganizationId, Guid? TargetApprovedByUserId, bool RecordHistoryIncluded);

    private sealed record MigrationManifestVersion(Guid FormVersionId, int VersionNumber, string EntryName);

    private sealed record MigrationManifestDefinition(Guid FormDefinitionId, string EntryName, IReadOnlyList<MigrationManifestVersion> Versions);

    private sealed record MigrationManifestRevision(long ContentRevision, Guid CommittedOperationId, string EntryName);

    private sealed record MigrationManifestHistory(Guid FormRecordId, IReadOnlyList<MigrationManifestRevision> Revisions);

    private sealed record MigrationManifest(
        int SchemaVersion,
        Guid ExportJobId,
        Guid OrganizationId,
        string Intent,
        string Format,
        Guid RequestedByUserId,
        Guid ExportAuthorizationId,
        string RecordSetDigest,
        IReadOnlyList<ExportManifestRecordV1> Records,
        IReadOnlyList<ExportManifestDocumentV1> Documents,
        IReadOnlyList<ExportManifestEntryV1> Entries,
        bool Lossy,
        MigrationManifestGovernance? Governance,
        IReadOnlyList<MigrationManifestDefinition>? Definitions,
        IReadOnlyList<MigrationManifestHistory>? Histories,
        string? IdentitiesEntryName);

    public static async Task<MigrationPackage> ReadMigrationPackageAsync(
        IImportSourceBytes source,
        MigrationPackageExpectations expected,
        ImportSourceLimits limits,
        Func<ReadOnlyMemory<byte>, CancellationToken, Task> scanJsonEntry,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(scanJsonEntry);

        // 1. Container.
        var entries = await ReadContainerAsync(source, limits, migration: true, cancellationToken).ConfigureAwait(false);
        var manifestEntry = entries.SingleOrDefault(e => e.Kind == EntryKind.Manifest) ?? throw Invalid("the archive has no manifest.json");
        var signatureEntry = entries.SingleOrDefault(e => e.Kind == EntryKind.Signature) ?? throw Invalid("the archive has no manifest.signature.json");

        // 2. Authenticity.
        var manifestBytes = await ReadJsonEntryAsync(source, manifestEntry, limits, scanJsonEntry, cancellationToken).ConfigureAwait(false);
        var signatureBytes = await ReadJsonEntryAsync(source, signatureEntry, limits, scanJsonEntry, cancellationToken).ConfigureAwait(false);
        var statement = VerifySignedStatement(signatureBytes, manifestBytes, expected.SigningKeys, expected.TrustedSealKeyFingerprints, signatureEntry.Index);
        if (statement.Format != ExportFormats.JsonArchive || statement.Intent is not (ExportIntents.MigrationPackage or ExportIntents.FullTenantAuthorized))
        {
            throw new ImportSourceException(MigrationPackageErrorCodes.IntentNotSupported, "the signed statement is not for a migration package or a full organization archive", entryIndex: signatureEntry.Index);
        }

        // 3. The manifest belongs to the statement.
        var manifest = Parse<MigrationManifest>(manifestBytes, manifestEntry.Index);
        string recordSetDigest;
        try
        {
            recordSetDigest = ExportManifestSealV1.RecordSetDigest(manifest.Records.Select(r => new ExportRecordLineV1(r.FormRecordId, r.FormDefinitionId, r.CommittedOperationId)));
        }
        catch (IntegrityFormatException)
        {
            throw Invalid("the manifest lists a record twice", manifestEntry.Index);
        }

        if (manifest.SchemaVersion != MigrationManifestSchemaVersion || manifest.OrganizationId != statement.OrganizationId || manifest.ExportJobId != statement.ExportJobId
            || manifest.ExportAuthorizationId != statement.ExportAuthorizationId || manifest.RequestedByUserId != statement.RequestedByUserId || manifest.Intent != statement.Intent
            || manifest.Format != ExportFormats.JsonArchive || manifest.Lossy || manifest.RecordSetDigest != statement.RecordSetDigest || recordSetDigest != statement.RecordSetDigest
            || manifest.Governance is null || manifest.Definitions is null || manifest.IdentitiesEntryName != IdentitiesEntryName)
        {
            throw Invalid("the manifest does not belong to the signed statement", manifestEntry.Index);
        }

        // 4. Organization binding (OD-AI-15).
        var governance = manifest.Governance;
        if (statement.OrganizationId != expected.ImportingOrganizationId)
        {
            if (statement.Intent != ExportIntents.MigrationPackage || governance.TargetOrganizationId != expected.ImportingOrganizationId)
            {
                throw new ImportSourceException(MigrationPackageErrorCodes.TargetOrganizationMismatch, "the package was exported from another organization and is not destined for this one");
            }

            if (governance.TargetApprovedByUserId is null)
            {
                throw new ImportSourceException(MigrationPackageErrorCodes.CrossOrganizationNotApproved, "the cross-organization migration was not approved by this organization");
            }
        }
        else if (governance.TargetOrganizationId is { } target && target != expected.ImportingOrganizationId)
        {
            throw new ImportSourceException(MigrationPackageErrorCodes.TargetOrganizationMismatch, "the package is destined for another organization");
        }

        // 5. Integrity: every entry listed with its size; the listed order.
        var listed = CheckEntryList(manifest.Entries, entries);
        var byName = entries.ToDictionary(e => e.Name, StringComparer.Ordinal);
        async Task<T> ReadListedAsync<T>(string name, int? rowNumber = null)
        {
            if (!byName.TryGetValue(name, out var zip) || !listed.TryGetValue(name, out var item))
            {
                throw Invalid("the manifest names an entry the archive does not contain");
            }

            var bytes = await ReadJsonEntryAsync(source, zip, limits, scanJsonEntry, cancellationToken).ConfigureAwait(false);
            CheckSha256(bytes, item, zip.Index);
            return Parse<T>(bytes, zip.Index, rowNumber);
        }

        // Every C12 layout entry is read, size- and SHA-checked and scanned, although its content is not used (the definitions carry the layouts).
        foreach (var layout in entries.Where(e => e.Kind == EntryKind.Layout))
        {
            var bytes = await ReadJsonEntryAsync(source, layout, limits, scanJsonEntry, cancellationToken).ConfigureAwait(false);
            CheckSha256(bytes, listed[layout.Name], layout.Index);
        }

        // Definitions and their published versions.
        if (manifest.Definitions.Count > MaximumMigrationForms || manifest.Definitions.Sum(d => d.Versions.Count) > MaximumMigrationVersions)
        {
            throw Limit("the package exceeds the maximum number of forms or versions");
        }

        var forms = new List<MigrationFormDefinition>();
        var versions = new Dictionary<Guid, MigrationVersionEntry>();
        foreach (var definition in manifest.Definitions)
        {
            if (definition.EntryName != DefinitionFormsPrefix + definition.FormDefinitionId.ToString("D") + JsonSuffix)
            {
                throw Invalid("a form definition entry name does not match its form");
            }

            var form = await ReadListedAsync<MigrationFormDefinition>(definition.EntryName).ConfigureAwait(false);
            if (form.SchemaVersion != 1 || form.FormDefinitionId != definition.FormDefinitionId || forms.Any(f => f.FormDefinitionId == form.FormDefinitionId)
                || form.Fields.Select(f => f.FieldKey).Distinct(StringComparer.Ordinal).Count() != form.Fields.Count
                || !form.Versions.Select(v => v.FormVersionId).ToHashSet().SetEquals(definition.Versions.Select(v => v.FormVersionId)))
            {
                throw Invalid("a form definition entry does not match the manifest");
            }

            var lastNumber = 0;
            foreach (var version in definition.Versions)
            {
                if (version.VersionNumber <= lastNumber || version.EntryName != DefinitionVersionsPrefix + version.FormVersionId.ToString("D") + JsonSuffix)
                {
                    throw Invalid("a form's versions are not listed in ascending order");
                }

                lastNumber = version.VersionNumber;
                var entry = await ReadListedAsync<MigrationVersionEntry>(version.EntryName).ConfigureAwait(false);
                if (entry.SchemaVersion != 1 || entry.FormVersionId != version.FormVersionId || entry.FormDefinitionId != form.FormDefinitionId || entry.VersionNumber != version.VersionNumber
                    || entry.Layout.ValueKind != JsonValueKind.Object || !versions.TryAdd(entry.FormVersionId, entry))
                {
                    throw Invalid("a version entry does not match the manifest");
                }
            }

            forms.Add(form);
        }

        // Identities (claims only).
        var identities = await ReadListedAsync<MigrationIdentities>(IdentitiesEntryName).ConfigureAwait(false);
        if (identities.SchemaVersion != 1 || identities.Users.Select(u => u.SourceUserId).Distinct().Count() != identities.Users.Count
            || identities.Teams.Select(t => t.SourceTeamId).Distinct().Count() != identities.Teams.Count)
        {
            throw Invalid("the identities entry is not well formed");
        }

        // Records in preorder with their signed parent, then each record's history (ascending, strictly below the current revision).
        var order = RecordOrder(manifest.Records, entries, limits);
        var manifestRecords = manifest.Records.ToDictionary(r => r.FormRecordId);
        var histories = new Dictionary<Guid, MigrationManifestHistory>();
        foreach (var history in manifest.Histories ?? [])
        {
            if (!manifestRecords.ContainsKey(history.FormRecordId) || !histories.TryAdd(history.FormRecordId, history))
            {
                throw Invalid("a history names a record the package does not contain, or twice");
            }
        }

        if (histories.Values.Sum(h => h.Revisions.Count) > MaximumMigrationHistoryRevisions)
        {
            throw Limit("the package exceeds the maximum number of history revisions");
        }

        var knownForms = forms.Select(f => f.FormDefinitionId).ToHashSet();
        var currentEntries = new Dictionary<Guid, MigrationRecordEntry>();
        var records = new List<MigrationPackageRecord>(order.Count);
        foreach (var (recordId, parentId) in order)
        {
            var rowNumber = records.Count + 1;
            var listedRecord = manifestRecords[recordId];
            var current = await ReadListedAsync<MigrationRecordEntry>(ExportEntryNames.Record(recordId), rowNumber).ConfigureAwait(false);
            if (current.FormRecordId != recordId || current.FormDefinitionId != listedRecord.FormDefinitionId || current.FormVersionId != listedRecord.FormVersionId
                || current.ContentRevision != listedRecord.ContentRevision || current.CommittedOperationId != listedRecord.CommittedOperationId
                || !knownForms.Contains(current.FormDefinitionId) || !versions.ContainsKey(current.FormVersionId)
                || !current.Values.Select(v => v.ItemId).ToHashSet().SetEquals(listedRecord.Items.Select(i => i.ItemId)))
            {
                throw Invalid("a record entry does not match its manifest record", rowNumber: rowNumber);
            }

            var history = new List<MigrationRecordEntry>();
            if (histories.TryGetValue(recordId, out var listedHistory))
            {
                long previous = 0;
                foreach (var revision in listedHistory.Revisions)
                {
                    if (revision.ContentRevision <= previous || revision.ContentRevision >= current.ContentRevision
                        || revision.EntryName != HistoryPrefix + recordId.ToString("D") + "/" + revision.ContentRevision.ToString(CultureInfo.InvariantCulture) + JsonSuffix)
                    {
                        throw Invalid("a record's history is not ascending below its current revision", rowNumber: rowNumber);
                    }

                    previous = revision.ContentRevision;
                    var entry = await ReadListedAsync<MigrationRecordEntry>(revision.EntryName, rowNumber).ConfigureAwait(false);
                    if (entry.FormRecordId != recordId || entry.FormDefinitionId != current.FormDefinitionId || entry.ContentRevision != revision.ContentRevision
                        || entry.CommittedOperationId != revision.CommittedOperationId || !versions.ContainsKey(entry.FormVersionId))
                    {
                        throw Invalid("a history entry does not match its manifest revision", rowNumber: rowNumber);
                    }

                    history.Add(entry);
                }
            }

            currentEntries[recordId] = current;
            Guid? relationship = null;
            long sortOrder = 0;
            if (parentId is { } parent)
            {
                var link = currentEntries[parent].ChildLinks?.FirstOrDefault(l => l.ChildFormRecordId == recordId)
                           ?? throw Invalid("a child record has no signed link from its parent", rowNumber: rowNumber);
                relationship = link.FormRelationshipDefinitionId;
                sortOrder = link.ListSortOrder;
            }

            records.Add(new MigrationPackageRecord(current, history, parentId, relationship, sortOrder));
        }

        // Every governance entry is consumed exactly once (no unlisted or orphan definition, version or history entry).
        var consumed = entries.Count(e => e.Kind is EntryKind.Definition or EntryKind.DefinitionVersion or EntryKind.History);
        if (consumed != forms.Count + versions.Count + records.Sum(r => r.History.Count))
        {
            throw Invalid("the package contains a definition, version or history entry its manifest does not reference");
        }

        return new MigrationPackage(statement, governance.TargetOrganizationId, governance.TargetApprovedByUserId, forms, versions, records, identities, manifest.Documents.Count);
    }

    private static (EntryKind Kind, Guid? EntityId, int? VersionNumber)? ClassifyMigration(string name)
    {
        if (name == IdentitiesEntryName)
        {
            return (EntryKind.Identities, null, null);
        }

        if (CanonicalIdIn(name, DefinitionFormsPrefix) is { } formId)
        {
            return (EntryKind.Definition, formId, null);
        }

        if (CanonicalIdIn(name, DefinitionVersionsPrefix) is { } versionId)
        {
            return (EntryKind.DefinitionVersion, versionId, null);
        }

        var segments = name.Split('/');
        if (segments.Length == 3 && segments[0] + "/" == HistoryPrefix && Guid.TryParseExact(segments[1], "D", out var recordId) && recordId.ToString("D") == segments[1]
            && segments[2].EndsWith(JsonSuffix, StringComparison.Ordinal) && int.TryParse(segments[2][..^JsonSuffix.Length], NumberStyles.None, CultureInfo.InvariantCulture, out var revision)
            && revision >= 1 && revision.ToString(CultureInfo.InvariantCulture) + JsonSuffix == segments[2])
        {
            return (EntryKind.History, recordId, revision);
        }

        return null;
    }

    private static T Parse<T>(byte[] bytes, int entryIndex, int? rowNumber = null)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(bytes, MigrationEntryOptions) ?? throw Invalid("a package entry is empty", entryIndex, rowNumber);
        }
        catch (JsonException)
        {
            throw Invalid("a package entry is not well formed", entryIndex, rowNumber);
        }
    }
}
