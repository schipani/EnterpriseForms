using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;
using EnterpriseForms.Domain.Features.Organizations.Retention;

namespace EnterpriseForms.Application.Features.Organizations.Retention;

/// <summary>Phase C16: configuration of the retention feature (no retention values: those are organization configuration).</summary>
public sealed class RetentionOptions
{
    public const string SectionName = "Retention";

    /// <summary>Items processed per engine call (the worker calls again while a remainder exists).</summary>
    public int ItemsPerCall { get; set; } = 200;

    /// <summary>An undecided proposal expires after this many days (the Authority authorization has its own, equal bound).</summary>
    public int ProposalLifetimeDays { get; set; } = 30;

    /// <summary>C16-AIR-08: run attempts after which a business deletion that keeps failing is recorded for manual review.</summary>
    public int MaximumItemAttempts { get; set; } = 5;

    /// <summary>Worker lease of one run.</summary>
    public int RunLeaseSeconds { get; set; } = 300;
}

/// <summary>Phase C16 (OD-AI-9): pure retention rules (holds, cut-offs, scope digest).</summary>
public static class RetentionRules
{
    public const int MinimumPeriodDays = 1;
    public const int MaximumPeriodDays = 36500;
    public const int MinimumReasonLength = 10;
    public const int MaximumReasonLength = 500;

    /// <summary>Whether an active hold covers the item: an organization hold covers everything, a form hold its records, a record hold its record.</summary>
    public static bool IsHeld(IEnumerable<LegalHold> holds, Guid? formDefinitionId, Guid? formRecordId)
    {
        ArgumentNullException.ThrowIfNull(holds);
        return holds.Any(h => h.HoldStatusName == LegalHoldStates.Active && (h.HoldScopeName == LegalHoldScopes.Organization
            || (h.HoldScopeName == LegalHoldScopes.Form && formDefinitionId is not null && h.FormDefinitionId == formDefinitionId)
            || (h.HoldScopeName == LegalHoldScopes.Record && formRecordId is not null && h.FormRecordId == formRecordId)));
    }

    /// <summary>
    /// The per-category cut-offs of enabled policies at <paramref name="now"/> (reference time strictly before the cut-off is eligible).
    /// No policy, or a disabled one, yields no cut-off: the category retains indefinitely and nothing in it is eligible.
    /// </summary>
    public static Dictionary<string, DateTimeOffset> Cutoffs(IEnumerable<RetentionPolicy> policies, IEnumerable<string> categories, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policies);
        var wanted = categories.ToHashSet(StringComparer.Ordinal);
        return policies.Where(p => p.IsPolicyEnabled && wanted.Contains(p.RetentionCategoryName) && RetentionCategories.Configurable.Contains(p.RetentionCategoryName)
                                   && p.RetentionPeriodDays is >= MinimumPeriodDays and <= MaximumPeriodDays)
            .ToDictionary(p => p.RetentionCategoryName, p => now.AddDays(-p.RetentionPeriodDays), StringComparer.Ordinal);
    }

    public static string SerializeCutoffs(IReadOnlyDictionary<string, DateTimeOffset> cutoffs) =>
        JsonSerializer.Serialize(cutoffs.OrderBy(c => c.Key, StringComparer.Ordinal).ToDictionary(c => c.Key, c => c.Value.UtcDateTime.ToString("O", CultureInfo.InvariantCulture)));

    public static Dictionary<string, DateTimeOffset> ParseCutoffs(string json) =>
        (JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? []).ToDictionary(c => c.Key, c => DateTimeOffset.Parse(c.Value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal), StringComparer.Ordinal);

    /// <summary>The digest the Authority binds: organization, proposal, basis, scope, form and cut-offs, canonical and versioned.</summary>
    public static string ScopeDigestHex(Guid tenantId, Guid proposalId, string basis, string scope, Guid? formDefinitionId, string cutoffsJson)
    {
        var canonical = string.Join('\n', "EnterpriseForms/RetentionPurgeScope/v1", tenantId.ToString("D"), proposalId.ToString("D"), basis, scope, formDefinitionId?.ToString("D") ?? "-", cutoffsJson);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    public static bool IsValidReason(string? text) => text is not null && text.Trim().Length is >= MinimumReasonLength and <= MaximumReasonLength;
}
