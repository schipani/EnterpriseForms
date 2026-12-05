using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Recovery;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.SecurityOperations;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.State;

/// <summary>Counts of the verified-state cache and resolution time (AC-C14b-27 measurement hook; process-wide, nonsensitive).</summary>
public sealed class CatalogueStateStatistics
{
    private long hits;
    private long misses;
    private long materialized;

    public long CacheHits => Interlocked.Read(ref hits);

    public long CacheMisses => Interlocked.Read(ref misses);

    public long Materialized => Interlocked.Read(ref materialized);

    internal void Hit() => Interlocked.Increment(ref hits);

    internal void Miss() => Interlocked.Increment(ref misses);

    internal void Materialize() => Interlocked.Increment(ref materialized);
}

/// <summary>
/// Phase C14b (WP-0 §3.7.3; re-review CM-1, CM-2; AI reviews B-1, M-4): the organization state provider and the effective availability provider.
/// <list type="number">
/// <item>One batched Authority head read for the requested keys (bootstrap state, head states, committed and previous digests, committed
/// command ids). Authority unavailable: every requested head is unverified with <see cref="SourceUnavailableCode"/> (503
/// AUTHORITY_UNAVAILABLE, no incident). Not bootstrapped: on-demand bootstrap, else fail closed.</item>
/// <item>Verified-state cache (review M-4, §3.7.3 "Caches"): when every requested head is Finalized and equals (revision, committed digest)
/// the head an earlier request verified rows against AND the organization's row-set stamp (every row version of the headed tables, read in
/// the snapshot that was verified) is unchanged, those VERIFIED head-covered rows are reused (bounded by <see cref="CacheLifetime"/>); any
/// write since — a hostile one included — changes the stamp, so that request reads, verifies and reports (AC-C14b-02: detection on the next
/// lookup or save, never deferred to the cache lifetime). Only the organization's own list content (not head-covered) is read again. A head
/// change, a Committed head, a changed stamp or a different reference snapshot is a miss.</item>
/// <item>Miss: the organization's Effective rows and the untrusted finalize markers in ONE repeatable-read snapshot, verified against ALL
/// twelve heads (so later requests of other head sets hit). Per head: Finalized → the committed digest; Committed → the committed digest
/// when the marker names the committed command, otherwise the previous digest (never both); Missing or RecoveryBlocked → unverified.</item>
/// <item>Review B-1: a Finalized ORGANIZATION_DEFAULTS head whose committed body holds defaults while the business has no settings row is "not
/// yet switched", never tampering: the rows are materialized from the Authority's committed body (stage → switch → verify against the
/// committed digest, one transaction; workload identity), then verified. Until that succeeds (for example the tenant row has not been
/// projected yet) the head is unverified with <see cref="NotMaterializedCode"/> (503 AUTHORITY_NOT_READY; no incident, no mismatch report).</item>
/// <item>A mismatch is re-checked once against fresh heads and rows (a concurrent commit/switch is not tampering); a confirmed mismatch is
/// reported to the Authority's independent intake (which blocks the head) and to the business triage store — once per head revision.</item>
/// </list>
/// No silent repair of business data, no re-registration of current rows, no decision from BusinessDb alone.
/// </summary>
public sealed class OrganizationCatalogStateProvider(
    IOrganizationCatalogAuthority authority,
    IOrganizationCatalogueStore store,
    IReferenceCatalogSnapshotProvider referenceProvider,
    ISecurityIncidentRecorder incidents,
    TimeProvider? clock = null) : IOrganizationCatalogAvailabilityProvider
{
    public const string DetectionSource = "OrganizationCatalogVerification";

    public const string MismatchCode = "CATALOG_DIGEST_MISMATCH";

    /// <summary>The Authority could not be read (outage): not an integrity failure.</summary>
    public const string SourceUnavailableCode = "CATALOG_SOURCE_UNAVAILABLE";

    /// <summary>The reference snapshot of the head's type did not verify (reported separately; the head fails closed).</summary>
    public const string ReferenceUnverifiedCode = "CATALOG_REFERENCE_UNVERIFIED";

    /// <summary>Review B-1: a new organization's defaults are not yet materialized from the Authority's committed body.</summary>
    public const string NotMaterializedCode = "CATALOG_NOT_MATERIALIZED";

    /// <summary>The observed digest reported when the rows cannot even be encoded (malformed rows): 64 zero hex digits, never a real digest.</summary>
    public const string UnencodableDigest = "0000000000000000000000000000000000000000000000000000000000000000";

    /// <summary>How long verified rows are reused for unchanged Finalized heads before they are verified again.</summary>
    public static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(2);

    /// <summary>Review minor: at most one detection write per (organization, condition, head revision) within this window.</summary>
    public static readonly TimeSpan DetectionWindow = TimeSpan.FromMinutes(10);

    private static readonly Meter Meter = new("EnterpriseForms.Catalogues");
    private static readonly Counter<long> CacheCounter = Meter.CreateCounter<long>("catalog_state_cache_lookups", description: "Verified catalogue state lookups by outcome (hit or miss).");
    private static readonly Histogram<double> ResolutionHistogram = Meter.CreateHistogram<double>("catalog_state_resolution_ms", "ms", "Time to resolve a verified organization catalogue state.");

    private readonly ConcurrentDictionary<Guid, CachedState> cache = new();
    private readonly ConcurrentDictionary<string, DateTimeOffset> detections = new(StringComparer.Ordinal);
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    /// <summary>Process-wide counts (AC-C14b-27 measurement hook).</summary>
    public CatalogueStateStatistics Statistics { get; } = new();

    async Task<IOrganizationCatalogState> IOrganizationCatalogAvailabilityProvider.GetStateAsync(DelegatedUserContext? user, Guid organizationId, IReadOnlyCollection<string> headKeys, CancellationToken cancellationToken) =>
        await GetStateAsync(user, organizationId, headKeys, null, cancellationToken).ConfigureAwait(false);

    async Task<IOrganizationCatalogState> IOrganizationCatalogAvailabilityProvider.GetStateAsync(DelegatedUserContext? user, Guid organizationId, IReadOnlyCollection<string> headKeys, Guid? observerUserId, CancellationToken cancellationToken) =>
        await GetStateAsync(user, organizationId, headKeys, observerUserId, cancellationToken).ConfigureAwait(false);

    /// <summary>The concrete state (catalogue feature use). <paramref name="observerUserId"/> labels incidents (null for the workload).</summary>
    public async Task<OrganizationCatalogState> GetStateAsync(DelegatedUserContext? user, Guid organizationId, IReadOnlyCollection<string> headKeys, Guid? observerUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(headKeys);
        if (organizationId == Guid.Empty || headKeys.Count == 0 || headKeys.Any(k => !CatalogHeadKeys.IsKnown(k)))
        {
            throw new ArgumentException("a known, non-empty head key set and an organization are required", nameof(headKeys));
        }

        var started = Stopwatch.GetTimestamp();
        var outcome = "miss";
        try
        {
            var (state, hit) = await ResolveAsync(user, organizationId, headKeys, observerUserId, cancellationToken).ConfigureAwait(false);
            outcome = hit ? "hit" : "miss";
            return state;
        }
        finally
        {
            ResolutionHistogram.Record(Stopwatch.GetElapsedTime(started).TotalMilliseconds, new KeyValuePair<string, object?>("cache", outcome));
        }
    }

    private async Task<(OrganizationCatalogState State, bool Hit)> ResolveAsync(DelegatedUserContext? user, Guid organizationId, IReadOnlyCollection<string> headKeys, Guid? observerUserId, CancellationToken cancellationToken)
    {
        var keys = headKeys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var reference = await referenceProvider.GetAsync(cancellationToken).ConfigureAwait(false);
        if (reference is not null && !reference.IsFullyVerified)
        {
            foreach (var table in reference.UnverifiedTables)
            {
                await ReportOnceAsync(organizationId, observerUserId, SecurityIncidentTypes.ConfirmedIntegrityMismatch, "CATALOG_REFERENCE_UNVERIFIED:" + table, "reference:" + table, cancellationToken).ConfigureAwait(false);
            }
        }

        if (reference is null)
        {
            return (Unverified(organizationId, null, keys, "CATALOG_REFERENCE_UNAVAILABLE"), false);
        }

        // 1. The requested heads (one Authority read per request: membership and freshness are always the Authority's).
        AuthorityCatalogHeads requested;
        try
        {
            requested = await authority.GetHeadsAsync(user, new OrganizationCatalogHeadsQuery(organizationId, keys), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException)
        {
            return (Unverified(organizationId, reference, keys, SourceUnavailableCode), false);
        }

        // 2. The verified-state cache.
        // Stage B fix (AC-C14b-02): reuse only while the organization's row versions are exactly the ones verified (any write — a hostile one
        // included — changes the stamp, so this request reads, verifies and reports instead of serving the cached state).
        if (requested.Bootstrapped && TryCached(organizationId, reference, keys, requested) is { } cached && await RowsUnchangedAsync(organizationId, cached, cancellationToken).ConfigureAwait(false))
        {
            try
            {
                var (lists, items) = await store.LoadOrganizationListsAsync(organizationId, cancellationToken).ConfigureAwait(false);
                Statistics.Hit();
                CacheCounter.Add(1, new KeyValuePair<string, object?>("outcome", "hit"));
                var cachedRows = cached.Rows with { OrganizationLists = lists, OrganizationListItems = items };
                return (new OrganizationCatalogState(organizationId, reference, cachedRows, [.. keys.Select(k => cached.Verified[k] with { Head = requested.Heads.First(h => h.CatalogTypeKey == k) })], requested.LanguageEntitlement), true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Fall through to a full read (which reports its own failure).
            }
        }

        Statistics.Miss();
        CacheCounter.Add(1, new KeyValuePair<string, object?>("outcome", "miss"));

        // 3. Miss: all twelve heads against one rows snapshot.
        var first = await ReadAsync(user, organizationId, cancellationToken).ConfigureAwait(false);
        if (first is null)
        {
            return (Unverified(organizationId, reference, keys, SourceUnavailableCode), false);
        }

        var (heads, rows) = first.Value;
        if (!heads.Bootstrapped)
        {
            // On-demand bootstrap (business workload identity, idempotent; the worker sweep stays as the background path): a new organization
            // never waits for the sweep. A refusal (production CATALOG_BOOTSTRAP_NOT_PERMITTED) or an outage keeps the organization fail closed.
            if (rows is not null && await CatalogueBootstrap.TryBootstrapAsync(authority, organizationId, rows, reference, cancellationToken).ConfigureAwait(false) != CatalogueBootstrapOutcome.Refused)
            {
                var again = await ReadAsync(user, organizationId, cancellationToken).ConfigureAwait(false);
                if (again is not null && again.Value.Heads.Bootstrapped)
                {
                    (heads, rows) = again.Value;
                }
            }

            if (!heads.Bootstrapped)
            {
                await ReportOnceAsync(organizationId, observerUserId, SecurityIncidentTypes.OperationalVerificationFailure, "CATALOG_NOT_BOOTSTRAPPED", "not-bootstrapped", cancellationToken).ConfigureAwait(false);
                return (Unverified(organizationId, reference, keys, "CATALOG_NOT_BOOTSTRAPPED"), false);
            }
        }

        if (rows is null)
        {
            return (Unverified(organizationId, reference, keys, "CATALOG_STORE_UNAVAILABLE"), false);
        }

        // Review B-1: materialize a new organization's defaults before verifying (never a false tamper report).
        var notMaterialized = false;
        switch (await MaterializeIfNeededAsync(organizationId, heads, rows, reference, cancellationToken).ConfigureAwait(false))
        {
            case CatalogueMaterializationOutcome.Materialized:
                Statistics.Materialize();
                var reread = await ReadAsync(user, organizationId, cancellationToken).ConfigureAwait(false);
                if (reread is { Rows: not null } r && r.Heads.Bootstrapped)
                {
                    (heads, rows) = (r.Heads, r.Rows);
                }

                break;
            case CatalogueMaterializationOutcome.NotReady:
                notMaterialized = true;
                break;
            case CatalogueMaterializationOutcome.Invalid:
                notMaterialized = true;
                await ReportOnceAsync(organizationId, observerUserId, SecurityIncidentTypes.OperationalVerificationFailure, NotMaterializedCode, "materialize:" + HeadOf(heads, CatalogHeadKeys.OrganizationDefaults)?.HeadRevision, cancellationToken).ConfigureAwait(false);
                break;
        }

        var all = CatalogHeadKeys.All.Order(StringComparer.Ordinal).ToList();
        var verified = Verify(all, heads, rows!, reference, notMaterialized ? [CatalogHeadKeys.OrganizationDefaults] : null);
        if (verified.Any(v => !v.Verified && v.FailureCode == MismatchCode))
        {
            // One re-check: a commit and switch may have landed between the head read and the row read.
            var second = await ReadAsync(user, organizationId, cancellationToken).ConfigureAwait(false);
            if (second is { Rows: not null } s && s.Heads.Bootstrapped)
            {
                (heads, rows) = (s.Heads, s.Rows);
                verified = Verify(all, heads, rows, reference, notMaterialized ? [CatalogHeadKeys.OrganizationDefaults] : null);
            }

            foreach (var mismatch in verified.Where(v => !v.Verified && v.FailureCode == MismatchCode))
            {
                await ReportMismatchAsync(organizationId, observerUserId, mismatch, cancellationToken).ConfigureAwait(false);
            }
        }

        var byKey = verified.ToDictionary(v => v.HeadKey, StringComparer.Ordinal);
        Remember(organizationId, reference, rows!, byKey);
        // BL-LANG-01: the entitlement is Authority state read with the heads of THIS request (never cached with the rows): the latest read wins.
        return (new OrganizationCatalogState(organizationId, reference, rows!, [.. keys.Select(k => byKey[k])], heads.LanguageEntitlement ?? requested.LanguageEntitlement), false);
    }

    /// <summary>The pure per-head verification rule (exposed for tests).</summary>
    public static List<VerifiedHead> Verify(IReadOnlyList<string> keys, AuthorityCatalogHeads heads, OrganizationCatalogRows rows, ReferenceCatalogSnapshot reference) =>
        Verify(keys, heads, rows, reference, null);

    private static List<VerifiedHead> Verify(IReadOnlyList<string> keys, AuthorityCatalogHeads heads, OrganizationCatalogRows rows, ReferenceCatalogSnapshot reference, IReadOnlyCollection<string>? notMaterialized)
    {
        ArgumentNullException.ThrowIfNull(heads);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(reference);
        var result = new List<VerifiedHead>();
        foreach (var key in keys)
        {
            var head = heads.Heads.FirstOrDefault(h => h.CatalogTypeKey == key);
            if (head is null || head.HeadStateName is OrganizationCatalogHeadStates.Missing or OrganizationCatalogHeadStates.RecoveryBlocked || head.CommittedPolicyDigestHex is null)
            {
                result.Add(new VerifiedHead(key, head ?? new AuthorityCatalogHead(key, OrganizationCatalogHeadStates.Missing, 0, null, null, null, null, null, null), false, false, head?.HeadStateName ?? OrganizationCatalogHeadStates.Missing));
                continue;
            }

            if (!reference.IsTypeVerified(key))
            {
                // The reference snapshot of this type failed its build-compiled digest (already reported): the organization rows cannot be
                // encoded against it, which is not evidence about them (never a mismatch report that would block the head).
                result.Add(new VerifiedHead(key, head, false, false, ReferenceUnverifiedCode));
                continue;
            }

            var markerSelectsCommitted = head.HeadStateName == OrganizationCatalogHeadStates.Finalized
                || (head.CommittedCommandId is { } committed && rows.RegisteredChangeIds.Contains(committed));
            var expected = markerSelectsCommitted ? head.CommittedPolicyDigestHex : head.PreviousPolicyDigestHex;
            var actual = OrganizationCatalogBodyBuilder.TryDigestHex(key, rows, reference);
            var ok = expected is not null && actual is not null && string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
            var failure = ok ? null : notMaterialized?.Contains(key) == true ? NotMaterializedCode : MismatchCode;
            result.Add(new VerifiedHead(key, head, ok, markerSelectsCommitted, failure, actual));
        }

        return result;
    }

    /// <summary>
    /// Review B-1: the ORGANIZATION_DEFAULTS head is Finalized, its committed body (Authority-held) carries defaults, and the business has no
    /// settings row: build the rows from that body and switch them, verified against the committed digest, in one transaction. Never applies
    /// when a settings row exists (then verification decides) or when the head is not Finalized.
    /// </summary>
    private async Task<CatalogueMaterializationOutcome> MaterializeIfNeededAsync(Guid organizationId, AuthorityCatalogHeads heads, OrganizationCatalogRows rows, ReferenceCatalogSnapshot reference, CancellationToken cancellationToken)
    {
        var head = HeadOf(heads, CatalogHeadKeys.OrganizationDefaults);
        if (head is null || rows.Setting is not null || head.HeadStateName != OrganizationCatalogHeadStates.Finalized || head.CommittedPolicyDigestHex is not { } committed
            || string.Equals(OrganizationCatalogBodyBuilder.TryDigestHex(CatalogHeadKeys.OrganizationDefaults, rows, reference), committed, StringComparison.OrdinalIgnoreCase))
        {
            return CatalogueMaterializationOutcome.NotApplicable;
        }

        return await CatalogueMaterialization.MaterializeDefaultsAsync(authority, store, organizationId, head, reference, time.GetUtcNow(), cancellationToken).ConfigureAwait(false);
    }

    private static AuthorityCatalogHead? HeadOf(AuthorityCatalogHeads heads, string key) => heads.Heads.FirstOrDefault(h => h.CatalogTypeKey == key);

    private CachedState? TryCached(Guid organizationId, ReferenceCatalogSnapshot reference, IReadOnlyList<string> keys, AuthorityCatalogHeads current)
    {
        if (!cache.TryGetValue(organizationId, out var entry) || !ReferenceEquals(entry.Reference, reference) || time.GetUtcNow() - entry.VerifiedOn > CacheLifetime)
        {
            return null;
        }

        foreach (var key in keys)
        {
            var head = current.Heads.FirstOrDefault(h => h.CatalogTypeKey == key);
            if (head is null || head.HeadStateName != OrganizationCatalogHeadStates.Finalized || head.PendingCommand is not null
                || !entry.Verified.TryGetValue(key, out var verified) || !verified.Verified
                || verified.Head.HeadRevision != head.HeadRevision || !string.Equals(verified.Head.CommittedPolicyDigestHex, head.CommittedPolicyDigestHex, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        return entry;
    }

    /// <summary>True when the organization's current row-set stamp equals the one read with the cached, verified rows (a read failure: false).</summary>
    private async Task<bool> RowsUnchangedAsync(Guid organizationId, CachedState cached, CancellationToken cancellationToken)
    {
        try
        {
            var stamp = await store.LoadRowSetStampAsync(organizationId, cancellationToken).ConfigureAwait(false);
            return stamp is not null && string.Equals(stamp, cached.Rows.RowSetStamp, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Caches only heads that verified while Finalized without a pending command (a head change, Committed or pending is a miss).</summary>
    private void Remember(Guid organizationId, ReferenceCatalogSnapshot reference, OrganizationCatalogRows rows, Dictionary<string, VerifiedHead> verified)
    {
        var cacheable = verified.Where(v => v.Value.Verified && v.Value.Head.HeadStateName == OrganizationCatalogHeadStates.Finalized && v.Value.Head.PendingCommand is null)
            .ToDictionary(v => v.Key, v => v.Value, StringComparer.Ordinal);
        if (cacheable.Count == 0 || rows.RowSetStamp is null)
        {
            cache.TryRemove(organizationId, out _);
            return;
        }

        cache[organizationId] = new CachedState(reference, rows, cacheable, time.GetUtcNow());
    }

    /// <summary>Drops the cached verified state of an organization (tests; a process that knows its rows changed).</summary>
    public void Invalidate(Guid organizationId) => cache.TryRemove(organizationId, out _);

    /// <summary>All twelve heads and the rows (null rows: the business store could not be read); null when the Authority could not be read.</summary>
    private async Task<(AuthorityCatalogHeads Heads, OrganizationCatalogRows? Rows)?> ReadAsync(DelegatedUserContext? user, Guid organizationId, CancellationToken cancellationToken)
    {
        AuthorityCatalogHeads heads;
        try
        {
            heads = await authority.GetHeadsAsync(user, new OrganizationCatalogHeadsQuery(organizationId), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException)
        {
            return null;
        }
        catch (HttpRequestException)
        {
            return null;
        }

        var markers = heads.Heads.Where(h => h.HeadStateName == OrganizationCatalogHeadStates.Committed && h.CommittedCommandId is not null).Select(h => h.CommittedCommandId!.Value).Distinct().ToList();
        try
        {
            return (heads, await store.LoadOrganizationRowsAsync(organizationId, markers, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (heads, null);
        }
    }

    private async Task ReportMismatchAsync(Guid organizationId, Guid? observerUserId, VerifiedHead head, CancellationToken cancellationToken)
    {
        // Once per (organization, head, revision, observed digest) in the window: repeated requests while the head stays unverified do not
        // write a detection each.
        if (!FirstInWindow($"{organizationId:N}:mismatch:{head.HeadKey}:{head.Head.HeadRevision}:{head.ObservedDigestHex}"))
        {
            return;
        }

        await ReportAsync(organizationId, observerUserId, SecurityIncidentTypes.ConfirmedIntegrityMismatch, $"{MismatchCode}:{head.HeadKey}:{head.Head.HeadRevision}", cancellationToken).ConfigureAwait(false);
        try
        {
            // Independent intake (Authority audit stream); the Authority marks the head RecoveryBlocked. Best effort: the head is
            // already unverified for this request either way.
            await authority.ReportIntegrityMismatchAsync(new ReportOrganizationCatalogMismatchRequest(organizationId, head.HeadKey, head.Head.HeadRevision, head.ObservedDigestHex ?? UnencodableDigest, MismatchCode), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException)
        {
        }
        catch (HttpRequestException)
        {
        }
    }

    private async Task ReportOnceAsync(Guid organizationId, Guid? observerUserId, string incidentType, string code, string? condition, CancellationToken cancellationToken)
    {
        if (FirstInWindow($"{organizationId:N}:{condition}"))
        {
            await ReportAsync(organizationId, observerUserId, incidentType, code, cancellationToken).ConfigureAwait(false);
        }
    }

    private bool FirstInWindow(string key)
    {
        var now = time.GetUtcNow();
        while (true)
        {
            if (detections.TryGetValue(key, out var last))
            {
                if (now - last < DetectionWindow)
                {
                    return false;
                }

                if (detections.TryUpdate(key, now, last))
                {
                    return true;
                }
            }
            else if (detections.TryAdd(key, now))
            {
                return true;
            }
        }
    }

    private Task ReportAsync(Guid organizationId, Guid? observerUserId, string incidentType, string code, CancellationToken cancellationToken) =>
        incidents.RecordAsync(new SecurityIncidentObservation(organizationId, observerUserId, Guid.CreateVersion7(), incidentType, null, DetectionSource, SecurityIncidentClassifier.SanitizeCode(code)), cancellationToken);

    private static OrganizationCatalogState Unverified(Guid organizationId, ReferenceCatalogSnapshot? reference, IReadOnlyList<string> keys, string code) =>
        new(organizationId, reference, OrganizationCatalogRows.Empty(organizationId),
            [.. keys.Select(k => new VerifiedHead(k, new AuthorityCatalogHead(k, OrganizationCatalogHeadStates.Missing, 0, null, null, null, null, null, null), false, false, code))]);

    private sealed record CachedState(ReferenceCatalogSnapshot Reference, OrganizationCatalogRows Rows, IReadOnlyDictionary<string, VerifiedHead> Verified, DateTimeOffset VerifiedOn);
}
