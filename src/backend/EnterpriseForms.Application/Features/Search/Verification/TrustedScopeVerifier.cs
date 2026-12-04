using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.FormRecords.Ports;
using EnterpriseForms.Application.Features.Search.FieldSearch;

namespace EnterpriseForms.Application.Features.Search.Verification;

/// <summary>
/// One record of a verified scope: its accepted head, the items the caller may read on it, the content those verified items
/// were canonicalized from (Phase C7 M3: header facts and typed plaintext values) and the Authority-held times.
/// </summary>
public sealed record VerifiedScopeRecord(Guid FormRecordId, long CommittedContentRevision, Guid CommittedOperationId, bool IsCompleteProjection, IReadOnlyList<VerifiedProjectionItem> ReadableItems,
    AcceptedRecordContent? Content = null, DateTimeOffset? RegisteredOn = null, DateTimeOffset? HeadModifiedOn = null);

/// <summary>Cost of one verification (PB-09 measurement; no record contents).</summary>
public sealed record ScopeVerificationMetrics(int AuthorityCalls, int VerificationBatches, long VerifiedBytes, TimeSpan Elapsed);

/// <summary>
/// The complete, verified set of records of one form that the caller may discover, at one Authority snapshot. Every
/// record with accepted content was authenticated against its accepted head; records without content (revision 0 —
/// pending creations, never accepted) can match nothing and are counted, not verified. Phase C15: records protected by an access
/// challenge the caller has not unlocked in this session are excluded (counted in <c>RecordsLockedByChallenge</c>, never searched).
/// </summary>
public sealed record VerifiedScope(Guid SearchCatalogueSnapshotId, Guid FormDefinitionId, long AuthorizationRevision, long ContentIntegrityRevision, int CatalogueEntryCount, int RecordsWithoutContent,
    IReadOnlyList<VerifiedScopeRecord> Records, ScopeVerificationMetrics Metrics, DateTimeOffset SnapshotExpiresOn = default, int RecordsLockedByChallenge = 0);

/// <summary>
/// Phase C7 M1/M3 — the trusted half of a field search (architecture §3.5): the expected population comes from the Authority's
/// catalogue (AC-5), the business store only supplies bytes, and every contentful record is verified in batches of at most
/// 50 (OD-6) against the head the catalogue fixed. Any problem fails the whole scope (D3): a quarantined or unverifiable
/// record (an accepted record whose business content is missing or altered included — never skipped), a changed head or
/// snapshot, or a limit (D4: records, bytes, time) — never a partial set. The one exclusion is a record locked by an access challenge
/// (Phase C15, <c>RECORD_CHALLENGE_REQUIRED</c>): its content is outside the caller's readable scope until unlocked. The values the executor evaluates are decoded
/// from the same row objects whose canonical bytes the Authority verified.
/// </summary>
public sealed class TrustedScopeVerifier(IAuthorizationAuthorityClient authority, IAcceptedRecordItemsReader records, FieldSearchLimits limits, TimeProvider clock)
{
    public const int BatchSize = 50;

    public Task<VerifiedScope> VerifyAsync(RequestContext context, Guid formDefinitionId, CancellationToken cancellationToken) =>
        VerifyAsync(context, formDefinitionId, TimeSpan.FromSeconds(limits.MaximumExecutionSeconds), null, cancellationToken);

    /// <param name="budget">The remaining execution budget (never more than the configured maximum).</param>
    /// <param name="catalogueIssued">Told the Authority snapshot id as soon as the catalogue exists (execution evidence, OD-8).</param>
    public Task<VerifiedScope> VerifyAsync(RequestContext context, Guid formDefinitionId, TimeSpan budget, Action<Guid>? catalogueIssued, CancellationToken cancellationToken) =>
        VerifyAsync(context, formDefinitionId, budget, catalogueIssued, limits.MaximumEligibleRecords, limits.MaximumVerifiedBytes, cancellationToken);

