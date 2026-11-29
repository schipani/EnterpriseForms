namespace AuthorizationAuthority.Application.Features.Exports;

/// <summary>
/// Configuration section <c>Exports</c> (WP-0 §8 engineering defaults; PB-09: bounds are configuration values validated at startup and
/// replaced by staging benchmarks). Not production capacity promises.
/// </summary>
public sealed class ExportAuthorizationOptions
{
    public const string SectionName = "Exports";

    /// <summary>At most this many records per export, children included (the approved FieldSearch eligible bound).</summary>
    public int MaximumRecords { get; set; } = 500;

    /// <summary>At most this many document versions per export (checked at Bind publication).</summary>
    public int MaximumDocuments { get; set; } = 1000;

    /// <summary>At most this many selected fields in one request.</summary>
    public int MaximumSelectedFields { get; set; } = 250;

    public int GenerationDeadlineHours { get; set; } = 24;

    /// <summary>The Authority-held Ready lifetime of a published artifact.</summary>
    public int ReadyLifetimeHours { get; set; } = 24;

    public int DownloadAuthorizationLifetimeSeconds { get; set; } = 300;

    /// <summary>Fail closed at startup on an unusable configuration.</summary>
    public static void Validate(ExportAuthorizationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaximumRecords is < 1 or > 500 || options.MaximumDocuments is < 1 or > 1000 || options.MaximumSelectedFields is < 1 or > 250
            || options.GenerationDeadlineHours is < 1 or > 24 || options.ReadyLifetimeHours is < 1 or > 24 || options.DownloadAuthorizationLifetimeSeconds is < 30 or > 300)
        {
            throw new InvalidOperationException("Exports: MaximumRecords 1..500, MaximumDocuments 1..1000, MaximumSelectedFields 1..250, deadlines 1..24 h, download authorization 30..300 s (WP-0 §8 bounds; never larger).");
        }
    }
}
