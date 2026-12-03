namespace EnterpriseForms.Domain.Features.Organizations;

// Phase C14b (WP-0 §3.2, §3.3, §3.7): organization availability policies and organization catalogue configuration. Only the
// OrganizationOwner changes these rows, and only through an Authority-anchored command (prepare → stage candidate row versions → Authority
// commit with the expected head revisions and candidate digests → resolve). Row versions are never deleted and never edited in place:
// a change inserts Staged versions and marks the versions it replaces (RetiredBy…); resolving Registered makes the staged versions
// Effective and the replaced ones Superseded; resolving Abandoned marks the staged versions Abandoned and releases the replaced ones.
// Only Effective versions are ever read as policy, and only after their digest equals the Authority head (G21 §4.10).

/// <summary>The lifecycle of one row version of an Authority-headed catalogue table.</summary>
public static class CatalogRowVersionStates
{
    /// <summary>Written by a pending change; invisible to every reader.</summary>
    public const string Staged = "Staged";

    /// <summary>The current version (global seeded rows are always Effective).</summary>
    public const string Effective = "Effective";

    /// <summary>Replaced or removed by a registered change; kept as history.</summary>
    public const string Superseded = "Superseded";

    /// <summary>Written by a change that was abandoned; never became effective.</summary>
    public const string Abandoned = "Abandoned";

    public static readonly IReadOnlyList<string> All = [Staged, Effective, Superseded, Abandoned];

    /// <summary>The only transitions the schema guard admits (the same list as the database trigger).</summary>
    public static bool CanTransition(string from, string to) => (from, to) switch
    {
        (Staged, Effective) => true,
        (Staged, Abandoned) => true,
        (Effective, Superseded) => true,
        _ => false,
    };
}

/// <summary>The business-side record of one Authority-anchored catalogue change (C-188 shape).</summary>
public static class CatalogChangeStates
{
    public const string Staged = "Staged";
    public const string Registered = "Registered";
    public const string Abandoned = "Abandoned";

    /// <summary>
    /// The stored rows match neither the pending nor the committed digest (G21 §4.3.3, C-191): nothing is resolved, regenerated or
    /// discarded; only a separately authorized repair procedure (not implemented) can end it. Final for the runtime role.
    /// </summary>
    public const string RecoveryBlocked = "RecoveryBlocked";

    public static readonly IReadOnlyList<string> All = [Staged, Registered, Abandoned, RecoveryBlocked];

    public static bool CanTransition(string from, string to) => from == Staged && to is Registered or Abandoned or RecoveryBlocked;
}

/// <summary>What a catalogue change does (one change may move several heads atomically).</summary>
public static class CatalogChangeKinds
{
    public const string OptionPolicies = "OptionPolicies";
    public const string ListConfigurations = "ListConfigurations";
    public const string ListDependencies = "ListDependencies";
    public const string OptionAffinities = "OptionAffinities";
    public const string OrganizationDefaults = "OrganizationDefaults";

    /// <summary>Platform Console onboarding (OD-C14b-8): the organization's first <c>ORGANIZATION_DEFAULTS</c> head.</summary>
    public const string InitialOrganizationDefaults = "InitialOrganizationDefaults";

    public static readonly IReadOnlyList<string> All = [OptionPolicies, ListConfigurations, ListDependencies, OptionAffinities, OrganizationDefaults, InitialOrganizationDefaults];
}

/// <summary>A row version of an Authority-headed catalogue table.</summary>
public interface ICatalogRowVersion
{
    /// <summary>Null only for global seeded rows (dependencies and affinities), which are always Effective and never staged.</summary>
    Guid? TenantId { get; }

    string RowVersionStateName { get; set; }

    Guid? StagedByOrganizationCatalogChangeId { get; set; }

    Guid? RetiredByOrganizationCatalogChangeId { get; set; }

    DateTimeOffset? RowVersionResolvedOn { get; set; }
}

