using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.Organizations.ReferenceCatalog;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;

// Phase C14b (WP-0 §3.1–§3.3, §3.7): the business PostgreSQL port of the Organizations catalogue feature. Business rows are UNTRUSTED: every
// value read here is verified (reference rows against the build-compiled reference-catalog/v1 digests, organization rows against the
// Authority head) before any decision uses it. Implemented in Infrastructure/Features/Organizations.

/// <summary>
/// A field option named by a FIELD_OPTION policy row, with the form it belongs to (the Authority's OD-C14b-9 read condition is per form)
/// and the designer's state. Business rows (unsigned until G21; stated residual).
/// </summary>
public sealed record CatalogFieldOptionFact(Guid FieldOptionId, Guid FieldDefinitionId, Guid FormDefinitionId, string OptionKey, string OptionDisplayText, int OptionSortOrder, bool IsActive, Guid? OptionListItemId);

/// <summary>
/// The organization's headed rows (Effective versions only) read in ONE consistent snapshot (repeatable read), plus the untrusted finalize
/// markers: <see cref="RegisteredChangeIds"/> holds those of the asked change ids whose business change record is <c>Registered</c> (the switch
/// transaction sets it together with the rows, CM-1), and <see cref="ChangeStates"/> the state of every asked change id that exists.
/// </summary>
public sealed record OrganizationCatalogRows(
    Guid OrganizationId,
    IReadOnlyList<OrganizationCatalogOptionPolicy> Policies,
    IReadOnlyList<OrganizationListConfiguration> ListConfigurations,
    IReadOnlyList<ListOptionDependency> Dependencies,
    IReadOnlyList<OptionGeographicAffinity> Affinities,
    OrganizationSetting? Setting,
    IReadOnlyDictionary<Guid, CatalogFieldOptionFact> PolicyFieldOptions,
    IReadOnlyList<OptionList> OrganizationLists,
    IReadOnlyList<OptionListItem> OrganizationListItems,
    IReadOnlySet<Guid> RegisteredChangeIds,
    IReadOnlyDictionary<Guid, string> ChangeStates)
{
    /// <summary>
    /// The row-set stamp read in the SAME snapshot as these rows (see <see cref="IOrganizationCatalogueStore.LoadRowSetStampAsync"/>); null when
    /// the store offers none (then rows verified from this read are never reused by the verified-state cache).
    /// </summary>
    public string? RowSetStamp { get; init; }

    public static OrganizationCatalogRows Empty(Guid organizationId) => new(organizationId, [], [], [], [], null, new Dictionary<Guid, CatalogFieldOptionFact>(), [], [], new HashSet<Guid>(), new Dictionary<Guid, string>());
}

/// <summary>The rows one change staged (any state) and the Effective rows it retires; used by the switch and by recovery.</summary>
public sealed record OrganizationCatalogChangeRows(
    OrganizationCatalogChange Change,
    IReadOnlyList<OrganizationCatalogOptionPolicy> StagedPolicies,
    IReadOnlyList<OrganizationListConfiguration> StagedListConfigurations,
    IReadOnlyList<ListOptionDependency> StagedDependencies,
    IReadOnlyList<OptionGeographicAffinity> StagedAffinities,
    OrganizationSettingCandidate? SettingCandidate);

/// <summary>A form's current published version with its option fields (M10 and the FIELD_OPTION listing).</summary>
public sealed record PublishedOptionForm(Guid FormDefinitionId, string FormDefinitionName, Guid FormVersionId, string LayoutJson, IReadOnlyList<CatalogFieldOptionFact> LiveOptions, IReadOnlyDictionary<Guid, string> FieldKeys);

public interface IOrganizationCatalogueStore
{
    /// <summary>Every global reference row (reference tables, names, global affinities, global lists and items, global dependencies).</summary>
    Task<ReferenceCatalogData> LoadReferenceCatalogAsync(CancellationToken cancellationToken);

    /// <summary>The organization's Effective headed rows and the requested markers, in one repeatable-read snapshot.</summary>
    Task<OrganizationCatalogRows> LoadOrganizationRowsAsync(Guid organizationId, IReadOnlyCollection<Guid> markerChangeIds, CancellationToken cancellationToken);

