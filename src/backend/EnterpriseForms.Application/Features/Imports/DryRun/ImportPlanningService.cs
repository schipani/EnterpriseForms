using System.Security.Cryptography;
using System.Text.Json.Nodes;
using EnterpriseForms.Application.Common;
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
    IReadOnlyList<ImportCatalogForm> BoundForms,
    ImportArchiveStatement? Archive = null)
{
    public bool ReviewRequired => CollisionGroups.Any(g => g.Choice is null);
}

/// <summary>One bound form of an approval: the form, its approved version and the Authority's layout digest of that version.</summary>
public sealed record ImportBoundFormVersion(Guid FormDefinitionId, Guid FormVersionId, string LayoutDigestHex);

/// <summary>
/// What an execution step plans against: the Authority's approved item paths and bound digests, owner and form versions (CheckImport). A
/// step never recomputes the duplicate collisions from the live ledger (AI review M1): the approved resolution is the one the dry-run digest
/// binds, and a collision that appears after approval is a per-item outcome at commit time.
/// </summary>
public sealed record ImportExecutionBinding(
    IReadOnlySet<string> ApprovedPaths,
    string DryRunDigestHex,
    string ApprovedItemSetDigestHex,
    string PartsDigestHex,
    string JobSeedDigestHex,
    string OwnerSubjectKind,
    Guid? OwnerTeamId,
    IReadOnlyList<ImportBoundFormVersion> FormVersions,
    int SourceWithheldDocumentCount = 0,
    string? AcknowledgedPartialSourceManifestSha256Hex = null);

/// <summary>
/// The business catalog (form versions, layouts, fields, options, groups or relationship definitions) no longer reproduces the approval while
/// every Authority-bound import input is authentic: the job becomes <c>Stale</c> (a new dry run and approval are needed). Not an integrity
/// incident (AI review M1); a rewrite of the import's own inputs is.
/// </summary>
public sealed class ImportCatalogChangedException(string reasonCode, Exception? inner = null) : Exception("the import catalog changed: " + reasonCode, inner)
{
    public string ReasonCode { get; } = reasonCode;
}

/// <summary>
/// Phase C13 WP2/WP3 (WP-0 §3.4, §3.5, §3.9, §15 B1): plans a job deterministically from its committed source parts, stored mapping and
/// sealed seed, and computes the approved item set and the <c>DynamicForms/ImportDryRun/v1</c> digest. The dry run, the approval and every
/// execution step call it. At execution it first authenticates the import's own business-held inputs (mapping, presets, exclusions, owner,
/// duplicate resolution, parts and seed digests) by recomputing the dry-run digest over them with the Authority's approved item set digest
/// (a mismatch is a security failure: <c>Failed</c>, incident); only then is a difference produced by the business catalog reported as
/// <see cref="ImportCatalogChangedException"/> (<c>Stale</c>). It reads only: the duplicate ledger is looked up at the dry run and at approval,
/// never written (the ledger is written on commit) and never consulted by an execution step.
/// </summary>
public sealed class ImportPlanningService(IBusinessStore store, ImportSourceParser parser, ImportPlanner planner, ImportSourceStore sources, IImportStagingCipher cipher, ImportOptions options)
{
    public const int MaximumTreeDepth = 8;

    /// <param name="execution">
    /// Null at the dry run and at approval: items are validated and the approvable ones form the item set. At execution: the Authority's
    /// binding; the items are not validated here (execution-time validation is per item, before batching, and its failures are per-item data
    /// errors, review 2 M2), and the item set is exactly the approved paths.
    /// </param>
    /// <param name="availability">Phase C14b: the organization's effective option availability for the dry-run validation (null = designer only).</param>
    public async Task<ImportPlanResult> PlanAsync(ImportJob job, bool scan, ImportExecutionBinding? execution, CancellationToken cancellationToken, FormRecords.Values.OptionAvailability? availability = null)
    {
        ArgumentNullException.ThrowIfNull(job);
        ImportMappingConfiguration mapping;
        try
        {
            mapping = ImportMappingConfiguration.Parse(job.MappingConfigurationJson);
        }
        catch (Exception ex) when (execution is not null && ex is BusinessException or System.Text.Json.JsonException)
        {
            throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false, ex);
        }

        if (execution is not null)
        {
            AuthenticateInputs(job, mapping, execution);
        }

        List<ImportJobPart> parts;
        ImportCatalog catalog;
        List<ImportDuplicateMacKey> macKeys;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            parts = await scope.GetImportJobPartsAsync(job.ImportJobId, cancellationToken).ConfigureAwait(false);
            try
            {
                catalog = await ImportCatalog.LoadAsync(scope, job.TenantId, job.TargetFormDefinitionId, MaximumTreeDepth, cancellationToken).ConfigureAwait(false);
            }
            catch (BusinessException ex) when (execution is not null)
            {
                throw new ImportCatalogChangedException(ImportErrorCodes.CatalogChanged, ex);
            }