/// <summary>Pure rules of row versions (mirrored by the CHECK constraints and the schema-owned guard trigger).</summary>
public static class CatalogRowVersions
{
    /// <summary>The shape rule of a stored row version.</summary>
    public static bool IsWellFormed(ICatalogRowVersion row)
    {
        ArgumentNullException.ThrowIfNull(row);
        if (!CatalogRowVersionStates.All.Contains(row.RowVersionStateName, StringComparer.Ordinal))
        {
            return false;
        }

        if (row.TenantId is null)
        {
            return row.RowVersionStateName == CatalogRowVersionStates.Effective && row.StagedByOrganizationCatalogChangeId is null && row.RetiredByOrganizationCatalogChangeId is null;
        }

        return row.StagedByOrganizationCatalogChangeId is not null
            && row.RowVersionStateName switch
            {
                CatalogRowVersionStates.Superseded => row.RetiredByOrganizationCatalogChangeId is not null,
                CatalogRowVersionStates.Staged or CatalogRowVersionStates.Abandoned => row.RetiredByOrganizationCatalogChangeId is null,
                _ => row.RetiredByOrganizationCatalogChangeId != row.StagedByOrganizationCatalogChangeId,
            };
    }

    /// <summary>The rows a reader may use: Effective versions only.</summary>
    public static IEnumerable<T> EffectiveOnly<T>(IEnumerable<T> rows) where T : ICatalogRowVersion =>
        rows.Where(r => r.RowVersionStateName == CatalogRowVersionStates.Effective);

    /// <summary>
    /// PD-1 (C14b), first phase of the switch of change <paramref name="changeId"/>: every Effective row it retires becomes Superseded. The
    /// store MUST persist this phase (one flush) before <see cref="ActivateStaged"/>: the partial unique indexes on the Effective natural key
    /// (<c>uq_*_effective</c>) are checked per statement, and a staged replacement with the same natural key (a reordered dependency, a
    /// re-toggled policy, a re-saved list configuration or affinity) would otherwise collide with the row it replaces whenever the
    /// activation statement happens to run first. Returns how many rows changed.
    /// </summary>
    public static int SupersedeRetired(IEnumerable<ICatalogRowVersion> rows, Guid changeId)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var count = 0;
        foreach (var row in rows.Where(r => r.RowVersionStateName == CatalogRowVersionStates.Effective && r.RetiredByOrganizationCatalogChangeId == changeId))
        {
            row.RowVersionStateName = CatalogRowVersionStates.Superseded;
            count++;
        }

        return count;
    }

    /// <summary>
    /// PD-1 (C14b), second phase of the switch of change <paramref name="changeId"/> (after <see cref="SupersedeRetired"/> was persisted):
    /// every row it staged becomes Effective. Returns how many rows changed.
    /// </summary>
    public static int ActivateStaged(IEnumerable<ICatalogRowVersion> rows, Guid changeId, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var count = 0;
        foreach (var row in rows.Where(r => r.RowVersionStateName == CatalogRowVersionStates.Staged && r.StagedByOrganizationCatalogChangeId == changeId))
        {
            row.RowVersionStateName = CatalogRowVersionStates.Effective;
            row.RowVersionResolvedOn = now;
            count++;
        }

        return count;
    }

    /// <summary>
    /// The rows that would be effective if change <paramref name="changeId"/> were registered: today's Effective rows not retired by it,
    /// plus the rows it staged. Used to compute a pending digest (recovery compares stored rows with pending and committed digests).
    /// </summary>
    public static IEnumerable<T> AsIfRegistered<T>(IEnumerable<T> rows, Guid changeId) where T : ICatalogRowVersion =>
        rows.Where(r => (r.RowVersionStateName == CatalogRowVersionStates.Effective && r.RetiredByOrganizationCatalogChangeId != changeId)
            || (r.RowVersionStateName == CatalogRowVersionStates.Staged && r.StagedByOrganizationCatalogChangeId == changeId));
}

