using System.Security.Cryptography;
using System.Text.Json.Nodes;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Imports.Planning;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Application.Features.Imports.Sources;
using EnterpriseForms.Application.Features.Imports.Staging;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Integrity.Imports;

namespace EnterpriseForms.Application.Features.Imports.DryRun;

/// <summary>The result of planning a job: the plan, the duplicate collision groups (with any recorded choices), the approved items and the digests.</summary>
public sealed record ImportPlanResult(
    ImportPlan Plan,
    IReadOnlyList<ImportCollisionGroup> CollisionGroups,
    IReadOnlyList<ImportApprovedItemLineV1> ApprovedItems,
    string? ApprovedItemSetDigestHex,
    string? DryRunDigestHex,
    string? SourceKeyedDigestHex,
    int? SourceDigestMacKeyVersion,
    IReadOnlyList<ImportCatalogForm> BoundForms)
{
    public bool ReviewRequired => CollisionGroups.Any(g => g.Choice is null);
}

/// <summary>
/// Phase C13 WP2/WP3 (WP-0 §3.4, §3.5, §3.9, §15 B1): plans a job deterministically from its committed source parts, stored mapping and
/// sealed seed, and computes the approved item set and the <c>DynamicForms/ImportDryRun/v1</c> digest. The dry run, the approval and every
/// execution step call it, so a BusinessDb rewrite of the mapping, a preset, an exclusion, the owner, a parent or the form changes the
/// recomputed digests and stops the job before anything is registered or staged. It reads only: the duplicate ledger is looked up, never
/// written (the ledger is written on commit).
/// </summary>
public sealed class ImportPlanningService(IBusinessStore store, ImportSourceParser parser, ImportPlanner planner, ImportSourceStore sources, IImportStagingCipher cipher, ImportOptions options)
{
    public const int MaximumTreeDepth = 8;

    /// <param name="approvedPaths">
    /// Null at the dry run and at approval: items are validated and the approvable ones form the item set. At execution: the Authority's approved
    /// item paths; the items are not validated here (execution-time validation is per item, before batching, and its failures are per-item data
    /// errors, review 2 M2), and the item set is exactly those paths.
    /// </param>
    public async Task<ImportPlanResult> PlanAsync(ImportJob job, bool scan, IReadOnlySet<string>? approvedPaths, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var mapping = ImportMappingConfiguration.Parse(job.MappingConfigurationJson);
        List<ImportJobPart> parts;
        ImportCatalog catalog;
        List<ImportDuplicateMacKey> macKeys;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            parts = await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
            catalog = await ImportCatalog.LoadAsync(scope, job.TenantId, job.TargetFormDefinitionId, MaximumTreeDepth, cancellationToken).ConfigureAwait(false);
            macKeys = mapping.DuplicateDetection ? await scope.GetImportDuplicateMacKeysAsync(job.TenantId, cancellationToken).ConfigureAwait(false) : [];
        }

        var committed = parts.Where(p => p.PartContentKindName == ImportPartKinds.SourcePart && p.PartCommittedOn is not null && p.PartPurgedOn is null).ToList();
        if (job.PartsDigestHex is null || ImportDigests.PartsDigest(committed) != job.PartsDigestHex)
        {
            throw new ImportIntegrityException(ImportErrorCodes.PartsTampered, quarantine: false);
        }