    /// <param name="maximumRecords">Phase C16: the records still allowed in this search (a search across forms shares one record and byte budget).</param>
    /// <param name="maximumBytes">Phase C16: the verified bytes still allowed in this search.</param>
    public async Task<VerifiedScope> VerifyAsync(RequestContext context, Guid formDefinitionId, TimeSpan budget, Action<Guid>? catalogueIssued, int maximumRecords, long maximumBytes, CancellationToken cancellationToken)
    {
        maximumRecords = Math.Clamp(maximumRecords, 1, limits.MaximumEligibleRecords);
        maximumBytes = Math.Clamp(maximumBytes, 1, limits.MaximumVerifiedBytes);
        ArgumentNullException.ThrowIfNull(context);
        var started = clock.GetTimestamp();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(budget <= TimeSpan.Zero ? TimeSpan.FromMilliseconds(1) : budget);
        var user = context.ToDelegatedUser();
        var calls = 0;
        var batches = 0;
        long bytes = 0;
        var excludedLocked = 0;
        try
        {
            calls++;
            var catalogue = await authority.IssueSearchCatalogueAsync(user, new SearchCatalogueRequest(context.OrganizationId, formDefinitionId, maximumRecords), deadline.Token).ConfigureAwait(false);
            catalogueIssued?.Invoke(catalogue.SearchCatalogueSnapshotId);
            if (catalogue.Entries.Any(e => e.ContentHeadQuarantined || e.ResourceQuarantined))
            {
                throw SearchException.VerificationUnavailable("RECORD_QUARANTINED", retryable: false);
            }

            var contentful = catalogue.Entries.Where(e => e.CommittedContentRevision > 0 && e.CommittedOperationId is not null).ToList();
            var verified = new List<VerifiedScopeRecord>(contentful.Count);
            foreach (var chunk in contentful.Chunk(BatchSize))
            {
                var items = new List<BatchVerificationItem>(chunk.Length);
                var contents = new Dictionary<Guid, AcceptedRecordContent>(chunk.Length);
                // IX-2 O-2 (IX-D10): the chunk's content is read set-based; the bytes stay untrusted until the Authority verifies them.
                var read = await records.ReadAcceptedContentBatchAsync(chunk.Select(e => (e.FormRecordId, e.CommittedOperationId!.Value)).ToList(), deadline.Token).ConfigureAwait(false);
                foreach (var entry in chunk)
                {
                    var content = read[entry.FormRecordId];
                    bytes += content.Items.Sum(i => ((long)i.CanonicalBytesBase64.Length * 3 / 4) + ((long)i.RowSignatureBase64.Length * 3 / 4));
                    if (bytes > maximumBytes)
                    {
                        throw SearchException.VerificationLimit("bytes");
                    }

                    contents[entry.FormRecordId] = content;
                    items.Add(new BatchVerificationItem(entry.FormRecordId, entry.CommittedOperationId!.Value, content.Items));
                }

                calls++;
                batches++;
                var response = await authority.VerifyRecordProjectionsAsync(user, new VerifyRecordProjectionsRequest(context.OrganizationId, items), deadline.Token).ConfigureAwait(false);
                if (response.AuthorizationRevision != catalogue.AuthorizationRevision)
                {
                    throw SearchException.SnapshotChanged();
                }

                var byRecord = response.Results.ToDictionary(r => r.FormRecordId);
                foreach (var entry in chunk)
                {
                    if (!byRecord.TryGetValue(entry.FormRecordId, out var result))
                    {
                        throw SearchException.VerificationUnavailable("RECORD_NOT_VERIFIED", retryable: false);
                    }

                    if (!result.Verified && RecordChallengeErrorCodes.IsLockReason(result.FailureReasonCode))
                    {
                        // Phase C15: a record protected by an access challenge the caller has not unlocked in this session is
                        // excluded, never searched: its content is not readable now (as for the indexed search). Discovery already
                        // shows the record itself; nothing of its content, and no match or count, comes from it.
                        excludedLocked++;
                        continue;
                    }

                    if (!result.Verified && result.FailureReasonCode == "RECORD_PURGED")
                    {
                        // Phase C16 (C16-AIR-05): content disposed by an approved retention purge between catalogue issuance and verification
                        // has nothing to search; the record is outside the search scope (the Authority's next catalogue omits it).
                        continue;
                    }

                    if (!result.Verified)
                    {
                        throw result.FailureReasonCode switch
                        {
                            "HEAD_CHANGED" or "RECORD_UNAVAILABLE" => SearchException.SnapshotChanged(),
                            "AWAITING_ARCHIVE" => SearchException.VerificationUnavailable("AWAITING_ARCHIVE", retryable: true),
                            "QUARANTINED" => SearchException.VerificationUnavailable("RECORD_QUARANTINED", retryable: false),
                            _ => SearchException.VerificationUnavailable("RECORD_VERIFICATION_FAILED", retryable: false),
                        };
                    }

                    verified.Add(new VerifiedScopeRecord(entry.FormRecordId, result.CommittedContentRevision, result.CommittedOperationId ?? entry.CommittedOperationId!.Value, result.IsCompleteProjection, result.ReadableItems,
                        contents[entry.FormRecordId], entry.RecordRegisteredOn, entry.ContentHeadModifiedOn));
                }
            }

            // The snapshot must still hold now that every record is verified (OD-5: any authorization change invalidates).
            calls++;
            var validation = await authority.ValidateSearchCatalogueAsync(user, catalogue.SearchCatalogueSnapshotId, deadline.Token).ConfigureAwait(false);
            if (!validation.Valid)
            {
                throw validation.InvalidationReason == "ORGANIZATION_GATE_CLOSED"
                    ? SearchException.VerificationUnavailable("AUTHORITY_GATE_CLOSED", retryable: true)
                    : SearchException.SnapshotChanged();
            }

            return new VerifiedScope(catalogue.SearchCatalogueSnapshotId, formDefinitionId, catalogue.AuthorizationRevision, catalogue.ContentIntegrityRevision, catalogue.Entries.Count, catalogue.Entries.Count - contentful.Count,
                verified, new ScopeVerificationMetrics(calls, batches, bytes, clock.GetElapsedTime(started)), catalogue.SnapshotExpiresOn, excludedLocked);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw SearchException.VerificationLimit("time");
        }
        catch (AuthorityClientException ex)
        {
            throw ex.ErrorCode switch
            {
                "LIMIT_EXCEEDED" => SearchException.VerificationLimit("records"),
                "AUTHORITY_NOT_READY" => SearchException.SnapshotChanged(),
                "INTEGRITY_QUARANTINE" => SearchException.VerificationUnavailable("RECORD_QUARANTINED", retryable: false),
                _ when ex.HttpStatusCode >= 500 || ex.Retryable => SearchException.VerificationUnavailable("AUTHORITY_UNAVAILABLE", retryable: true),
                _ => ex,
            };
        }
    }
}