/// <summary>
/// §4G <c>OrganizationCatalogOptionPolicies</c>: an organization's enabled/disabled state of one catalogue entry. Absent row = enabled if
/// globally active (no allowlist mode; existing organizations start with no rows).
/// </summary>
public sealed class OrganizationCatalogOptionPolicy : ICatalogTypedReference, ICatalogRowVersion
{
    public Guid OrganizationCatalogOptionPolicyId { get; set; }

    public Guid TenantId { get; set; }

    Guid? ICatalogRowVersion.TenantId => TenantId;

    public string CatalogTypeKey { get; set; } = string.Empty;

    public Guid? GeographicRegionId { get; set; }

    public Guid? CountryId { get; set; }

    public Guid? AdministrativeDivisionId { get; set; }

    public Guid? TimeZoneCatalogId { get; set; }

    public Guid? SupportedLanguageId { get; set; }

    public Guid? DateFormatPresetId { get; set; }

    public Guid? NumberFormatPresetId { get; set; }

    public Guid? OptionListItemId { get; set; }

    /// <summary>OD-C14b-9 C overlay: narrows a field-bound option; never enables a designer-deactivated one.</summary>
    public Guid? FieldOptionId { get; set; }

    public bool IsOptionEnabled { get; set; } = true;

    /// <summary>The OrganizationOwner's reason (Internal classification; NFC, no markup, at most 500 characters).</summary>
    public string? PolicyReasonText { get; set; }

    /// <summary>Monotonic per (organization, entry): 1 for the first version, +1 for each replacing version.</summary>
    public long PolicyRevision { get; set; } = 1;

    public DateTimeOffset PolicyModifiedOn { get; set; }

    public Guid PolicyModifiedByUserId { get; set; }

    public string RowVersionStateName { get; set; } = CatalogRowVersionStates.Staged;

    public Guid? StagedByOrganizationCatalogChangeId { get; set; }

    public Guid? RetiredByOrganizationCatalogChangeId { get; set; }

    public DateTimeOffset? RowVersionResolvedOn { get; set; }
}

/// <summary>
/// §4F <c>OrganizationListConfigurations</c>: an organization's default item and list-level enablement for a global or own list.
/// <c>IsListEnabled = false</c> hides the list from new bindings and pickers but never erases per-option policies.
/// </summary>
public sealed class OrganizationListConfiguration : ICatalogRowVersion
{
    public Guid OrganizationListConfigurationId { get; set; }

    /// <summary>
    /// Review B-3: the identifier the canonical body (and so the Authority digest) carries for this configuration when it differs from the row
    /// version's own id. Null for every ordinarily staged version (the body then carries <see cref="OrganizationListConfigurationId"/>); set
    /// only by a rebuild from an Authority body, which stages a FRESH row version (new id) that must reproduce the body's identifier exactly.
    /// </summary>
    public Guid? CanonicalOrganizationListConfigurationId { get; set; }

    /// <summary>The identifier the canonical body carries for this configuration.</summary>
    public Guid DigestOrganizationListConfigurationId => CanonicalOrganizationListConfigurationId ?? OrganizationListConfigurationId;

    public Guid TenantId { get; set; }

    Guid? ICatalogRowVersion.TenantId => TenantId;

    public Guid OptionListId { get; set; }

    public Guid? DefaultOptionListItemId { get; set; }

    public bool IsListEnabled { get; set; } = true;

    public long ListConfigurationRevision { get; set; } = 1;

    public DateTimeOffset CreatedOn { get; set; }

    public Guid CreatedByUserId { get; set; }

    public string RowVersionStateName { get; set; } = CatalogRowVersionStates.Staged;

    public Guid? StagedByOrganizationCatalogChangeId { get; set; }

    public Guid? RetiredByOrganizationCatalogChangeId { get; set; }

    public DateTimeOffset? RowVersionResolvedOn { get; set; }
}