        var parsed = await parser.ParseAsync(job, parts, scan, cancellationToken).ConfigureAwait(false);
        var seed = await sources.OpenSeedAsync(job, cancellationToken).ConfigureAwait(false);
        try
        {
            var plan = await planner.PlanAsync(parsed, catalog, mapping, job, seed, validate: approvedPaths is null, cancellationToken).ConfigureAwait(false);
            if (plan.Items.Count > options.MaximumItems)
            {
                throw new ImportSourceException(ImportSourceErrorCodes.LimitExceeded, "the source has more items than an import may hold");
            }

            var (groups, sourceDigest, sourceVersion) = await DuplicatesAsync(job, mapping, plan, parts, macKeys, cancellationToken).ConfigureAwait(false);
            var stored = ImportJobHandlers.CollisionGroups(job);
            groups = groups.Select(g => g with { Choice = stored.FirstOrDefault(s => s.CollisionKind == g.CollisionKind && s.RowNumbers.SequenceEqual(g.RowNumbers))?.Choice }).ToList();
            foreach (var group in groups.Where(g => g.Choice == ImportDuplicateChoices.Exclude))
            {
                foreach (var item in plan.Items.Where(i => group.RowNumbers.Contains(i.RowNumber)))
                {
                    item.DuplicateExcluded = true;
                }
            }

            var approved = approvedPaths is null ? plan.Approvable.ToList() : plan.Items.Where(i => approvedPaths.Contains(i.ItemPath)).ToList();
            if (approved.Any(i => i.CandidateDigestHex is null))
            {
                throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
            }

            var lines = approved.Select((item, ordinal) => new ImportApprovedItemLineV1(ordinal, item.RowNumber, item.ItemPath, item.Parent?.ItemPath, item.FormDefinitionId, item.FormVersionId, item.FormRecordId,
                item.Relationship?.FormRelationshipDefinitionId, item.CandidateDigestHex!, item.Documents.Select(d => new ImportApprovedDocumentLineV1(d.AttachmentOrdinal, d.VersionNumber, d.FileFieldDefinitionId, d.Sha256Hex, d.ByteLength)).ToList())).ToList();
            var forms = approved.Select(i => i.FormDefinitionId).Append(catalog.TargetFormDefinitionId).Distinct().Select(id => catalog.Forms[id]).OrderBy(f => f.FormDefinitionId).ToList();
            string? itemSetDigest = null;
            string? dryRunDigest = null;
            if (lines.Count > 0 && !groups.Any(g => g.Choice is null))
            {
                itemSetDigest = ImportApprovedItemSetV1.Digest(lines);
                dryRunDigest = DryRunDigest(job, mapping, groups, forms, itemSetDigest);
            }

            return new ImportPlanResult(plan, groups, lines, itemSetDigest, dryRunDigest, sourceDigest, sourceVersion, forms);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }
    }

    /// <summary>The dry-run digest (§3.5): SHA-256 over the RFC 8785 canonical <c>DynamicForms/ImportDryRun/v1</c> structure.</summary>
    public static string DryRunDigest(ImportJob job, ImportMappingConfiguration mapping, IReadOnlyList<ImportCollisionGroup> groups, IReadOnlyList<ImportCatalogForm> forms, string approvedItemSetDigest)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(mapping);
        var structure = new JsonObject
        {
            ["domain"] = ImportDigests.DryRunDomain,
            ["organizationId"] = job.TenantId.ToString("D"),
            ["userId"] = job.RequestedByUserId.ToString("D"),
            ["importJobId"] = job.ImportJobId.ToString("D"),
            ["sourceFormat"] = job.ImportSourceFormat,
            ["partsDigest"] = job.PartsDigestHex,
            ["mapping"] = mapping.Canonical(),
            ["duplicateResolution"] = new JsonArray(groups.OrderBy(g => g.CollisionGroup).Select(g => (JsonNode)new JsonObject
            {
                ["collisionGroup"] = g.CollisionGroup,
                ["collisionKind"] = g.CollisionKind,
                ["rowNumbers"] = new JsonArray(g.RowNumbers.Select(r => (JsonNode)JsonValue.Create(r)!).ToArray()),
                ["choice"] = g.Choice,
            }).ToArray()),
            ["forms"] = new JsonArray(forms.OrderBy(f => f.FormDefinitionId).Select(f => (JsonNode)new JsonObject
            {
                ["formDefinitionId"] = f.FormDefinitionId.ToString("D"),
                ["formVersionId"] = f.FormVersionId.ToString("D"),
                ["layoutDigest"] = f.LayoutDigestHex,
            }).ToArray()),
            ["validatorRuleSetVersion"] = job.ValidatorRuleSetVersion,
            ["ownerSubjectKind"] = mapping.OwnerSubjectKind,
            ["ownerTeamId"] = mapping.OwnerTeamId?.ToString("D"),
            ["jobSeedDigest"] = job.JobSeedDigestHex,
            ["approvedItemSetDigest"] = approvedItemSetDigest,
        };
        return ImportDigests.DryRunDigest(structure);
    }

    /// <summary>
    /// §3.9: collisions with the organization's ledger (entries this job wrote itself on commit never count, so the plan an execution step
    /// recomputes equals the approved one) (every retained MAC key version), within the source, and with a re-upload of the same
    /// keyed source digest. Read only. Groups are ordered deterministically and listed by row number; no source key is kept.
    /// </summary>
    private async Task<(List<ImportCollisionGroup> Groups, string? SourceDigest, int? SourceVersion)> DuplicatesAsync(ImportJob job, ImportMappingConfiguration mapping, ImportPlan plan, IReadOnlyList<ImportJobPart> parts,
        IReadOnlyList<ImportDuplicateMacKey> macKeys, CancellationToken cancellationToken)
    {
        var groups = new List<ImportCollisionGroup>();
        if (!mapping.DuplicateDetection)
        {
            return (groups, null, null);
        }

        var keys = new List<(int Version, byte[] Key)>();
        try
        {
            foreach (var macKey in macKeys.OrderBy(k => k.DuplicateMacKeyVersion))
            {
                keys.Add((macKey.DuplicateMacKeyVersion, await cipher.UnwrapDuplicateMacKeyAsync(job.TenantId, macKey.MacKeyReference, macKey.WrappedMacKeyBytes, cancellationToken).ConfigureAwait(false)));
            }

            var candidates = plan.Items.Where(i => i.IsValid && i.SourceRecordKey is { Length: > 0 }).ToList();
            foreach (var within in candidates.GroupBy(i => (i.FormDefinitionId, i.SourceRecordKey!)).Where(g => g.Count() > 1).OrderBy(g => g.Min(i => i.RowNumber)))
            {
                groups.Add(new ImportCollisionGroup(0, ImportCollisionKinds.WithinSource, within.Select(i => i.RowNumber).Order().ToList(), null));
            }

            string? sourceDigest = null;
            int? sourceVersion = null;
            if (keys.Count > 0)
            {
                await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
                foreach (var item in candidates)
                {
                    var macs = keys.Select(k => (k.Version, ImportDigests.RecordKeyMac(k.Key, item.FormDefinitionId, item.SourceRecordKey!))).ToList();
                    if ((await scope.FindImportDuplicateKeysAsync(job.TenantId, item.FormDefinitionId, ImportDuplicateKeyKinds.RecordKey, macs, cancellationToken).ConfigureAwait(false)).Any(k => k.ImportJobId != job.ImportJobId))
                    {
                        groups.Add(new ImportCollisionGroup(0, ImportCollisionKinds.Ledger, [item.RowNumber], null));
                    }
                }

                var digests = new List<(int Version, string Mac)>();
                foreach (var (version, key) in keys)
                {
                    digests.Add((version, await SourceDigestAsync(job, parts, key, cancellationToken).ConfigureAwait(false)));
                }

                (sourceVersion, sourceDigest) = digests[^1];
                if ((await scope.FindImportDuplicateKeysAsync(job.TenantId, job.TargetFormDefinitionId, ImportDuplicateKeyKinds.SourceDigest, digests, cancellationToken).ConfigureAwait(false)).Any(k => k.ImportJobId != job.ImportJobId)
                    && plan.Items.Any(i => i.IsValid))
                {
                    groups.Add(new ImportCollisionGroup(0, ImportCollisionKinds.SourceReupload, plan.Items.Where(i => i.IsValid).Select(i => i.RowNumber).Order().ToList(), null));
                }
            }

            return (groups.Select((g, i) => g with { CollisionGroup = i + 1 }).ToList(), sourceDigest, sourceVersion);
        }
        finally
        {
            foreach (var (_, key) in keys)
            {
                CryptographicOperations.ZeroMemory(key);
            }
        }
    }

    /// <summary>The organization-keyed digest of the whole source plaintext (re-upload detection; never an unkeyed digest).</summary>
    public async Task<string> SourceDigestAsync(ImportJob job, IReadOnlyList<ImportJobPart> parts, byte[] macKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var committed = parts.Where(p => p.PartContentKindName == ImportPartKinds.SourcePart && p.PartCommittedOn is not null && p.PartPurgedOn is null).ToList();
        var bytes = sources.Open(job, committed);
        using var hash = ImportDigests.SourceDigest(macKey);
        for (long offset = 0; offset < bytes.Length; offset += ImportSourceStore.ChunkBytes)
        {
            await using var chunk = await bytes.OpenAsync(offset, Math.Min(ImportSourceStore.ChunkBytes, bytes.Length - offset), cancellationToken).ConfigureAwait(false);
            var buffer = new byte[chunk.Length];
            await chunk.ReadExactlyAsync(buffer, cancellationToken).ConfigureAwait(false);
            hash.AppendData(buffer);
            CryptographicOperations.ZeroMemory(buffer);
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());
    }
}
