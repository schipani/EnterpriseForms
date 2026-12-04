using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.FormRecords.Integrity;
using EnterpriseForms.Application.Features.FormRecords.Values;
using EnterpriseForms.Domain.Features.FormRecords;

namespace EnterpriseForms.Application.Features.FormRecords.Staging;

/// <summary>
/// Shared prepare → stage → read-back → commit sequence (CROSS_SYSTEM §3). The business runtime canonicalizes the full
/// candidate snapshot (header, every typed value row, every attachment version), the authority signs it, the rows are
/// staged immutably under the operation id, re-read from the untrusted store and submitted as commit evidence. Local
/// candidate state is a hint only.
/// </summary>
public sealed class RecordCandidateStager(IBusinessStore store, IAuthorizationAuthorityClient authority, TimeProvider clock, IWriteFaultInjector faults)
{
    public sealed record CandidateInput(FormRecordRevision Header, IReadOnlyList<ISignedContentRow> Rows);

    /// <summary>Phase C14b: an earlier attempt's operation was refused by the catalogue fence at commit and is abandoned (internal signal).</summary>
    public sealed class CatalogFenceAbandonedException(Exception inner) : Exception("the earlier operation was validated against an older catalogue policy", inner);

    /// <param name="currentItems">The verified current snapshot, which the Authority binds to its accepted head (share-scoped writes pass it; otherwise it is read here, R-53).</param>
    /// <param name="preserveSchemaVersions">Share-scoped writes copy rows verbatim, so each keeps the signed schema version it was accepted under (D15).</param>
    /// <param name="catalogFence">
    /// Phase C14b (OD-C14b-4 A, WP-0 §3.7.3): the committed revisions of the organization catalogue heads the write validated option
    /// availability against (<see cref="Values.OptionAvailability.RecordFence"/>); bound into the immutable content operation. The Authority
    /// refuses Prepare and Commit when a fenced head advanced: 409 <c>CATALOG_POLICY_CHANGED</c> (retryable after revalidation). Null or
    /// empty only for paths that do not validate availability (reopen, archive, document and upload writes, reprotection).
    /// </param>
    /// <param name="intent">Phase C16 AC-3: what the operation does, recorded by the Authority (null = not stated: document, upload and import writes).</param>
    public async Task<AcceptedContentRevision> StageAndCommitAsync(RequestContext context, AcceptedContentRevision head, CandidateInput candidate, string idempotencyKey, CancellationToken cancellationToken,
        IReadOnlyList<StagedContentItem>? currentItems = null, bool preserveSchemaVersions = false, IReadOnlyList<CatalogPolicyFenceEntry>? catalogFence = null, ContentOperationIntent? intent = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(head);
        ArgumentNullException.ThrowIfNull(candidate);
        var keyVersion = (uint)head.CurrentSigningKeyVersion;
        if (keyVersion == 0)
        {
            throw new BusinessException("SIGNING_UNAVAILABLE", 503, "organization integrity key unavailable");
        }

        // 1. Prepare. Canonical bytes bind the operation id, so it is derived client-side from the idempotency key and
        //    proposed to the authority, which enforces uniqueness and binds its signatures to exactly that id.
        var operationId = DeriveOperationId(context.OrganizationId, candidate.Header.FormRecordId, idempotencyKey);
        if (head.CommittedOperationId == operationId)
        {
            return head; // idempotent replay: this exact operation is already the accepted head (A5, CONS-04)
        }

        // R-53 (C-148): every write to a record with accepted content carries the complete current snapshot (the accepted
        // operation's staged rows). They prove nothing here: the Authority binds them to its accepted head and checks the
        // candidate's item identities against them. Read before the candidate rows are re-bound to the new operation.
        if (currentItems is null && head.CommittedContentRevision > 0 && head.CommittedOperationId is { } acceptedOperation)
        {
            currentItems = (await ReadStagedAsync(candidate.Header.FormRecordId, acceptedOperation, cancellationToken).ConfigureAwait(false)).Items;
        }

        var candidateRevision = head.CommittedContentRevision + 1;
        var allRows = new List<ISignedContentRow>(candidate.Rows.Count + 1) { candidate.Header };
        allRows.AddRange(candidate.Rows);
        foreach (var row in allRows)
        {
            row.ContentChangeOperationId = operationId;
            row.ContentRevision = candidateRevision;
            row.RowRevision = candidateRevision;
            row.RowSignatureKeyVersion = (int)keyVersion;
            row.RowSignatureSchemaVersion = preserveSchemaVersions && row.RowSignatureSchemaVersion > 0 ? row.RowSignatureSchemaVersion : BusinessSignedSchemas.CurrentSchemaVersion(row);
        }

        var items = allRows.Select(r => new CandidateContentItem((ManifestItemKind)r.ItemKindCode, r.ItemId, Convert.ToBase64String(BusinessSignedSchemas.Encode(r, keyVersion)))).ToList();
        var fence = catalogFence is { Count: > 0 } ? catalogFence : null;
        var prepared = await CatalogFenced(() => authority.PrepareContentChangeAsync(context.ToDelegatedUser(), new PrepareContentChangeRequest(
            context.OrganizationId, candidate.Header.FormRecordId, operationId, head.AuthorizationRevision, head.CommittedContentRevision, head.CommittedManifestRootBase64, items, CurrentItems: currentItems, CatalogPolicyFence: fence,
            OperationIntent: intent?.Intent, RestoredFromOperationId: intent?.RestoredFromOperationId),
            "content:" + idempotencyKey, cancellationToken)).ConfigureAwait(false);
        if (prepared.OperationId != operationId || prepared.CandidateContentRevision != candidateRevision || prepared.SignatureKeyVersion != (int)keyVersion)
        {
            throw new BusinessException("CANDIDATE_MISMATCH", 409, "authority prepared a different operation than the staged candidate");
        }

        faults.Checkpoint(WriteFaultCheckpoints.ContentPrepared);

        // 2. Stage immutably with the authority-issued signatures.
        var signatures = prepared.SignedItems.ToDictionary(s => ((byte)s.ItemKind, s.ItemId), s => Convert.FromBase64String(s.RowSignatureBase64));
        foreach (var row in allRows)
        {
            row.RowSignature = signatures[(row.ItemKindCode, row.ItemId)];
        }

        candidate.Header.StagedOn = clock.GetUtcNow();
        candidate.Header.CandidateState = "Staged";
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await scope.FindStagedHeaderAsync(candidate.Header.FormRecordId, operationId, cancellationToken).ConfigureAwait(false) is null)
            {
                scope.StageCandidate(candidate.Header, candidate.Rows);
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        faults.Checkpoint(WriteFaultCheckpoints.ContentStaged);

        // 3. Read back from the untrusted store and submit as commit evidence.
        var staged = await ReadStagedAsync(candidate.Header.FormRecordId, operationId, cancellationToken).ConfigureAwait(false);
        return await CatalogFenced(() => authority.CommitContentChangeAsync(context.ToDelegatedUser(), operationId, new CommitContentChangeRequest(context.OrganizationId, candidate.Header.FormRecordId, staged.Items), cancellationToken)).ConfigureAwait(false);
    }