/// <summary>
/// §4F <c>ListOptionDependencies</c>: parent list item → allowed child list item (Country → subdivision). Global rows (null tenant) are
/// seeded and build-verified; organization rows are managed in PG-045. Parent and child belong to different lists of a compatible scope;
/// no self reference, no cycle (<see cref="ListDependencyRules"/>).
/// </summary>
public sealed class ListOptionDependency : ICatalogRowVersion
{
    public Guid ListOptionDependencyId { get; set; }

    /// <summary>Review B-3: see <see cref="OrganizationListConfiguration.CanonicalOrganizationListConfigurationId"/>.</summary>
    public Guid? CanonicalListOptionDependencyId { get; set; }

    /// <summary>The identifier the canonical body carries for this dependency.</summary>
    public Guid DigestListOptionDependencyId => CanonicalListOptionDependencyId ?? ListOptionDependencyId;

    public Guid ParentOptionListItemId { get; set; }

    public Guid ChildOptionListItemId { get; set; }

    public Guid? TenantId { get; set; }

    public int DependencySortOrder { get; set; }

    public long DependencyRevision { get; set; } = 1;

    public DateTimeOffset CreatedOn { get; set; }

    /// <summary>Null for seeded global rows.</summary>
    public Guid? CreatedByUserId { get; set; }

    public string RowVersionStateName { get; set; } = CatalogRowVersionStates.Staged;

    public Guid? StagedByOrganizationCatalogChangeId { get; set; }

    public Guid? RetiredByOrganizationCatalogChangeId { get; set; }

    public DateTimeOffset? RowVersionResolvedOn { get; set; }
}

/// <summary>
/// §4F <c>OptionGeographicAffinities</c>: a catalogue entry's affinity to exactly one country or region. Global rows are seeded and
/// build-verified; organization rows (§4F "optional tenant-scoped override") are Authority-headed row versions.
/// </summary>
public sealed class OptionGeographicAffinity : ICatalogTypedReference, ICatalogRowVersion
{
    public Guid OptionGeographicAffinityId { get; set; }

    /// <summary>Review B-3: see <see cref="OrganizationListConfiguration.CanonicalOrganizationListConfigurationId"/>.</summary>
    public Guid? CanonicalOptionGeographicAffinityId { get; set; }

    /// <summary>The identifier the canonical body carries for this affinity.</summary>
    public Guid DigestOptionGeographicAffinityId => CanonicalOptionGeographicAffinityId ?? OptionGeographicAffinityId;

    public Guid? TenantId { get; set; }

    public string CatalogTypeKey { get; set; } = string.Empty;

    public Guid? GeographicRegionId { get; set; }

    public Guid? CountryId { get; set; }

    public Guid? AdministrativeDivisionId { get; set; }

    public Guid? TimeZoneCatalogId { get; set; }

    public Guid? SupportedLanguageId { get; set; }

    public Guid? DateFormatPresetId { get; set; }

    public Guid? NumberFormatPresetId { get; set; }

    public Guid? OptionListItemId { get; set; }

    /// <summary>Never set (field options carry no affinity).</summary>
    public Guid? FieldOptionId { get; set; }

    /// <summary>Target country (exactly one of this and <see cref="AffinityGeographicRegionId"/>).</summary>
    public Guid? AffinityCountryId { get; set; }

    public Guid? AffinityGeographicRegionId { get; set; }

    /// <summary>Lower is closer.</summary>
    public int AffinityPriority { get; set; } = 1;

    /// <summary>Why the affinity exists (for example <c>intl_locale_tag en-CA</c>); provenance, never displayed to end users.</summary>
    public string? AffinityBasisText { get; set; }

    public long AffinityRevision { get; set; } = 1;

    public string RowVersionStateName { get; set; } = CatalogRowVersionStates.Effective;

    public Guid? StagedByOrganizationCatalogChangeId { get; set; }

    public Guid? RetiredByOrganizationCatalogChangeId { get; set; }