            macKeys = mapping.DuplicateDetection && execution is null ? await scope.GetImportDuplicateMacKeysAsync(job.TenantId, cancellationToken).ConfigureAwait(false) : [];
        }

        var committed = parts.Where(p => p.PartContentKindName == ImportPartKinds.SourcePart && p.PartCommittedOn is not null && p.PartPurgedOn is null).ToList();
        if (job.PartsDigestHex is null || ImportDigests.PartsDigest(committed) != job.PartsDigestHex)
        {
            throw new ImportIntegrityException(ImportErrorCodes.PartsTampered, quarantine: false);
        }

        if (execution is not null)
        {
            // The bound versions and layout digests (§3.6 "Expected form version"): a republication, or a business layout rewrite, is Stale.
            foreach (var bound in execution.FormVersions)
            {
                if (!catalog.Forms.TryGetValue(bound.FormDefinitionId, out var current))
                {
                    // A child form no longer reachable through an active relationship definition (or no longer active): catalog drift.
                    throw new ImportCatalogChangedException(ImportErrorCodes.CatalogChanged);
                }

                if (current.FormVersionId != bound.FormVersionId)
                {
                    throw new ImportCatalogChangedException(AuthorityImportErrorCodes.FormVersionChanged);
                }

                if (current.LayoutDigestHex != bound.LayoutDigestHex)
                {
                    // Second AI review B4: the same published version with another layout. Published versions are immutable and the bound
                    // digest is the Authority's own record of that publication, so this is a rewrite of the business layout: an integrity
                    // failure (Failed, incident), never Stale.
                    throw new ImportIntegrityException(ImportErrorCodes.LayoutTampered, quarantine: false);
                }
            }
        }

        var parsed = await parser.ParseAsync(job, parts, scan, cancellationToken).ConfigureAwait(false);
        if (execution is not null)
        {
            RequirePartialSourceAcknowledgement(parsed.Archive, execution);
        }

        var seed = await sources.OpenSeedAsync(job, cancellationToken).ConfigureAwait(false);
        try
        {
            ImportPlan plan;
            try
            {
                plan = await planner.PlanAsync(parsed, catalog, mapping, job, seed, validate: execution is null, cancellationToken, availability).ConfigureAwait(false);
            }
            catch (BusinessException ex) when (execution is not null)
            {
                // The inputs are authentic (above), so a mapping that no longer fits is the catalog's doing.
                throw new ImportCatalogChangedException(ImportErrorCodes.CatalogChanged, ex);
            }

            if (plan.Items.Count > options.MaximumItems)
            {
                throw new ImportSourceException(ImportSourceErrorCodes.LimitExceeded, "the source has more items than an import may hold");
            }

            List<ImportCollisionGroup> groups;
            string? sourceDigest = null;
            int? sourceVersion = null;
            if (execution is null)
            {
                (groups, sourceDigest, sourceVersion) = await DuplicatesAsync(job, mapping, plan, parts, macKeys, cancellationToken).ConfigureAwait(false);
                var stored = ImportJobHandlers.CollisionGroups(job);
                groups = groups.Select(g => g with { Choice = stored.FirstOrDefault(s => s.CollisionKind == g.CollisionKind && s.RowNumbers.SequenceEqual(g.RowNumbers))?.Choice }).ToList();
            }
            else
            {
                // The approved resolution, authenticated by the dry-run digest above (never the live ledger: entries other jobs committed after
                // approval, or a re-upload of the same source, would otherwise invent unchosen groups and a false integrity failure).
                groups = ImportJobHandlers.CollisionGroups(job).ToList();
            }

            foreach (var group in groups.Where(g => g.Choice == ImportDuplicateChoices.Exclude))
            {
                foreach (var item in plan.Items.Where(i => group.RowNumbers.Contains(i.RowNumber)))
                {
                    item.DuplicateExcluded = true;
                }
            }

            var approved = execution is null ? plan.Approvable.ToList() : plan.Items.Where(i => execution.ApprovedPaths.Contains(i.ItemPath)).ToList();
            if (execution is not null && (approved.Count != execution.ApprovedPaths.Count || approved.Any(i => i.CandidateDigestHex is null)))
            {
                // An approved item that no longer maps (a relationship definition deactivated, an option or field removed): catalog drift.
                throw new ImportCatalogChangedException(ImportErrorCodes.CatalogChanged);
            }

            var lines = approved.Select((item, ordinal) => new ImportApprovedItemLineV1(ordinal, item.RowNumber, item.ItemPath, item.Parent?.ItemPath, item.FormDefinitionId, item.FormVersionId, item.FormRecordId,
                item.Relationship?.FormRelationshipDefinitionId, item.CandidateDigestHex!, item.Documents.Select(d => new ImportApprovedDocumentLineV1(d.AttachmentOrdinal, d.VersionNumber, d.FileFieldDefinitionId, d.Sha256Hex, d.ByteLength)).ToList())).ToList();
            var forms = approved.Select(i => i.FormDefinitionId).Append(catalog.TargetFormDefinitionId).Distinct().Select(id => catalog.Forms[id]).OrderBy(f => f.FormDefinitionId).ToList();
            string? itemSetDigest = null;
            string? dryRunDigest = null;
            if (lines.Count > 0 && !groups.Any(g => g.Choice is null))
            {
                itemSetDigest = ImportApprovedItemSetV1.Digest(lines);
                dryRunDigest = DryRunDigest(job, mapping, groups, forms.Select(f => new ImportBoundFormVersion(f.FormDefinitionId, f.FormVersionId, f.LayoutDigestHex)).ToList(), itemSetDigest);
            }

            if (execution is not null && (itemSetDigest != execution.ApprovedItemSetDigestHex || dryRunDigest != execution.DryRunDigestHex))
            {
                // The import's inputs were authenticated above; a different item set comes from the business catalog (field, option or
                // group identities). The Authority would refuse every changed item anyway; nothing is registered.
                throw new ImportCatalogChangedException(ImportErrorCodes.CatalogChanged);
            }

            return new ImportPlanResult(plan, groups, lines, itemSetDigest, dryRunDigest, sourceDigest, sourceVersion, forms, parsed.Archive);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(seed);
        }
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-2a review M1 (owner decision): every execution step re-reads the sealed archive (its signature verified against the
    /// pinned Authority keys, its parts bound by the Authority's parts digest). A partial package (the signed manifest withheld document
    /// versions) runs only under an Authority authorization that holds the importer's acknowledgement of exactly its manifest digest and the
    /// Authority-published withheld count; anything else is an integrity failure (the approval would have refused it). Retries, resumes and
    /// later steps cannot skip it: no step runs without this check.
    /// </summary>
    private static void RequirePartialSourceAcknowledgement(ImportArchiveStatement? archive, ImportExecutionBinding execution)
    {
        var withheld = archive?.WithheldDocumentCount ?? 0;
        if (withheld != execution.SourceWithheldDocumentCount
            || (withheld > 0 && (execution.AcknowledgedPartialSourceManifestSha256Hex is null || execution.AcknowledgedPartialSourceManifestSha256Hex != archive!.ManifestSha256))
            || (withheld == 0 && execution.AcknowledgedPartialSourceManifestSha256Hex is not null))
        {
            throw new ImportIntegrityException(ImportErrorCodes.PartialSourceNotAcknowledged, quarantine: false);
        }
    }

    /// <summary>
    /// §3.5 "Use at execution" (review 2 B1, AI review M1): the import's own business-held inputs (mapping, presets, exclusions, owner choice,
    /// duplicate resolution, source format, parts and seed digests, rule-set version) must reproduce the Authority's dry-run digest with the
    /// Authority's approved item set digest and bound form versions, and the owner columns must be the Authority's. Any rewrite of them after
    /// approval is a security failure (<see cref="ImportIntegrityException"/>), never a row error and never "stale".
    /// </summary>
    private static void AuthenticateInputs(ImportJob job, ImportMappingConfiguration mapping, ImportExecutionBinding execution)
    {
        string digest;
        try
        {
            digest = DryRunDigest(job, mapping, ImportJobHandlers.CollisionGroups(job), execution.FormVersions, execution.ApprovedItemSetDigestHex);
        }
        catch (System.Text.Json.JsonException ex)
        {
            throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false, ex);
        }

        if (job.PartsDigestHex != execution.PartsDigestHex || job.JobSeedDigestHex != execution.JobSeedDigestHex || job.DryRunDigestHex != execution.DryRunDigestHex
            || digest != execution.DryRunDigestHex || job.OwnerSubjectKind != execution.OwnerSubjectKind || job.OwnerTeamId != execution.OwnerTeamId
            || mapping.OwnerSubjectKind != execution.OwnerSubjectKind || mapping.OwnerTeamId != execution.OwnerTeamId || job.DuplicateDetectionEnabled != mapping.DuplicateDetection
            || execution.FormVersions.All(f => f.FormDefinitionId != job.TargetFormDefinitionId))
        {
            throw new ImportIntegrityException(ImportErrorCodes.DigestMismatch, quarantine: false);
        }
    }

    /// <summary>The dry-run digest (§3.5): SHA-256 over the RFC 8785 canonical <c>DynamicForms/ImportDryRun/v1</c> structure.</summary>
    public static string DryRunDigest(ImportJob job, ImportMappingConfiguration mapping, IReadOnlyList<ImportCollisionGroup> groups, IReadOnlyList<ImportBoundFormVersion> forms, string approvedItemSetDigest)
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
    /// §3.9 (dry run and approval only): collisions with the organization's ledger (every retained MAC key version; entries this job wrote
    /// itself never count), within the source, and with a re-upload of the same keyed source digest. Read only. Groups are ordered deterministically and listed by row number; no source key is kept.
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
                try
                {
                    keys.Add((macKey.DuplicateMacKeyVersion, await cipher.UnwrapDuplicateMacKeyAsync(job.TenantId, macKey.MacKeyReference, macKey.WrappedMacKeyBytes, cancellationToken).ConfigureAwait(false)));
                }
                catch (ImportStagingAuthenticationException ex)
                {
                    throw ImportErrorCodes.MacKeyTampered(ex); // the dry run stops as an integrity failure, with an incident
                }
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
