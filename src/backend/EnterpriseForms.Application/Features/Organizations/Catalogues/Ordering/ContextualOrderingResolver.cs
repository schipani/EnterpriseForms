using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Ordering;

/// <summary>One candidate of a picker before ordering: identity, stable key, persisted order, the countries and regions it has affinity to.</summary>
public sealed record OrderingCandidate(Guid Id, string Key, int DatabaseSortOrder, IReadOnlyCollection<Guid> AffinityCountryIds, IReadOnlyCollection<Guid> AffinityRegionIds);

/// <summary>A candidate with its context tier.</summary>
public sealed record OrderedCandidate(OrderingCandidate Candidate, int ContextPriority, string ContextReason, int EffectiveSortOrder);

/// <summary>
/// Phase C14b (WP-0 §3.5, §4F "new approved ordering rule"): the one server ordering rule of every picker. Candidates are already filtered
/// (globally active AND organization-enabled AND authorized AND parent-compatible). Order = (context priority, database sort order, stable key),
/// ascending, ordinal key comparison. Tiers: 0 = affinity to the organization's country, 1 = to its region, 2 = everything else. Affinity comes
/// only from trusted catalogue facts (seeded and tenant affinities, zone.tab-sourced zone mappings, a country's own region), never from display
/// text, IP address, browser location or IANA prefixes. The organization default is never moved above its tier; each id appears once.
/// </summary>
public static class ContextualOrderingResolver
{
    public static IReadOnlyList<OrderedCandidate> Order(IEnumerable<OrderingCandidate> candidates, Guid? organizationCountryId, Guid? organizationRegionId, bool applyContext = true)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var tiered = candidates
            .GroupBy(c => c.Id).Select(g => g.First())
            .Select(c =>
            {
                if (applyContext && organizationCountryId is { } country && c.AffinityCountryIds.Contains(country))
                {
                    return (Candidate: c, Priority: 0, Reason: CatalogContextReasons.OrganizationCountry);
                }

                if (applyContext && organizationRegionId is { } region && c.AffinityRegionIds.Contains(region))
                {
                    return (Candidate: c, Priority: 1, Reason: CatalogContextReasons.OrganizationRegion);
                }

                return (Candidate: c, Priority: 2, Reason: CatalogContextReasons.Other);
            })
            .OrderBy(t => t.Priority).ThenBy(t => t.Candidate.DatabaseSortOrder).ThenBy(t => t.Candidate.Key, StringComparer.Ordinal).ThenBy(t => t.Candidate.Id)
            .ToList();
        return [.. tiered.Select((t, index) => new OrderedCandidate(t.Candidate, t.Priority, t.Reason, index))];
    }
}

/// <summary>
/// Opaque cursor of a picker page (PB-06): the offset plus a binding digest of the caller, organization, type, filters and head revision. A
/// cursor of another caller, organization, filter or revision is refused (the client reloads from the first page).
/// </summary>
public static class CatalogCursor
{
    public const int DefaultPageSize = 500;
    public const int MaximumPageSize = 1000;

    public static int PageSize(int? requested) => requested is null ? DefaultPageSize : requested is < 1 or > MaximumPageSize
        ? throw new BusinessException("INVALID_REQUEST", 422, "pageSize must be between 1 and 1000") { Reason = ErrorReason.Of("PAGE_SIZE_INVALID").Number("minimum", 1).Number("maximum", MaximumPageSize) }
        : requested.Value;

    public static string Binding(Guid userId, Guid organizationId, string catalogTypeKey, long revision, params string?[] filters)
    {
        var text = string.Join("\u001f", [userId.ToString("N"), organizationId.ToString("N"), catalogTypeKey, revision.ToString(System.Globalization.CultureInfo.InvariantCulture), .. filters.Select(f => f ?? string.Empty)]);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..32];
    }

    public static string Encode(int offset, string binding) =>
        Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new CursorBody(offset, binding))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The offset of a cursor (0 without one); refuses a malformed or foreign cursor.</summary>
    public static int Decode(string? cursor, string binding)
    {
        if (string.IsNullOrEmpty(cursor))
        {
            return 0;
        }

        try
        {
            var text = cursor.Replace('-', '+').Replace('_', '/');
            text = text.PadRight(text.Length + ((4 - (text.Length % 4)) % 4), '=');
            var body = JsonSerializer.Deserialize<CursorBody>(Convert.FromBase64String(text));
            if (body is not null && body.Offset >= 0 && string.Equals(body.Binding, binding, StringComparison.Ordinal))
            {
                return body.Offset;
            }
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
        }

        throw new BusinessException("INVALID_REQUEST", 422, "the cursor is invalid or belongs to another listing; reload from the first page") { Reason = ErrorReason.Of("CURSOR_INVALID") };
    }

    private sealed record CursorBody(int Offset, string Binding);
}