    public DateTimeOffset? RowVersionResolvedOn { get; set; }
}

/// <summary>
/// The business record of one Authority-anchored organization catalogue change (§3.7). Its id is the operation id sent to the Authority;
/// the candidate head entries (head key, expected head revision, candidate digest) are what the Authority commit binds. Business rows are
/// untrusted hints: the Authority head decides (G21 §4.10).
/// </summary>
public sealed class OrganizationCatalogChange
{
    public Guid OrganizationCatalogChangeId { get; set; }

    public Guid TenantId { get; set; }

    public string CatalogChangeKindName { get; set; } = string.Empty;

    /// <summary>JSON array of <c>{"headKey","expectedHeadRevision","candidateDigestHex"}</c> objects, ordinal by head key.</summary>
    public string CandidateHeadEntriesJson { get; set; } = "[]";

    /// <summary>SHA-256 (lower-case hex) of the caller's idempotency key bound to the request digest.</summary>
    public string IdempotencyKeyDigest { get; set; } = string.Empty;

    public string? ChangeReasonText { get; set; }

    public string ChangeStateName { get; set; } = CatalogChangeStates.Staged;

    /// <summary>The Authority security command that committed or resolved the change, once known.</summary>
    public Guid? AuthoritySecurityCommandId { get; set; }

    public DateTimeOffset ChangeStagedOn { get; set; }

    public Guid ChangeStagedByUserId { get; set; }

    public DateTimeOffset? ChangeResolvedOn { get; set; }

    public Guid? ChangeResolvedByUserId { get; set; }

    /// <summary>
    /// Review m-D (C14b final fix): the business success audit envelope of the change (correlation identifier and the command's audit entries:
    /// ids, codes and counts only, never values or reason text), written once at staging. Whichever switch makes the change current (the
    /// request itself or the recovery reconciler) emits it in its switch transaction, so a change completed by recovery is audited exactly
    /// once. Null for changes without audit entries (operator reconciliation rebuilds, records staged before this column existed).
    /// </summary>
    public string? SuccessAuditEntriesJson { get; set; }
}

/// <summary>
/// The staged candidate of an <c>ORGANIZATION_DEFAULTS</c> change: the next organization defaults, invisible until the change is
/// registered (then copied into <see cref="OrganizationSetting"/>, whose row stays the one current defaults row per organization).
/// </summary>
public sealed class OrganizationSettingCandidate
{
    public Guid OrganizationSettingCandidateId { get; set; }

    public Guid TenantId { get; set; }

    public Guid OrganizationCatalogChangeId { get; set; }

    public string DefaultCountryCode { get; set; } = string.Empty;

    public Guid? DefaultRegionId { get; set; }

    public string DefaultIanaTimeZoneId { get; set; } = string.Empty;

    public string DefaultLanguageCode { get; set; } = string.Empty;

    public string DefaultDateFormatPresetKey { get; set; } = string.Empty;

    public string DefaultNumberFormatPresetKey { get; set; } = string.Empty;

    /// <summary>The <see cref="OrganizationSetting.OrganizationSettingRevision"/> the candidate replaces (0 when no row exists yet).</summary>
    public long ExpectedSettingRevision { get; set; }

    public string CandidateStateName { get; set; } = OrganizationSettingCandidateStates.Staged;

    public DateTimeOffset CandidateStagedOn { get; set; }

    public Guid CandidateStagedByUserId { get; set; }

    public DateTimeOffset? CandidateResolvedOn { get; set; }
}

/// <summary>States of an <see cref="OrganizationSettingCandidate"/>.</summary>
public static class OrganizationSettingCandidateStates
{
    public const string Staged = "Staged";
    public const string Registered = "Registered";
    public const string Abandoned = "Abandoned";

    public static readonly IReadOnlyList<string> All = [Staged, Registered, Abandoned];

    public static bool CanTransition(string from, string to) => from == Staged && to is Registered or Abandoned;
}
