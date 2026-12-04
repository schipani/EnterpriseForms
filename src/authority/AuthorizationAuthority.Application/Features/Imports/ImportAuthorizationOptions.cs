namespace AuthorizationAuthority.Application.Features.Imports;

/// <summary>
/// Configuration section <c>Imports</c> (WP-0 §3.11, §8 engineering defaults; PB-09: bounds are configuration values validated at
/// startup and replaced by staging benchmarks). Not production capacity promises.
/// </summary>
public sealed class ImportAuthorizationOptions
{
    public const string SectionName = "Imports";

    /// <summary>At most this many approved items (roots and children) per import.</summary>
    public int MaximumItems { get; set; } = 2000;

    /// <summary>At most this many document entries (versions) per import (the archive entry bound).</summary>
    public int MaximumDocumentEntries { get; set; } = 10000;

    /// <summary>At most this many distinct documents per record (§3.11 "Documents per record").</summary>
    public int MaximumDocumentsPerRecord { get; set; } = 100;

    /// <summary>The upload limit of one document (UploadLimits, 500 MiB).</summary>
    public long MaximumDocumentBytes { get; set; } = 500L * 1024 * 1024;

    /// <summary>Approval lifetime.</summary>
    public int ApprovalLifetimeHours { get; set; } = 24;

    /// <summary>The single bounded extension a rebind may add.</summary>
    public int RebindExtensionHours { get; set; } = 24;

    /// <summary>Phase C17 (review C17-M7): how long a migration import's identity mapping approval covers its ownership transfers (1..720 hours).</summary>
    /// <remarks>C17 re-review R-7: 24 hours by default (the import authorization's lifetime), not a week.</remarks>
    public int IdentityMappingApprovalLifetimeHours { get; set; } = 24;

    /// <summary>Maximum parent nesting of an imported tree (the effective-ownership walk bound).</summary>
    public int MaximumTreeDepth { get; set; } = 8;

    /// <summary>
    /// Phase C16 (OD-AI-10): a record registration without accepted content may be abandoned only this long after its registration
    /// (organization configuration in hours, 1..8760; an import-registered record additionally needs its import authorization ended).
    /// </summary>
    public int RegistrationAbandonmentMinimumAgeHours { get; set; } = 24;

    /// <summary>Fail closed at startup on an unusable configuration.</summary>
    public static void Validate(ImportAuthorizationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaximumItems is < 1 or > 2000 || options.MaximumDocumentEntries is < 0 or > 10000 || options.MaximumDocumentsPerRecord is < 0 or > 100
            || options.MaximumDocumentBytes is < 1 or > 500L * 1024 * 1024 || options.ApprovalLifetimeHours is < 1 or > 24
            || options.RebindExtensionHours is < 0 or > 24 || options.MaximumTreeDepth is < 1 or > 8 || options.RegistrationAbandonmentMinimumAgeHours is < 1 or > 8760
            || options.IdentityMappingApprovalLifetimeHours is < 1 or > 720)
        {
            throw new InvalidOperationException("Imports: MaximumItems 1..2000, MaximumDocumentEntries 0..10000, MaximumDocumentsPerRecord 0..100, MaximumDocumentBytes 1..500 MiB, ApprovalLifetimeHours 1..24, RebindExtensionHours 0..24, MaximumTreeDepth 1..8, RegistrationAbandonmentMinimumAgeHours 1..8760, IdentityMappingApprovalLifetimeHours 1..720 (WP-0 §3.11/§8 bounds; never larger).");
        }
    }
}