    /// <summary>
    /// The organization's own option lists and their items — the part of <see cref="OrganizationCatalogRows"/> no catalogue head covers (C2 list
    /// content, unsigned until G21). Read on every request even when the verified head-covered rows come from the verified-state cache.
    /// </summary>
    async Task<(IReadOnlyList<OptionList> Lists, IReadOnlyList<OptionListItem> Items)> LoadOrganizationListsAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var rows = await LoadOrganizationRowsAsync(organizationId, [], cancellationToken).ConfigureAwait(false);
        return (rows.OrganizationLists, rows.OrganizationListItems);
    }

    /// <summary>
    /// Stage B fix (AC-C14b-02 with the review M-4 cache): a cheap stamp of EVERY row version of the organization's headed tables (policies,
    /// list configurations, dependencies, affinities, the settings row and the change records), in any state. It is NOT a trust decision: it
    /// only decides whether rows verified earlier may be reused. Any insert, update or delete (hostile or legitimate) changes it, so the next
    /// request reads and verifies the rows again and a hostile write is detected on that request, not only after the cache lifetime. Null
    /// means "no stamp" (never a cache hit).
    /// </summary>
    Task<string?> LoadRowSetStampAsync(Guid organizationId, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    /// <summary>Field options of the organization's forms (tenant ownership through the form definition), with their form.</summary>
    Task<IReadOnlyDictionary<Guid, CatalogFieldOptionFact>> FindFieldOptionsAsync(Guid organizationId, IReadOnlyCollection<Guid> fieldOptionIds, CancellationToken cancellationToken);

    /// <summary>Every form of the organization that has a current published version, with its live field options (bounded by the organization's form count).</summary>
    Task<IReadOnlyList<PublishedOptionForm>> LoadPublishedOptionFormsAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>
    /// Stage B fix (scenario 5, review M-3): per requested form of the organization, the layouts of EVERY published version up to the current
    /// one (the Application reads their option snapshots): what a caller with a DIRECT design grant may restrict (the Authority admits any
    /// registered publication's options for a designer and repeats that decision at prepare and commit). A create_record-only caller stays
    /// limited to the current version (m-1). Default: none (callers fall back to the current published version).
    /// </summary>
    Task<IReadOnlyDictionary<Guid, IReadOnlyList<string>>> LoadPublishedLayoutHistoryAsync(Guid organizationId, IReadOnlyCollection<Guid> formDefinitionIds, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<Guid, IReadOnlyList<string>>>(new Dictionary<Guid, IReadOnlyList<string>>());

    /// <summary>
    /// Phase C14b (§3.8 impact counts, organization administration data): per stored natural key (IANA zone id, date or number preset key,
    /// language code), how many members of the organization hold it as an <c>Explicit</c> preference of <paramref name="catalogTypeKey"/>
    /// (TIME_ZONE, DATE_FORMAT, NUMBER_FORMAT or LANGUAGE; other types are never preferences). Counts only; no user is named. Null when not
    /// supported by the store (the counts are then not reported).
    /// </summary>
    Task<IReadOnlyDictionary<string, int>?> CountExplicitPreferencesAsync(Guid organizationId, string catalogTypeKey, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, int>?>(null);

    /// <summary>Changes of the organization still in state <c>Staged</c> (recovery input).</summary>
    Task<IReadOnlyList<OrganizationCatalogChange>> FindStagedChangesAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>
    /// Review m-E (C14b final fix; recovery input): changes of the organization in state <c>RecoveryBlocked</c> whose rows were never released —
    /// they still hold Staged row versions or a Staged settings candidate, or retirement marks on Effective rows. Such a change was marked
    /// RecoveryBlocked locally while the Authority block did not arrive; when the Authority later holds its command RecoveryBlocked (for example
    /// through an integrity mismatch report on its head) the reconciler releases the rows, so a later operator reconciliation rebuild of the same
    /// rows never collides with them. Bounded: a released change is no longer returned.
    /// </summary>
    Task<IReadOnlyList<OrganizationCatalogChange>> FindUnreleasedBlockedChangesAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>Organizations that hold at least one business tenant row (bootstrap candidates; the Authority decides).</summary>
    Task<IReadOnlyList<Guid>> ListOrganizationIdsAsync(CancellationToken cancellationToken);

    Task<IOrganizationCatalogueScope> BeginScopeAsync(CancellationToken cancellationToken);
}

/// <summary>One business transaction of the catalogue feature.</summary>
public interface IOrganizationCatalogueScope : IAsyncDisposable
{
    Task<OrganizationCatalogChange?> FindChangeByIdempotencyAsync(Guid organizationId, string idempotencyKeyDigest, CancellationToken cancellationToken);

    Task<OrganizationCatalogChange?> FindChangeAsync(Guid organizationId, Guid organizationCatalogChangeId, CancellationToken cancellationToken);

    /// <summary>The change, the rows it staged and (for the switch) loaded for update.</summary>
    Task<OrganizationCatalogChangeRows?> LoadChangeRowsAsync(Guid organizationId, Guid organizationCatalogChangeId, CancellationToken cancellationToken);

    /// <summary>The organization's Effective headed rows inside this transaction (the switch verifies them before commit).</summary>
    Task<OrganizationCatalogRows> LoadOrganizationRowsAsync(Guid organizationId, CancellationToken cancellationToken);

    /// <summary>Stages a change: inserts the change record and its Staged rows and marks the Effective rows it replaces (retired_by).</summary>
    Task StageAsync(OrganizationCatalogChange change, OrganizationCatalogStagedRows rows, CancellationToken cancellationToken);

    /// <summary>
    /// The switch (CM-1): the Effective rows the change retired become Superseded and are persisted FIRST, then its Staged rows become
    /// Effective (PD-1: <see cref="CatalogRowVersions.SupersedeRetired"/> then <see cref="CatalogRowVersions.ActivateStaged"/>, so a
    /// replacement with the same natural key never collides with the row it replaces), its settings candidate is copied into
    /// <c>organization_settings</c>, and the change record becomes <c>Registered</c> (the untrusted finalize marker).
    /// </summary>
    Task SwitchAsync(Guid organizationId, Guid organizationCatalogChangeId, Guid? resolvedByUserId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Abandons an uncommitted change: Staged rows become Abandoned, the rows it retired are released, the change becomes Abandoned.</summary>
    Task AbandonAsync(Guid organizationId, Guid organizationCatalogChangeId, Guid? resolvedByUserId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>Marks a committed change RecoveryBlocked (business triage; the Authority holds the authoritative state).</summary>
    Task MarkRecoveryBlockedAsync(Guid organizationId, Guid organizationCatalogChangeId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// PD-1 follow-up (AC-02): once the Authority holds the change's command RecoveryBlocked, its row versions can never be switched. Its
    /// Staged rows (and Staged settings candidate) are tombstoned as Abandoned and the retirement marks it set on Effective rows are released,
    /// whether or not its change record still exists, so a later operator reconciliation rebuild of the same rows never collides with them
    /// (<c>uq_*_staged</c>, the "already retired" refusal). Rows are never deleted; Superseded rows are final and untouched. Idempotent.
    /// Called only after the Authority confirmed the block (a block that did not arrive keeps the rows for the next switch attempt).
    /// </summary>
    Task ReleaseBlockedChangeRowsAsync(Guid organizationId, Guid organizationCatalogChangeId, DateTimeOffset now, CancellationToken cancellationToken);

    /// <summary>
    /// Creates the organization's <c>organization_settings</c> row from the Authority's committed ORGANIZATION_DEFAULTS body when the
    /// organization has none (a NEW organization whose defaults head was registered at onboarding). Never overwrites an existing row.
    /// Returns false when a row already exists.
    /// </summary>
    Task<bool> InsertOrganizationSettingIfAbsentAsync(Guid organizationId, string defaultCountryCode, Guid? defaultRegionId, string defaultIanaTimeZoneId, string defaultLanguageCode, string defaultDateFormatPresetKey, string defaultNumberFormatPresetKey, DateTimeOffset now, CancellationToken cancellationToken);

    void AddAuditEvent(AuditEvent auditEvent);

    /// <summary>Writes the pending changes inside the (uncommitted) transaction so later reads of this scope see them.</summary>
    Task FlushAsync(CancellationToken cancellationToken);

    Task CommitAsync(CancellationToken cancellationToken);
}

/// <summary>
/// PD-1 (C14b): a store failure that is expected to pass on a retry — a concurrent writer on the same rows (serialization failure, deadlock,
/// lock timeout, an Effective row already retired by another pending change: <see cref="IsConflict"/>) or a transient server or connection
/// failure (review m-C: an administrator shutdown or crash shutdown, a server that cannot accept connections yet, too many connections or
/// another resource exhaustion, any connection exception).
/// The store translates exactly these; every other store failure (a constraint violation, a schema refusal) propagates unchanged and is
/// treated as an unexpected, deterministic failure: never reported to the client as <c>CATALOG_POLICY_PENDING</c>.
/// </summary>
public sealed class CatalogueStoreRetryableException(string reasonCode, bool isConflict, Exception? inner = null)
    : Exception("catalogue store failure (retryable): " + reasonCode, inner)
{
    /// <summary>A stable nonsensitive code (no values, no constraint detail).</summary>
    public string ReasonCode { get; } = reasonCode;

    /// <summary>True for a concurrent writer on the same rows; false for a transient store or connection failure.</summary>
    public bool IsConflict { get; } = isConflict;
}

/// <summary>The rows a change stages, plus the Effective rows (by id) it retires.</summary>
public sealed record OrganizationCatalogStagedRows(
    IReadOnlyList<OrganizationCatalogOptionPolicy> Policies,
    IReadOnlyList<OrganizationListConfiguration> ListConfigurations,
    IReadOnlyList<ListOptionDependency> Dependencies,
    IReadOnlyList<OptionGeographicAffinity> Affinities,
    OrganizationSettingCandidate? SettingCandidate,
    IReadOnlyCollection<Guid> RetiredPolicyIds,
    IReadOnlyCollection<Guid> RetiredListConfigurationIds,
    IReadOnlyCollection<Guid> RetiredDependencyIds,
    IReadOnlyCollection<Guid> RetiredAffinityIds);
