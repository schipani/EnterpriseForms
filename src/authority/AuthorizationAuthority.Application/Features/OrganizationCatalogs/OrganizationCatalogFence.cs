using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.OrganizationCatalogs;
using EnterpriseForms.Integrity.Catalogs;

namespace AuthorizationAuthority.Application.Features.OrganizationCatalogs;

/// <summary>
/// Phase C14b (OD-C14b-4 A; delta-review M5, m4): the commit fence of the record content and import writes that validated option
/// availability. Each entry names a head and the registered revision the write validated against. Checked under the organization lock
/// (every catalogue command takes the same lock), at content Prepare, again at content Commit from the fence bound into the operation,
/// and at the import registration: a head whose committed revision is not the fenced one refuses with 409 <c>CATALOG_POLICY_CHANGED</c>
/// (retryable after revalidation); a RecoveryBlocked head with 409
/// <c>CATALOG_RECOVERY_BLOCKED</c>; a missing head with 409 <c>CATALOG_HEAD_MISSING</c>. OPTION_AFFINITY (ordering only) is never fenced.
/// An absent or empty fence means no catalogue validation happened (paths that do not validate availability).
/// </summary>
public static class OrganizationCatalogFence
{
    public const int MaximumEntries = 11;

    /// <summary>The abort reason recorded on a content operation refused at Commit by the fence.</summary>
    public const string ChangedBeforeCommitReason = "CATALOG_POLICY_CHANGED_BEFORE_COMMIT";

    /// <summary>Validates the shape and returns the canonical (sorted) entries, or null when there is no fence.</summary>
    public static IReadOnlyList<CatalogPolicyFenceEntry>? Normalize(IReadOnlyList<CatalogPolicyFenceEntry>? fence)
    {
        if (fence is null || fence.Count == 0)
        {
            return null;
        }

        if (fence.Count > MaximumEntries || fence.Any(e => e is null || !OrganizationCatalogTypeKeys.IsKnown(e.CatalogTypeKey) || e.CatalogTypeKey == OrganizationCatalogTypeKeys.OptionAffinity || e.HeadRevision < 1)
            || fence.Select(e => e.CatalogTypeKey).Distinct(StringComparer.Ordinal).Count() != fence.Count)
        {
            throw new AuthorityException(OrganizationCatalogErrorCodes.BodyInvalid, 422, false, "catalog_policy_fence: distinct known head keys (never OPTION_AFFINITY) with revisions ≥ 1");
        }

        return fence.OrderBy(e => e.CatalogTypeKey, StringComparer.Ordinal).ToList();
    }

    /// <summary>Checks a normalized fence against the heads in force. The caller holds the organization lock.</summary>
    public static async Task RequireAsync(IAuthorityScope scope, Guid organizationId, IReadOnlyList<CatalogPolicyFenceEntry>? fence, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (fence is null || fence.Count == 0)
        {
            return;
        }

        var heads = await scope.OrganizationCatalogs.GetHeadsAsync(organizationId, cancellationToken).ConfigureAwait(false);
        foreach (var entry in fence)
        {
            var head = heads.FirstOrDefault(h => h.CatalogTypeKey == entry.CatalogTypeKey)
                       ?? throw new AuthorityException(OrganizationCatalogErrorCodes.HeadMissing, 409, false, "a fenced catalogue head does not exist");
            if (head.HeadStateName == OrganizationCatalogHeadStates.RecoveryBlocked)
            {
                throw new AuthorityException(OrganizationCatalogErrorCodes.RecoveryBlocked, 409, false, "a fenced catalogue head is RecoveryBlocked");
            }

            // The fenced revision must be the committed one. A Prepared candidate changes nothing in force (CM-1/X-1: reads serve the
            // committed state); a write validated before a commit names the previous revision and is refused.
            if (head.HeadStateName == OrganizationCatalogHeadStates.Committed && head.PreviousPolicyDigest is not null && entry.HeadRevision == head.HeadRevision - 1)
            {
                // Review m-1: validated against the previous revision while the head is Committed and not yet Finalized.
                throw new AuthorityException(OrganizationCatalogErrorCodes.PolicyPending, 409, true, "a catalogue policy the write validated against is being switched; retry after it is finalized");
            }

            if (head.HeadRevision != entry.HeadRevision)
            {
                throw new AuthorityException(OrganizationCatalogErrorCodes.PolicyChanged, 409, true, "a catalogue policy the write validated against changed; revalidate and retry");
            }
        }
    }

    public static string? Serialize(IReadOnlyList<CatalogPolicyFenceEntry>? normalized) => normalized is null ? null : CanonicalJson.Serialize(normalized);

    public static IReadOnlyList<CatalogPolicyFenceEntry>? Deserialize(string? json) =>
        json is null ? null : System.Text.Json.JsonSerializer.Deserialize<List<CatalogPolicyFenceEntry>>(json, CanonicalJson.Options);
}
