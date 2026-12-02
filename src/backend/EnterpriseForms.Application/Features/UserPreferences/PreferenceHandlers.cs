using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Organizations;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.State;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Domain.Features.UserPreferences;

namespace EnterpriseForms.Application.Features.UserPreferences;

/// <summary>
/// Personal regional preferences (C8 M3, PG-007). Only the caller's own row in the caller's organization is ever read or
/// written: no user id is accepted from the client. A missing row means OrganizationDefault for all four. Presentation only.
/// Phase C14b (WP-0 §3.6; re-review m-2): Explicit values are validated against the verified reference snapshot AND the organization's
/// availability policy. Because every PUT rewrites all four values, a still-held disabled Explicit value blocks the save (422
/// <c>PREFERENCE_VALUE_DISABLED</c>, per-setting field path) until it is replaced or the mode changes; switching away from Explicit is always
/// allowed and BrowserDefault is stored unchanged. While a head the save validates against is Committed but not Finalized the save is refused
/// with <c>CATALOG_POLICY_PENDING</c>. Residual (stated, §3.7.3): a policy change committed between this check and the business commit is not
/// fenced; the saved value is then simply a held disabled value (shown as such, blocking the next save). Reads return each stored Explicit
/// value's <c>availabilityStatus</c> (omitted for a type that cannot be verified); the stored value is never changed.
/// </summary>
public sealed class PreferenceHandlers(IBusinessStore store, OrganizationCatalogStateProvider stateProvider, TimeProvider clock)
{
    private static readonly string[] Modes = ["OrganizationDefault", "BrowserDefault", "Explicit"];

    private static readonly string[] Heads = [CatalogTypeKeys.TimeZone, CatalogTypeKeys.DateFormat, CatalogTypeKeys.NumberFormat, CatalogTypeKeys.Language];

    public async Task<UserPreferencesResponse> GetAsync(RequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        UserPreference? preference;
        OrganizationSetting? organization;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            preference = await scope.FindUserPreferenceAsync(context.OrganizationId, context.LocalUserId, cancellationToken).ConfigureAwait(false);
            organization = await scope.FindOrganizationSettingAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
        }