    /// <summary>
    /// Phase C14b (OD-C14b-4 A): the Authority's catalogue fence refusals as business problems — a fenced head that advanced is a retryable
    /// 409 <c>CATALOG_POLICY_CHANGED</c> (revalidate against the new state and retry); a blocked or missing head fails the write closed
    /// with 503 <c>CATALOG_INTEGRITY_UNVERIFIED</c>. Nothing was committed in either case.
    /// </summary>
    /// <param name="abandonOnPolicyChanged">True for the commit of an EARLIER attempt's staged operation: a fence refusal means that operation
    /// is abandoned (<see cref="CatalogFenceAbandonedException"/>) and the caller continues with its own, freshly validated operation.</param>
    public static async Task<T> CatalogFenced<T>(Func<Task<T>> call, bool abandonOnPolicyChanged = false)
    {
        ArgumentNullException.ThrowIfNull(call);
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == OrganizationCatalogErrorCodes.PolicyChanged && abandonOnPolicyChanged)
        {
            throw new CatalogFenceAbandonedException(ex);
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == OrganizationCatalogErrorCodes.PolicyChanged)
        {
            throw new BusinessException(CatalogPolicyCodes.PolicyChanged, 409, "your organization changed its available options while this was being saved; review and try again");
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode == OrganizationCatalogErrorCodes.PolicyPending)
        {
            // A fenced head is Committed but not yet Finalized: nothing was committed; retryable once the change is finalized.
            throw new BusinessException(CatalogPolicyCodes.PolicyPending, 409, "another change to these available options is still being applied; try again shortly");
        }
        catch (AuthorityClientException ex) when (ex.ErrorCode is OrganizationCatalogErrorCodes.RecoveryBlocked or OrganizationCatalogErrorCodes.HeadMissing)
        {
            throw new BusinessException(CatalogPolicyCodes.IntegrityUnverified, 503, "an organization catalogue this change depends on could not be verified; nothing was changed");
        }
    }

    /// <summary>
    /// Reprotection (B-28): the same prepare → stage → read-back → commit sequence without a user. The authority is given
    /// the verified current snapshot and the authorizing command; it signs the candidate only if it replaces plaintext rows
    /// of that command's field with encrypted rows of the same items and nothing else.
    /// </summary>
    public async Task<AcceptedContentRevision> StageAndCommitReprotectionAsync(Guid organizationId, AcceptedContentRevision head, IReadOnlyList<StagedContentItem> currentItems, CandidateInput candidate, Guid reprotectionCommandId, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(head);
        ArgumentNullException.ThrowIfNull(candidate);
        var keyVersion = (uint)head.CurrentSigningKeyVersion;
        if (keyVersion == 0)
        {
            throw new BusinessException("SIGNING_UNAVAILABLE", 503, "organization integrity key unavailable");
        }

        var operationId = DeriveOperationId(organizationId, candidate.Header.FormRecordId, idempotencyKey);
        if (head.CommittedOperationId == operationId)
        {
            return head;
        }

        var candidateRevision = head.CommittedContentRevision + 1;
        var allRows = new List<ISignedContentRow>(candidate.Rows.Count + 1) { candidate.Header };
        allRows.AddRange(candidate.Rows);
        foreach (var row in allRows)
        {
            row.ContentChangeOperationId = operationId;
            row.ContentRevision = candidateRevision;
            row.RowRevision = candidateRevision;
            row.RowSignatureKeyVersion = (int)keyVersion;
            row.RowSignatureSchemaVersion = BusinessSignedSchemas.CurrentSchemaVersion(row);
        }

        var items = allRows.Select(r => new CandidateContentItem((ManifestItemKind)r.ItemKindCode, r.ItemId, Convert.ToBase64String(BusinessSignedSchemas.Encode(r, keyVersion)))).ToList();
        var prepared = await authority.PrepareReprotectionAsync(new PrepareContentChangeRequest(
            organizationId, candidate.Header.FormRecordId, operationId, head.AuthorizationRevision, head.CommittedContentRevision, head.CommittedManifestRootBase64, items, reprotectionCommandId, currentItems),
            "content:" + idempotencyKey, cancellationToken).ConfigureAwait(false);
        if (prepared.OperationId != operationId || prepared.CandidateContentRevision != candidateRevision || prepared.SignatureKeyVersion != (int)keyVersion)
        {
            throw new BusinessException("CANDIDATE_MISMATCH", 409, "authority prepared a different operation than the staged candidate");
        }

        var signatures = prepared.SignedItems.ToDictionary(s => ((byte)s.ItemKind, s.ItemId), s => Convert.FromBase64String(s.RowSignatureBase64));
        foreach (var row in allRows)
        {
            row.RowSignature = signatures[(row.ItemKindCode, row.ItemId)];
        }

        candidate.Header.StagedOn = clock.GetUtcNow();
        candidate.Header.CandidateState = "Staged";
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await scope.FindStagedHeaderAsync(candidate.Header.FormRecordId, operationId, cancellationToken).ConfigureAwait(false) is null)
            {
                scope.StageCandidate(candidate.Header, candidate.Rows);
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        var staged = await ReadStagedAsync(candidate.Header.FormRecordId, operationId, cancellationToken).ConfigureAwait(false);
        return await authority.CommitReprotectionAsync(operationId, new CommitContentChangeRequest(organizationId, candidate.Header.FormRecordId, staged.Items), cancellationToken).ConfigureAwait(false);
    }

    public sealed record StagedSnapshot(FormRecordRevision? Header, IReadOnlyList<ISignedContentRow> Rows, IReadOnlyList<StagedContentItem> Items);

    /// <summary>Reads the staged rows for an operation and canonicalizes them exactly as they are stored.</summary>
    public async Task<StagedSnapshot> ReadStagedAsync(Guid formRecordId, Guid operationId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var header = await scope.FindStagedHeaderAsync(formRecordId, operationId, cancellationToken).ConfigureAwait(false);
        var rows = await scope.GetStagedRowsAsync(formRecordId, operationId, cancellationToken).ConfigureAwait(false);
        var items = new List<StagedContentItem>();
        if (header is not null)
        {
            items.Add(ToStaged(header));
        }

        items.AddRange(rows.Select(ToStaged));
        return new StagedSnapshot(header, rows, items);
    }

    /// <summary>
    /// IX-2 O-2: <see cref="ReadStagedAsync"/> for several (record, operation) pairs in one scope with one query per row table.
    /// Each snapshot equals the per-record one (same rows, same order, same canonical encoding); equality is tested.
    /// </summary>
    public async Task<IReadOnlyDictionary<(Guid FormRecordId, Guid OperationId), StagedSnapshot>> ReadStagedBatchAsync(IReadOnlyCollection<(Guid FormRecordId, Guid OperationId)> pairs, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var staged = await scope.GetStagedContentBatchAsync(pairs.Select(p => (p.FormRecordId, p.OperationId)).ToList(), cancellationToken).ConfigureAwait(false);
        var snapshots = new Dictionary<(Guid, Guid), StagedSnapshot>(staged.Count);
        foreach (var (key, (header, rows)) in staged)
        {
            var items = new List<StagedContentItem>(rows.Count + 1);
            if (header is not null)
            {
                items.Add(ToStaged(header));
            }

            items.AddRange(rows.Select(ToStaged));
            snapshots[(key.FormRecordId, key.ContentChangeOperationId)] = new StagedSnapshot(header, rows, items);
        }

        return snapshots;
    }

    private static StagedContentItem ToStaged(ISignedContentRow row) =>
        new((ManifestItemKind)row.ItemKindCode, row.ItemId, Convert.ToBase64String(BusinessSignedSchemas.Encode(row, (uint)row.RowSignatureKeyVersion)), Convert.ToBase64String(row.RowSignature));

    /// <summary>Deterministic operation id from (organization, record, idempotency key): retries re-derive the same id and the authority's idempotency check returns the same prepared operation.</summary>
    internal static Guid DeriveOperationId(Guid organizationId, Guid formRecordId, string idempotencyKey)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"content-op:{organizationId:D}:{formRecordId:D}:{idempotencyKey}"));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }
}
