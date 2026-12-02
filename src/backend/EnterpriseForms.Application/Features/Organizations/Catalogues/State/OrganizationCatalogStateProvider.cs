using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.SecurityOperations;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.State;

/// <summary>
/// Phase C14b (WP-0 §3.7.3; re-review CM-1, CM-2): the organization state provider and the effective availability provider.
/// <list type="number">
/// <item>One batched Authority head read for the requested keys (bootstrap state, head states, committed and previous digests, committed
/// command ids). Authority unavailable or the organization not bootstrapped: every requested head is unverified (fail closed).</item>
/// <item>The organization's Effective rows and the untrusted finalize markers, read in ONE repeatable-read snapshot.</item>
/// <item>Per head: Finalized → the rows must reproduce the committed digest; Committed → the committed digest when the marker names the
/// committed command id, otherwise the previous digest (never both silently); Missing or RecoveryBlocked → unverified.</item>
/// <item>A mismatch is re-checked once against fresh heads and rows (a concurrent commit/switch is not tampering); a confirmed mismatch is
/// reported to the Authority's independent intake (which blocks the head) and to the business triage store, and the head is unverified.</item>
/// </list>
/// No silent repair, no re-registration of current rows, no decision from BusinessDb alone.
/// </summary>
public sealed class OrganizationCatalogStateProvider(
    IOrganizationCatalogAuthority authority,
    IOrganizationCatalogueStore store,
    IReferenceCatalogSnapshotProvider referenceProvider,
    ISecurityIncidentRecorder incidents) : IOrganizationCatalogAvailabilityProvider
{
    public const string DetectionSource = "OrganizationCatalogVerification";

    async Task<IOrganizationCatalogState> IOrganizationCatalogAvailabilityProvider.GetStateAsync(DelegatedUserContext? user, Guid organizationId, IReadOnlyCollection<string> headKeys, CancellationToken cancellationToken) =>
        await GetStateAsync(user, organizationId, headKeys, null, cancellationToken).ConfigureAwait(false);

    /// <summary>The concrete state (catalogue feature use). <paramref name="observerUserId"/> labels incidents (null for the workload).</summary>
    public async Task<OrganizationCatalogState> GetStateAsync(DelegatedUserContext? user, Guid organizationId, IReadOnlyCollection<string> headKeys, Guid? observerUserId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(headKeys);
        if (organizationId == Guid.Empty || headKeys.Count == 0 || headKeys.Any(k => !CatalogHeadKeys.IsKnown(k)))
        {
            throw new ArgumentException("a known, non-empty head key set and an organization are required", nameof(headKeys));
        }

        var keys = headKeys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        var reference = await referenceProvider.GetAsync(cancellationToken).ConfigureAwait(false);
        if (reference is not null && !reference.IsFullyVerified)
        {
            foreach (var table in reference.UnverifiedTables)
            {
                await ReportAsync(organizationId, observerUserId, SecurityIncidentTypes.ConfirmedIntegrityMismatch, "CATALOG_REFERENCE_UNVERIFIED:" + table, cancellationToken).ConfigureAwait(false);
            }
        }

        var first = await ReadAsync(user, organizationId, keys, cancellationToken).ConfigureAwait(false);
        if (first is null || reference is null)
        {
            return Unverified(organizationId, reference, keys, "CATALOG_SOURCE_UNAVAILABLE");
        }

        var (heads, rows) = first.Value;
        if (!heads.Bootstrapped)
        {
            // On-demand bootstrap (business workload identity, idempotent; the worker sweep stays as the background path): a new organization
            // never waits for the sweep. A refusal (production CATALOG_BOOTSTRAP_NOT_PERMITTED) or an outage keeps the organization fail closed.
            if (await CatalogueBootstrap.TryBootstrapAsync(authority, organizationId, rows, reference, cancellationToken).ConfigureAwait(false) != CatalogueBootstrapOutcome.Refused)
            {
                var again = await ReadAsync(user, organizationId, keys, cancellationToken).ConfigureAwait(false);
                if (again is not null && again.Value.Heads.Bootstrapped)
                {
                    (heads, rows) = again.Value;
                }
            }

            if (!heads.Bootstrapped)
            {
                await ReportAsync(organizationId, observerUserId, SecurityIncidentTypes.OperationalVerificationFailure, "CATALOG_NOT_BOOTSTRAPPED", cancellationToken).ConfigureAwait(false);
                return Unverified(organizationId, reference, keys, "CATALOG_NOT_BOOTSTRAPPED");
            }
        }

        var verified = Verify(keys, heads, rows, reference);
        if (verified.Any(v => !v.Verified && v.FailureCode == MismatchCode))
        {
            // One re-check: a commit and switch may have landed between the head read and the row read.
            var second = await ReadAsync(user, organizationId, keys, cancellationToken).ConfigureAwait(false);
            if (second is not null && second.Value.Heads.Bootstrapped)
            {
                (heads, rows) = second.Value;
                verified = Verify(keys, heads, rows, reference);
            }

            foreach (var mismatch in verified.Where(v => !v.Verified && v.FailureCode == MismatchCode))
            {
                await ReportMismatchAsync(user, organizationId, observerUserId, mismatch, cancellationToken).ConfigureAwait(false);
            }
        }

        return new OrganizationCatalogState(organizationId, reference, rows, verified);
    }

    public const string MismatchCode = "CATALOG_DIGEST_MISMATCH";

    /// <summary>The observed digest reported when the rows cannot even be encoded (malformed rows): 64 zero hex digits, never a real digest.</summary>
    public const string UnencodableDigest = "0000000000000000000000000000000000000000000000000000000000000000";

    /// <summary>The pure per-head verification rule (exposed for tests).</summary>
    public static List<VerifiedHead> Verify(IReadOnlyList<string> keys, AuthorityCatalogHeads heads, OrganizationCatalogRows rows, ReferenceCatalogSnapshot reference)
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

            var markerSelectsCommitted = head.HeadStateName == OrganizationCatalogHeadStates.Finalized
                || (head.CommittedCommandId is { } committed && rows.RegisteredChangeIds.Contains(committed));
            var expected = markerSelectsCommitted ? head.CommittedPolicyDigestHex : head.PreviousPolicyDigestHex;
            var actual = OrganizationCatalogBodyBuilder.TryDigestHex(key, rows, reference);
            var ok = expected is not null && actual is not null && string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);
            result.Add(new VerifiedHead(key, head, ok, markerSelectsCommitted, ok ? null : MismatchCode, actual));
        }

        return result;
    }

    private async Task<(AuthorityCatalogHeads Heads, OrganizationCatalogRows Rows)?> ReadAsync(DelegatedUserContext? user, Guid organizationId, IReadOnlyList<string> keys, CancellationToken cancellationToken)
    {
        AuthorityCatalogHeads heads;
        try
        {
            heads = await authority.GetHeadsAsync(user, new OrganizationCatalogHeadsQuery(organizationId, keys), cancellationToken).ConfigureAwait(false);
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
            return null;
        }
    }

    private async Task ReportMismatchAsync(DelegatedUserContext? user, Guid organizationId, Guid? observerUserId, VerifiedHead head, CancellationToken cancellationToken)
    {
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

    private Task ReportAsync(Guid organizationId, Guid? observerUserId, string incidentType, string code, CancellationToken cancellationToken) =>
        incidents.RecordAsync(new SecurityIncidentObservation(organizationId, observerUserId, Guid.CreateVersion7(), incidentType, null, DetectionSource, SecurityIncidentClassifier.SanitizeCode(code)), cancellationToken);

    private static OrganizationCatalogState Unverified(Guid organizationId, ReferenceCatalogSnapshot? reference, IReadOnlyList<string> keys, string code) =>
        new(organizationId, reference, OrganizationCatalogRows.Empty(organizationId),
            [.. keys.Select(k => new VerifiedHead(k, new AuthorityCatalogHead(k, OrganizationCatalogHeadStates.Missing, 0, null, null, null, null, null, null), false, false, code))]);
}