        var state = await stateProvider.GetStateAsync(context.ToDelegatedUser(), context.OrganizationId, Heads, context.LocalUserId, cancellationToken).ConfigureAwait(false);
        return WithStatuses(ToResponse(preference, organization), preference, state);
    }

    public async Task<UserPreferencesResponse> UpdateAsync(RequestContext context, UpdateUserPreferencesRequest request, long? expectedRevision, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        ValidateModes(request);
        var explicitHeads = Explicit(request).Select(e => e.Type).ToArray();
        var state = await stateProvider.GetStateAsync(context.ToDelegatedUser(), context.OrganizationId, Heads, context.LocalUserId, cancellationToken).ConfigureAwait(false);
        if (explicitHeads.Length > 0)
        {
            state.RequireSettledForBusinessOnlyCheck(explicitHeads);
        }

        ValidateExplicitValues(request, state);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        await scope.EnsureTenantAndUserProjectionAsync(context.OrganizationId, context.LocalUserId, context.IssuerUri, context.SubjectIdentifier, context.DisplayName, cancellationToken).ConfigureAwait(false);
        var preference = await scope.FindUserPreferenceAsync(context.OrganizationId, context.LocalUserId, cancellationToken).ConfigureAwait(false);
        var currentRevision = preference?.PreferenceRevision ?? 0;
        if (expectedRevision is { } expected && expected != currentRevision)
        {
            throw new BusinessException("PREFERENCE_REVISION_CONFLICT", 412, "your preferences were changed elsewhere; reload");
        }

        var now = clock.GetUtcNow();
        if (preference is null)
        {
            preference = new UserPreference { UserPreferenceId = Guid.CreateVersion7(), TenantId = context.OrganizationId, UserId = context.LocalUserId, PreferenceRevision = 0, PreferenceCreatedOn = now };
            scope.AddUserPreference(preference);
        }

        preference.TimeZonePreferenceMode = request.TimeZonePreferenceMode;
        preference.IanaTimeZoneId = request.IanaTimeZoneId;
        preference.DateFormatPreferenceMode = request.DateFormatPreferenceMode;
        preference.DateFormatPresetKey = request.DateFormatPresetKey;
        preference.NumberFormatPreferenceMode = request.NumberFormatPreferenceMode;
        preference.NumberFormatPresetKey = request.NumberFormatPresetKey;
        preference.LanguagePreferenceMode = request.LanguagePreferenceMode;
        preference.LanguageCode = request.LanguageCode;
        preference.PreferenceRevision++;
        preference.PreferenceModifiedOn = now;
        // Metadata carries modes only (never browser-detected values, which are not stored).
        AuditRecorder.Record(scope, context, clock, "Preferences", AuditActions.UserPreferencesUpdated, "personal regional preferences updated", targetEntityType: "user_preferences", targetEntityId: preference.UserPreferenceId,
            metadata: new { revision = preference.PreferenceRevision, timeZone = request.TimeZonePreferenceMode, dateFormat = request.DateFormatPreferenceMode, numberFormat = request.NumberFormatPreferenceMode, language = request.LanguagePreferenceMode });
        var organization = await scope.FindOrganizationSettingAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return WithStatuses(ToResponse(preference, organization), preference, state);
    }

    public static UserPreferencesResponse ToResponse(UserPreference? p, OrganizationSetting? organization) =>
        new(p?.TimeZonePreferenceMode ?? "OrganizationDefault", p?.IanaTimeZoneId, p?.DateFormatPreferenceMode ?? "OrganizationDefault", p?.DateFormatPresetKey,
            p?.NumberFormatPreferenceMode ?? "OrganizationDefault", p?.NumberFormatPresetKey, p?.LanguagePreferenceMode ?? "OrganizationDefault", p?.LanguageCode,
            p?.PreferenceRevision ?? 0, RegionalSettingsHandlers.ToResponse(organization));

    /// <summary>The current availability of each stored Explicit value (null when not Explicit or when the type cannot be verified).</summary>
    public static UserPreferencesResponse WithStatuses(UserPreferencesResponse response, UserPreference? preference, IOrganizationCatalogState state)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(state);
        string? Status(string? mode, string? value, string type) => mode == "Explicit" && value is not null ? state.ResolveReferenceEntry(type, value).StatusCode : null;
        return response with
        {
            TimeZoneAvailabilityStatus = Status(preference?.TimeZonePreferenceMode, preference?.IanaTimeZoneId, CatalogTypeKeys.TimeZone),
            DateFormatAvailabilityStatus = Status(preference?.DateFormatPreferenceMode, preference?.DateFormatPresetKey, CatalogTypeKeys.DateFormat),
            NumberFormatAvailabilityStatus = Status(preference?.NumberFormatPreferenceMode, preference?.NumberFormatPresetKey, CatalogTypeKeys.NumberFormat),
            LanguageAvailabilityStatus = Status(preference?.LanguagePreferenceMode, preference?.LanguageCode, CatalogTypeKeys.Language),
        };
    }

    private static IEnumerable<(string Type, string Value, string FieldKey, string Code)> Explicit(UpdateUserPreferencesRequest r)
    {
        if (r.TimeZonePreferenceMode == "Explicit" && r.IanaTimeZoneId is not null)
        {
            yield return (CatalogTypeKeys.TimeZone, r.IanaTimeZoneId, "ianaTimeZoneId", "INVALID_TIME_ZONE");
        }

        if (r.DateFormatPreferenceMode == "Explicit" && r.DateFormatPresetKey is not null)
        {
            yield return (CatalogTypeKeys.DateFormat, r.DateFormatPresetKey, "dateFormatPresetKey", "INVALID_DATE_FORMAT");
        }

        if (r.NumberFormatPreferenceMode == "Explicit" && r.NumberFormatPresetKey is not null)
        {
            yield return (CatalogTypeKeys.NumberFormat, r.NumberFormatPresetKey, "numberFormatPresetKey", "INVALID_NUMBER_FORMAT");
        }

        if (r.LanguagePreferenceMode == "Explicit" && r.LanguageCode is not null)
        {
            yield return (CatalogTypeKeys.Language, r.LanguageCode, "languageCode", "INVALID_LANGUAGE");
        }
    }

    /// <summary>Unknown keys keep their pre-C14b codes; a known but disabled value is PREFERENCE_VALUE_DISABLED naming every such setting.</summary>
    private static void ValidateExplicitValues(UpdateUserPreferencesRequest request, OrganizationCatalogState state)
    {
        var disabled = new List<string>();
        foreach (var (type, value, fieldKey, code) in Explicit(request))
        {
            if (state.Reference?.FindByKey(type, value) is null)
            {
                throw new BusinessException(code, 422, "the explicit value is not in the catalogue");
            }

            if (!state.ResolveReferenceEntry(type, value).IsAvailable)
            {
                disabled.Add(fieldKey);
            }
        }

        if (disabled.Count > 0)
        {
            // WP-A1 contract: ORGANIZATION_OPTION_DISABLED with reason PREFERENCE_VALUE_DISABLED; the settings are named in field_keys.
            throw new BusinessException("ORGANIZATION_OPTION_DISABLED", 422, "a preference holds a value the organization disabled; choose another value")
            {
                FieldKeys = disabled,
                Reason = ErrorReason.Of("PREFERENCE_VALUE_DISABLED"),
            };
        }
    }

    private static void ValidateModes(UpdateUserPreferencesRequest r)
    {
        Check(r.TimeZonePreferenceMode, r.IanaTimeZoneId, "time zone");
        Check(r.DateFormatPreferenceMode, r.DateFormatPresetKey, "date format");
        Check(r.NumberFormatPreferenceMode, r.NumberFormatPresetKey, "number format");
        Check(r.LanguagePreferenceMode, r.LanguageCode, "language");
    }

    private static void Check(string? mode, string? value, string label)
    {
        if (mode is null || !Modes.Contains(mode))
        {
            throw new BusinessException("INVALID_REQUEST", 422, $"the {label} mode must be OrganizationDefault, BrowserDefault or Explicit") { Reason = ErrorReason.Of("PREFERENCE_MODE_INVALID").Code("preference", label.Replace(' ', '_')) };
        }

        if (mode == "Explicit")
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                throw new BusinessException("INVALID_REQUEST", 422, $"an explicit {label} needs a value") { Reason = ErrorReason.Of("EXPLICIT_VALUE_REQUIRED").Code("preference", label.Replace(' ', '_')) };
            }
        }
        else if (value is not null)
        {
            throw new BusinessException("INVALID_REQUEST", 422, $"a {label} value is only allowed in Explicit mode") { Reason = ErrorReason.Of("VALUE_ONLY_IN_EXPLICIT_MODE").Code("preference", label.Replace(' ', '_')) };
        }
    }
}

/// <summary>Read-only catalog projections (C8 M3). Authentication only: the catalog is public reference data, never tenant data.</summary>
public static class CatalogHandlers
{
    public static CountryCatalogResponse Countries() => new(RegionalCatalog.Version, RegionalCatalog.Countries);

    public static TimeZoneCatalogResponse TimeZones(string? organizationCountryCode)
    {
        var country = RegionalCatalog.IsCountry(organizationCountryCode) ? organizationCountryCode : null;
        return new TimeZoneCatalogResponse(RegionalCatalog.Version, country, RegionalCatalog.TimeZonesFor(country));
    }

    public static LanguageCatalogResponse Languages() => new(RegionalCatalog.Version, RegionalCatalog.Languages);

    public static DateFormatCatalogResponse DateFormats() => new(RegionalCatalog.Version, RegionalCatalog.DatePresets);

    public static NumberFormatCatalogResponse NumberFormats() => new(RegionalCatalog.Version, RegionalCatalog.NumberPresets);
}
