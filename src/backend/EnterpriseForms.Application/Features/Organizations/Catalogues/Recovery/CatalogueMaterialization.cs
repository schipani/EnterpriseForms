using System.Security.Cryptography;
using System.Text;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Application.Features.Organizations.Catalogues.State;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Catalogs;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Recovery;

/// <summary>What one materialization attempt did.</summary>
public enum CatalogueMaterializationOutcome
{
    /// <summary>Nothing to materialize (a settings row exists, the head is not Finalized, or the committed body holds no defaults).</summary>
    NotApplicable,

    /// <summary>The rows were created from the Authority's committed body and verified against the committed digest.</summary>
    Materialized,

    /// <summary>Not possible yet (Authority or business database unavailable, the tenant row not yet projected, a concurrent writer): retry later.</summary>
    NotReady,

    /// <summary>The committed body does not fit the verified reference snapshot, or the rebuilt rows do not reproduce the committed digest.</summary>
    Invalid,
}

/// <summary>
/// Phase C14b (AI review B-1, M-3): a NEW organization's <c>ORGANIZATION_DEFAULTS</c> head is registered at onboarding (Platform Console,
/// explicit country) before the business holds an <c>organization_settings</c> row. The missing row is "not yet switched", never tampering:
/// it is created from the Authority's committed body only (workload identity), through the normal row-version path — staged as a candidate,
/// switched and verified against the committed digest in one transaction (<see cref="CatalogueRebuild.RebuildAndSwitchAsync"/>). The body is
/// validated against the verified reference snapshot first (review M-3: no foreign-key failure from an unseeded default). Used by the state
/// provider (on demand, before any verification) and by the recovery worker.
/// </summary>
public static class CatalogueMaterialization
{
    public static async Task<CatalogueMaterializationOutcome> MaterializeDefaultsAsync(IOrganizationCatalogAuthority authority, IOrganizationCatalogueStore store, Guid organizationId,
        AuthorityCatalogHead head, ReferenceCatalogSnapshot reference, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(head);
        ArgumentNullException.ThrowIfNull(reference);
        if (head.CatalogTypeKey != CatalogHeadKeys.OrganizationDefaults || head.HeadStateName != OrganizationCatalogHeadStates.Finalized || head.CommittedPolicyDigestHex is not { } committed)
        {
            return CatalogueMaterializationOutcome.NotApplicable;
        }

        AuthorityCatalogHeadBody body;
        try
        {
            body = await authority.GetHeadBodyAsync(null, new OrganizationCatalogHeadBodyQuery(organizationId, CatalogHeadKeys.OrganizationDefaults), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException)
        {
            return CatalogueMaterializationOutcome.NotReady;
        }

        if (body.HeadRevision != head.HeadRevision)
        {
            return CatalogueMaterializationOutcome.NotReady;
        }

        if (body.Body.OrganizationDefaults is null)
        {
            return CatalogueMaterializationOutcome.NotApplicable;
        }

        if (!string.Equals(OrganizationCatalogBodyBuilder.TryDigestHex(organizationId, body.Body), committed, StringComparison.OrdinalIgnoreCase) || !FitsReference(body.Body, reference))
        {
            return CatalogueMaterializationOutcome.Invalid;
        }

        // The change record id: the command that registered the head (onboarding), so the record is its finalize marker; a record that already
        // exists means the rows were switched once and are missing now — that is for verification to decide, never re-created here.
        var changeId = body.OrganizationCatalogCommandId != Guid.Empty ? body.OrganizationCatalogCommandId : MaterializationChangeId(organizationId, head.HeadRevision);
        try
        {
            await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
            {
                if (await scope.FindChangeAsync(organizationId, changeId, cancellationToken).ConfigureAwait(false) is not null)
                {
                    return CatalogueMaterializationOutcome.NotApplicable;
                }
            }

            var outcome = await CatalogueRebuild.RebuildAndSwitchAsync(store, organizationId, changeId, CatalogChangeKinds.InitialOrganizationDefaults,
                new Dictionary<string, OrganizationCatalogBodyV1>(StringComparer.Ordinal) { [CatalogHeadKeys.OrganizationDefaults] = body.Body },
                new Dictionary<string, string>(StringComparer.Ordinal) { [CatalogHeadKeys.OrganizationDefaults] = committed }, reference, now, cancellationToken).ConfigureAwait(false);
            // Review N-1: another replica materialized concurrently (its record appeared in the rebuild's snapshot): as the pre-check above.
            return outcome.Switched ? CatalogueMaterializationOutcome.Materialized
                : outcome.ChangeRecordExisted ? CatalogueMaterializationOutcome.NotApplicable
                : CatalogueMaterializationOutcome.Invalid;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The tenant row may not be projected yet (foreign key), or another replica materialized concurrently: retry later, no incident.
            return CatalogueMaterializationOutcome.NotReady;
        }
    }

    /// <summary>Review M-3: every default and list configuration of the body names a seeded, verified reference entry.</summary>
    public static bool FitsReference(OrganizationCatalogBodyV1 body, ReferenceCatalogSnapshot reference)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(reference);
        if (body.OrganizationDefaults is { } d)
        {
            if (reference.FindByKey(CatalogTypeKeys.Country, d.DefaultCountryCode) is null || reference.FindByKey(CatalogTypeKeys.TimeZone, d.DefaultIanaTimeZoneId) is null
                || reference.FindByKey(CatalogTypeKeys.Language, d.DefaultLanguageCode) is null || reference.FindByKey(CatalogTypeKeys.DateFormat, d.DefaultDateFormatPresetKey) is null
                || reference.FindByKey(CatalogTypeKeys.NumberFormat, d.DefaultNumberFormatPresetKey) is null
                || (d.DefaultRegionId is { } region && reference.Find(CatalogTypeKeys.Region, region) is null))
            {
                return false;
            }
        }

        // A new organization has no lists of its own: every configured list is a verified global list, every default one of its items.
        return (body.ListConfigurations ?? []).All(c => reference.GlobalListsById.ContainsKey(c.OptionListId)
            && (c.DefaultOptionListItemId is not { } item || (reference.GlobalListItemsById.TryGetValue(item, out var i) && i.OptionListId == c.OptionListId)));
    }

    private static Guid MaterializationChangeId(Guid organizationId, long headRevision)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("catalog-materialize/v1\u001f" + organizationId.ToString("N") + "\u001f" + headRevision.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }
}
