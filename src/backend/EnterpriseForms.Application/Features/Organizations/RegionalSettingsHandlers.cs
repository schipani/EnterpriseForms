using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Commands;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Lookups;
using EnterpriseForms.Application.Features.Organizations.Catalogues.State;
using EnterpriseForms.Application.Features.UserPreferences;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Catalogs;
using AuthorityKinds = EnterpriseForms.Application.Common.Authority.OrganizationCatalogCommandKinds;
using Codes = EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions.OrganizationCatalogErrorCodes;

namespace EnterpriseForms.Application.Features.Organizations;

/// <summary>
/// Organization regional defaults (C8 M3, PG-043). Reading is open to every member (the personal preferences page needs the defaults).
/// Phase C14b (WP-0 §3.6, §3.7.3; delta review M6, m11): a save is an Authority-anchored command on the <c>ORGANIZATION_DEFAULTS</c> head
/// (If-Match = that head's revision; the other validated heads — REGION, COUNTRY, TIME_ZONE, LANGUAGE, DATE_FORMAT, NUMBER_FORMAT — in
/// <c>ExpectedHeadRevisions</c>, multi-head CAS). Defaults must be enabled for the organization, the region must contain the country, the
/// reason is optional plain text. The values stay presentation configuration: they never touch stored instants, authorization, encryption or
/// search. <c>DefaultRegionId</c>: absent or null keeps the stored region (older clients never send it); the empty GUID clears it.
/// </summary>
public sealed class RegionalSettingsHandlers(
    IBusinessStore store,
    IAuthorizationAuthorityClient authority,
    OrganizationCatalogStateProvider stateProvider,
    CatalogueCommandExecutor executor,
    TimeProvider clock)
{
    /// <summary>The heads a settings save validates against (M6).</summary>
    public static readonly IReadOnlyList<string> ValidatedHeads =
        [CatalogHeadKeys.OrganizationDefaults, CatalogTypeKeys.Region, CatalogTypeKeys.Country, CatalogTypeKeys.TimeZone, CatalogTypeKeys.Language, CatalogTypeKeys.DateFormat, CatalogTypeKeys.NumberFormat];

    public async Task<OrganizationSettingsResponse> GetAsync(RequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        OrganizationSetting? setting;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            setting = await scope.FindOrganizationSettingAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
        }

        var state = await stateProvider.GetStateAsync(context.ToDelegatedUser(), context.OrganizationId, ValidatedHeads, context.LocalUserId, cancellationToken).ConfigureAwait(false);

        // Head revisions are offered only when verified: a save against an unverified head fails closed anyway.
        var revisions = ValidatedHeads.Where(state.IsVerified).ToDictionary(k => k, state.HeadRevision, StringComparer.Ordinal);
        var regionCode = setting?.DefaultRegionId is { } region ? state.Reference?.Find(CatalogTypeKeys.Region, region)?.Key : null;
        return ToResponse(setting) with { DefaultRegionCode = regionCode, HeadRevisions = revisions.Count > 0 ? revisions : null };
    }

    /// <param name="expectedRevision">If-Match: the <c>ORGANIZATION_DEFAULTS</c> head revision.</param>
    public Task<OrganizationSettingsResponse> UpdateAsync(RequestContext context, UpdateOrganizationSettingsRequest request, long expectedRevision, CancellationToken cancellationToken) =>
        executor.AuditRefusalsAsync(context, AuditActions.OrganizationSettingsUpdated, () => UpdateCoreAsync(context, request, expectedRevision, cancellationToken));
    private async Task<OrganizationSettingsResponse> UpdateCoreAsync(RequestContext context, UpdateOrganizationSettingsRequest request, long expectedRevision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var decision = await authority.CheckPermissionAsync(context.ToDelegatedUser(),
            new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), ProtectedAction.ManageOrganizationSettings), cancellationToken).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            throw new BusinessException("FORBIDDEN", 403, "organization owner role required");
        }

        if (request.DefaultCountryCode is null || request.DefaultIanaTimeZoneId is null || request.DefaultLanguageCode is null || request.DefaultDateFormatPresetKey is null || request.DefaultNumberFormatPresetKey is null)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "every default is required") { Reason = ErrorReason.Of("ORGANIZATION_DEFAULTS_REQUIRED") };
        }

        var reason = CatalogueValidation.Reason(request.ReasonText, required: false);
        var expected = new Dictionary<string, long>(request.ExpectedHeadRevisions ?? new Dictionary<string, long>(), StringComparer.Ordinal) { [CatalogHeadKeys.OrganizationDefaults] = expectedRevision };
        var digest = CatalogueCommandExecutor.RequestDigest(new { request.DefaultCountryCode, request.DefaultIanaTimeZoneId, request.DefaultLanguageCode, request.DefaultDateFormatPresetKey, request.DefaultNumberFormatPresetKey, request.DefaultRegionId, reason, expected = expected.OrderBy(e => e.Key, StringComparer.Ordinal) });

        // The settings route carries no Idempotency-Key: the key is bound to the request digest (which includes the expected revisions), so
        // an identical retry of a committed save replays it and a save against another revision is a new command.
        await executor.ExecuteAsync(context, "settings:" + digest, digest, ValidatedHeads, (state, changeId) => Task.FromResult(Plan(context, state, changeId, request, reason, expected)), cancellationToken).ConfigureAwait(false);
        return await GetAsync(context, cancellationToken).ConfigureAwait(false);
    }

    private CatalogueCommandPlan? Plan(RequestContext context, OrganizationCatalogState state, Guid changeId, UpdateOrganizationSettingsRequest request, string? reason, IReadOnlyDictionary<string, long> expected)
    {
        var reference = state.Reference!;
        var (before, _, _) = CatalogueLookupHandlers.OrganizationContext(state);
        var region = request.DefaultRegionId switch
        {
            null => before.DefaultRegionId,
            { } id when id == Guid.Empty => null,
            { } id => id,
        };
        foreach (var (type, key) in new[]
                 {
                     (CatalogTypeKeys.Country, request.DefaultCountryCode), (CatalogTypeKeys.TimeZone, request.DefaultIanaTimeZoneId), (CatalogTypeKeys.Language, request.DefaultLanguageCode),
                     (CatalogTypeKeys.DateFormat, request.DefaultDateFormatPresetKey), (CatalogTypeKeys.NumberFormat, request.DefaultNumberFormatPresetKey),
                 })
        {
            if (reference.FindByKey(type, key) is null)
            {
                throw UnknownDefault(type);
            }

            // BL-LANG-01: a language the platform did not permit is refused with its own code (a permitted one awaiting enablement is "disabled").
            if (type == CatalogTypeKeys.Language && !state.IsLanguagePermitted(key))
            {
                throw Catalogues.CatalogueErrors.LanguageNotPermitted();
            }

            // Every default must be globally active and enabled for the organization (§4G; PG-043 "Cannot set disabled default").
            if (!state.ResolveReferenceEntry(type, key).IsAvailable)
            {
                throw new BusinessException(Codes.OrganizationDefaultDisabled, 422, "a default is not available for the organization");
            }
        }

        if (region is { } r && (reference.Find(CatalogTypeKeys.Region, r) is null || state.IsDisabled(CatalogTypeKeys.Region, r)))
        {
            throw new BusinessException(Codes.OrganizationDefaultDisabled, 422, "the default region is not available for the organization");
        }

        var after = new CatalogDefaults(request.DefaultCountryCode, region, request.DefaultIanaTimeZoneId, request.DefaultLanguageCode, request.DefaultDateFormatPresetKey, request.DefaultNumberFormatPresetKey);
        if (after == before && state.Rows.Setting is not null)
        {
            return null;
        }

        var disabled = new HashSet<CatalogEntryReference>(state.Rows.Policies.Where(p => !p.IsOptionEnabled).Select(CatalogTypedReferences.Read).OfType<CatalogEntryReference>());
        CataloguePolicyHandlers.RequireOrganizationRules(reference, disabled, after, state.Rows.ListConfigurations);
        var now = clock.GetUtcNow();
        var candidateRows = state.Rows with { Setting = CataloguePolicyHandlers.SettingOf(state.Rows, after) };
        return new CatalogueCommandPlan(AuthorityKinds.OrganizationSettingsUpdate, CatalogChangeKinds.OrganizationDefaults, ValidatedHeads,
            new Dictionary<string, OrganizationCatalogBodyV1>(StringComparer.Ordinal) { [CatalogHeadKeys.OrganizationDefaults] = OrganizationCatalogBodyBuilder.Build(CatalogHeadKeys.OrganizationDefaults, candidateRows, reference) },
            new Catalogues.Ports.OrganizationCatalogStagedRows([], [], [], [], CataloguePolicyHandlers.CandidateOf(context, changeId, state.Rows, after, now), [], [], [], []),
            reason, expected,
            [new CatalogueAuditEntry(AuditActions.OrganizationSettingsUpdated, "organization regional defaults updated", CataloguePolicyHandlers.SettingsAudit(reference, before, after, state.Rows.Setting), "organization_settings", state.Rows.Setting?.OrganizationSettingId)]);
    }

    private static BusinessException UnknownDefault(string type) => type switch
    {
        CatalogTypeKeys.Country => new BusinessException("INVALID_COUNTRY", 422, "the default country is not in the catalogue (Europe is a region: choose a country)"),
        CatalogTypeKeys.TimeZone => new BusinessException("INVALID_TIME_ZONE", 422, "the default time zone is not a supported IANA zone"),
        CatalogTypeKeys.Language => new BusinessException("INVALID_LANGUAGE", 422, "the default language is not supported"),
        CatalogTypeKeys.DateFormat => new BusinessException("INVALID_DATE_FORMAT", 422, "the default date format preset is not in the catalogue"),
        _ => new BusinessException("INVALID_NUMBER_FORMAT", 422, "the default number format preset is not in the catalogue"),
    };

    public static OrganizationSettingsResponse ToResponse(OrganizationSetting? setting) =>
        setting is null
            ? new OrganizationSettingsResponse(RegionalCatalog.DefaultCountryCode, RegionalCatalog.DefaultTimeZoneId, RegionalCatalog.DefaultLanguageCode, RegionalCatalog.DefaultDatePresetKey, RegionalCatalog.DefaultNumberPresetKey, 0, true, RegionalCatalog.Version)
            : new OrganizationSettingsResponse(setting.DefaultCountryCode, setting.DefaultIanaTimeZoneId, setting.DefaultLanguageCode, setting.DefaultDateFormatPresetKey, setting.DefaultNumberFormatPresetKey, setting.OrganizationSettingRevision, false, RegionalCatalog.Version, setting.DefaultRegionId);
}
