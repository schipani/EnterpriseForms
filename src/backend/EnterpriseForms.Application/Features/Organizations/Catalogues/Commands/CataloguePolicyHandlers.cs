using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Lookups;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ordering;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.State;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Catalogs;
using AuthorityKinds = EnterpriseForms.Application.Common.Authority.OrganizationCatalogCommandKinds;
using Codes = EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions.OrganizationCatalogErrorCodes;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.Commands;

/// <summary>
/// Phase C14b (WP-0 §3.2, §3.6, §3.8; OD-C14b-9 C; delta review M3, M6, M10, m11): the OrganizationOwner's availability policies (PG-044).
/// Reads and changes are decided by the Authority (manage_organization_catalog, LANGUAGE: manage_organization_localization; FIELD_OPTION
/// additionally the direct-grant read condition, enforced by the Authority at prepare and commit). Changes run through the
/// <see cref="CatalogueCommandExecutor"/>: verify before change, multi-head CAS, staged rows, Authority commit, switch, finalize. Disabling is
/// never deleting: stored values, published snapshots and option ids are untouched. Absent policy row = enabled; enabling removes the row.
/// </summary>
public sealed class CataloguePolicyHandlers(
    IAuthorizationAuthorityClient authorityClient,
    IOrganizationCatalogAuthority catalogAuthority,
    IOrganizationCatalogueStore store,
    OrganizationCatalogStateProvider stateProvider,
    CatalogueCommandExecutor executor,
    FormReadability readability,
    TimeProvider clock) : IGetCatalogOptionPoliciesHandler, IUpdateCatalogOptionPoliciesHandler, IBulkUpdateCatalogOptionPoliciesHandler
{
    public async Task<CatalogOptionPoliciesResponse> HandleAsync(RequestContext context, string catalogTypeKey, CatalogPolicyQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(query);
        if (!CatalogTypeKeys.IsKnown(catalogTypeKey))
        {
            throw CatalogueErrors.TypeUnknown();
        }

        await RequirePermissionsAsync(context, [catalogTypeKey], false, cancellationToken).ConfigureAwait(false);
        var language = CatalogueLookupHandlers.ValidateLanguage(query.LanguageCode);
        string[] heads = [catalogTypeKey, CatalogHeadKeys.OrganizationDefaults];
        var state = await stateProvider.GetStateAsync(context.ToDelegatedUser(), context.OrganizationId, heads, context.LocalUserId, cancellationToken).ConfigureAwait(false);
        state.RequireVerified(heads);
        var reference = state.Reference!;
        var (defaults, _, _) = CatalogueLookupHandlers.OrganizationContext(state);
        language ??= defaults.DefaultLanguageCode;
        var entries = new List<CatalogOptionPolicyResponse>();
        int? unreadable = null;
        switch (catalogTypeKey)
        {
            case CatalogTypeKeys.ListOption:
                var list = query.OptionListId is { } listId ? state.FindList(listId) : null;
                if (list is null)
                {
                    throw new BusinessException("NOT_FOUND", 404, "option list not found");
                }

                var defaultItem = state.ListDefaultItemId(list.OptionListId);
                var items = list.TenantId is null ? reference.GlobalListItems.Where(i => i.OptionListId == list.OptionListId) : state.Rows.OrganizationListItems.Where(i => i.OptionListId == list.OptionListId);
                // Security review M-1: bindings are counted only over the forms (and, for create_record only, the published options) the caller
                // may read; a form the caller cannot read contributes nothing (neither listed nor counted).
                var bindingForms = await store.LoadPublishedOptionFormsAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
                var bindingAccess = await readability.GetManyAsync(context, bindingForms.Select(f => f.FormDefinitionId), cancellationToken).ConfigureAwait(false);
                var bindings = FormReadability.ReadableOptions(bindingForms, bindingAccess).Where(o => o.OptionListItemId is not null).ToLookup(o => o.OptionListItemId!.Value);
                foreach (var i in items)
                {
                    var active = list.TenantId is not null || i.IsActive;
                    var enabled = !state.IsDisabled(catalogTypeKey, i.OptionListItemId);
                    var (label, _) = i.CountryId is { } c ? reference.Label(CatalogTypeKeys.Country, c, language, i.OptionDisplayText)
                        : i.AdministrativeDivisionId is { } d ? reference.Label(CatalogTypeKeys.AdministrativeDivision, d, language, i.OptionDisplayText) : (i.OptionDisplayText, null);
                    entries.Add(new CatalogOptionPolicyResponse(i.OptionListItemId, i.OptionKey, label, i.OptionSortOrder, active, enabled, defaultItem == i.OptionListItemId,
                        Status(active, enabled), OptionListId: list.OptionListId, FormBindingCount: bindings[i.OptionListItemId].Count(), PolicyModifiedOn: Modified(state, catalogTypeKey, i.OptionListItemId),
                        OptionListName: list.OptionListName));
                }

                break;
            case CatalogTypeKeys.FieldOption:
                var forms = await store.LoadPublishedOptionFormsAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
                var candidateForms = query.FormDefinitionId is { } only ? forms.Where(f => f.FormDefinitionId == only).ToList() : forms.ToList();
                // One readability batch per request (review M-4): the listed forms and the forms of the organization's own restrictions.
                var access = await readability.GetManyAsync(context,
                    candidateForms.Select(f => f.FormDefinitionId).Concat(state.Rows.PolicyFieldOptions.Values.Select(f => f.FormDefinitionId)), cancellationToken).ConfigureAwait(false);
                if (query.FormDefinitionId is not null && candidateForms.Count == 0)
                {
                    // Security m-3: a nonexistent form costs the same Authority read as an unreadable one.
                    await readability.EqualizeTimingAsync(context, cancellationToken).ConfigureAwait(false);
                }

                if (query.FormDefinitionId is not null && (candidateForms.Count == 0 || access[candidateForms[0].FormDefinitionId] == FormReadAccess.None))
                {
                    // An unreadable form is answered exactly like a nonexistent one.
                    throw new BusinessException("NOT_FOUND", 404, "form definition not found");
                }

                var listedDesignForms = candidateForms.Where(f => access[f.FormDefinitionId] == FormReadAccess.Design).Select(f => f.FormDefinitionId).ToList();
                var layoutHistory = listedDesignForms.Count == 0 ? new Dictionary<Guid, IReadOnlyList<string>>() : await store.LoadPublishedLayoutHistoryAsync(context.OrganizationId, listedDesignForms, cancellationToken).ConfigureAwait(false);
                foreach (var form in candidateForms.Where(f => access[f.FormDefinitionId] != FormReadAccess.None))
                {
                    // A designer also sees the options of earlier published versions (still restrictable, scenario 5).
                    var published = FormReadability.RestrictableOptionIds(form, access[form.FormDefinitionId], layoutHistory.GetValueOrDefault(form.FormDefinitionId));
                    var labels = FormReadability.PublishedFieldLabels(form);
                    // Security m-1: option labels come from the published snapshot (a designer's unpublished rename is never shown here).
                    var optionLabels = FormReadability.PublishedOptionLabels(form);
                    // Only options of the registered published version can be restricted (draft-only options are not policy targets; the
                    // Authority refuses them). A create_record-only caller also sees nothing else (M1).
                    foreach (var o in form.LiveOptions.Where(o => published.Contains(o.FieldOptionId)))
                    {
                        var enabled = !state.IsDisabled(catalogTypeKey, o.FieldOptionId);
                        entries.Add(new CatalogOptionPolicyResponse(o.FieldOptionId, o.OptionKey, optionLabels.GetValueOrDefault(o.FieldOptionId) ?? o.OptionDisplayText, o.OptionSortOrder, o.IsActive, enabled, false,
                            !o.IsActive ? OptionAvailabilityStatuses.DeactivatedByDesigner : Status(true, enabled), FormDefinitionId: form.FormDefinitionId, FieldDefinitionId: o.FieldDefinitionId,
                            PolicyModifiedOn: Modified(state, catalogTypeKey, o.FieldOptionId), FormName: form.FormDefinitionName,
                            FieldKey: form.FieldKeys.GetValueOrDefault(o.FieldDefinitionId), FieldLabel: labels.GetValueOrDefault(o.FieldDefinitionId)));
                    }
                }

                // M3: the organization's own restrictions on forms the caller cannot read — a count of policy rows only.
                var readableFormIds = access.Where(a => a.Value != FormReadAccess.None).Select(a => a.Key).ToHashSet();
                unreadable = state.Rows.Policies.Count(p => p.CatalogTypeKey == catalogTypeKey && p.FieldOptionId is { } id && !(state.Rows.PolicyFieldOptions.TryGetValue(id, out var fact) && readableFormIds.Contains(fact.FormDefinitionId)));
                break;
            default:
                var defaultId = DefaultIdOf(state, catalogTypeKey, defaults);
                // Phase C14b (§3.8): member preference usage per entry (organization administration data: counts only, no member named);
                // null for types that are never preferences.
                var preferenceCounts = await store.CountExplicitPreferencesAsync(context.OrganizationId, catalogTypeKey, cancellationToken).ConfigureAwait(false);
                // BL-LANG-01: only the languages the platform permitted for the organization are listed (the others are omitted, not shown
                // disabled); a permitted one the organization has not yet accepted is "awaiting enablement" (not enabled, enable it to use it).
                foreach (var e in reference.EntriesOf(catalogTypeKey).Where(e => query.ParentKey is null || e.ParentKey == query.ParentKey)
                             .Where(e => catalogTypeKey != CatalogTypeKeys.Language || state.IsLanguagePermitted(e.Key)))
                {
                    var enabled = !state.IsDisabled(catalogTypeKey, e.EntryId);
                    var (label, _) = reference.Label(catalogTypeKey, e.EntryId, language, e.Key);
                    var awaiting = catalogTypeKey == CatalogTypeKeys.Language && state.IsLanguageAwaitingEnablement(e.Key);
                    entries.Add(new CatalogOptionPolicyResponse(e.EntryId, e.Key, label, e.DatabaseSortOrder, e.IsGloballyActive, enabled, e.EntryId == defaultId,
                        awaiting ? OptionAvailabilityStatuses.AwaitingEnablement : Status(e.IsGloballyActive, enabled), ParentKey: e.ParentKey, PolicyModifiedOn: Modified(state, catalogTypeKey, e.EntryId),
                        PreferenceReferenceCount: preferenceCounts is null ? null : preferenceCounts.GetValueOrDefault(e.Key)));
                }

                break;
        }

        var filtered = entries
            .Where(e => query.Search is null || e.OptionKey.Contains(query.Search, StringComparison.OrdinalIgnoreCase) || e.Label.Contains(query.Search, StringComparison.CurrentCultureIgnoreCase))
            .Where(e => query.Status is null || (query.Status == "Enabled" ? e.IsOptionEnabled : query.Status == "Disabled" ? !e.IsOptionEnabled : throw new BusinessException("INVALID_REQUEST", 422, "status must be Enabled or Disabled") { Reason = ErrorReason.Of("CATALOG_STATUS_FILTER_INVALID") }))
            .OrderBy(e => e.FormDefinitionId).ThenBy(e => e.FieldDefinitionId).ThenBy(e => e.DatabaseSortOrder).ThenBy(e => e.OptionKey, StringComparer.Ordinal).ThenBy(e => e.CatalogOptionId)
            .ToList();
        var revision = state.HeadRevision(catalogTypeKey);
        var binding = CatalogCursor.Binding(context.LocalUserId, context.OrganizationId, "policies:" + catalogTypeKey, revision, query.Search, query.ParentKey, query.OptionListId?.ToString("N"), query.FormDefinitionId?.ToString("N"), query.Status, language);
        var size = CatalogCursor.PageSize(query.PageSize);
        var offset = CatalogCursor.Decode(query.Cursor, binding);
        return new CatalogOptionPoliciesResponse(catalogTypeKey, state.CatalogVersion, revision, [.. filtered.Skip(offset).Take(size)],
            offset + size < filtered.Count ? CatalogCursor.Encode(offset + size, binding) : null, filtered.Count(e => e.IsOptionEnabled), filtered.Count(e => !e.IsOptionEnabled), true,
            OrganizationCatalogStatementCodes.ImpactDiscoverableRecordsApproximate, unreadable);
    }

    public Task<CatalogPolicyUpdateResponse> HandleAsync(RequestContext context, string catalogTypeKey, UpdateCatalogOptionPoliciesRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken) =>
        executor.AuditRefusalsAsync(context, AuditActions.OrganizationOptionPolicyUpdated, () => UpdateCoreAsync(context, catalogTypeKey, request, expectedPolicyRevision, idempotencyKey, cancellationToken));
    private Task<CatalogPolicyUpdateResponse> UpdateCoreAsync(RequestContext context, string catalogTypeKey, UpdateCatalogOptionPoliciesRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!CatalogTypeKeys.IsKnown(catalogTypeKey))
        {
            throw CatalogueErrors.TypeUnknown();
        }

        var expected = new Dictionary<string, long>(request.ExpectedHeadRevisions ?? new Dictionary<string, long>(), StringComparer.Ordinal) { [catalogTypeKey] = expectedPolicyRevision };
        var bulk = new CatalogPolicyBulkUpdateRequest(
            [.. (request.Changes ?? []).Select(c => new CatalogPolicyEntryChange(catalogTypeKey, c.EntryId, c.IsOptionEnabled))],
            request.ReasonText, expected, request.DefaultReplacement is null ? null : [request.DefaultReplacement]);
        return HandleAsync(context, bulk, idempotencyKey, cancellationToken);
    }

    public Task<CatalogPolicyUpdateResponse> HandleAsync(RequestContext context, CatalogPolicyBulkUpdateRequest request, string idempotencyKey, CancellationToken cancellationToken) =>
        executor.AuditRefusalsAsync(context, AuditActions.OrganizationOptionPolicyUpdated, () => BulkCoreAsync(context, request, idempotencyKey, cancellationToken));
    private async Task<CatalogPolicyUpdateResponse> BulkCoreAsync(RequestContext context, CatalogPolicyBulkUpdateRequest request, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var changes = (request.Changes ?? []).ToList();
        var replacements = (request.DefaultReplacements ?? []).ToList();
        if (changes.Count == 0 && replacements.Count == 0 || changes.Count > CatalogueValidation.MaximumChangesPerCommand
            || changes.Any(c => c is null || !CatalogTypeKeys.IsKnown(c.CatalogTypeKey) || c.EntryId == Guid.Empty)
            || changes.GroupBy(c => (c.CatalogTypeKey, c.EntryId)).Any(g => g.Count() > 1)
            || replacements.Any(r => r is null || !CatalogTypeKeys.IsKnown(r.CatalogTypeKey) || r.CatalogTypeKey == CatalogTypeKeys.FieldOption || r.DefaultOptionId == Guid.Empty || (r.CatalogTypeKey == CatalogTypeKeys.ListOption) != (r.OptionListId is not null)))
        {
            throw new BusinessException("INVALID_REQUEST", 422, "1..2000 distinct changes of known catalogue types (and well-formed default replacements) are required") { Reason = ErrorReason.Of("CATALOG_CHANGES_INVALID").Number("maxCount", CatalogueValidation.MaximumChangesPerCommand) };
        }

        var reason = CatalogueValidation.Reason(request.ReasonText, required: true);
        var types = changes.Select(c => c.CatalogTypeKey).Distinct(StringComparer.Ordinal).ToList();
        var replacesDefaults = replacements.Count > 0;
        await RequirePermissionsAsync(context, [.. types, .. replacements.Select(r => r.CatalogTypeKey)], replacesDefaults, cancellationToken).ConfigureAwait(false);
        var optionTypes = types.Any(t => t is CatalogTypeKeys.FieldOption or CatalogTypeKeys.ListOption);
        var heads = types.Concat([CatalogHeadKeys.OrganizationDefaults]).Concat(optionTypes ? [CatalogTypeKeys.FieldOption, CatalogTypeKeys.ListOption] : [])
            .Concat(replacements.Select(r => r.CatalogTypeKey)).Distinct(StringComparer.Ordinal).ToList();
        var expected = request.ExpectedHeadRevisions ?? new Dictionary<string, long>();
        if (expected.Count == 0)
        {
            throw new BusinessException("PRECONDITION_REQUIRED", 428, "the expected revision of every changed catalogue head is required");
        }

        var requestDigest = CatalogueCommandExecutor.RequestDigest(new { changes = changes.OrderBy(c => c.CatalogTypeKey, StringComparer.Ordinal).ThenBy(c => c.EntryId), replacements, reason, expected = expected.OrderBy(e => e.Key, StringComparer.Ordinal) });

        // BL-LANG-01 (C-245): language entitlement. Enabling a language the platform did not permit is refused; enabling one that is awaiting
        // the organization's acceptance first asks the Authority to clear the flag (idempotent: a retry after a mid-way failure is safe), then
        // the ordinary policy command removes any disabled row. Disabling an awaiting (or non-permitted) language is a no-op.
        var languageChanges = changes.Where(c => c.CatalogTypeKey == CatalogTypeKeys.Language).ToList();
        var accepting = new LanguageAcceptance([], 0);
        var acceptedOnly = new List<CatalogPolicyEntryChange>();
        if (languageChanges.Count > 0)
        {
            (changes, accepting, acceptedOnly) = await PlanLanguageEntitlementAsync(context, changes, languageChanges, cancellationToken).ConfigureAwait(false);
        }

        var accepted = accepting.Languages.Count > 0;

        CatalogueCommandOutcome? outcome = null;
        if (changes.Count > 0 || replacements.Count > 0)
        {
            var planChanges = changes;
            outcome = await executor.ExecuteAsync(context, idempotencyKey, requestDigest, heads,
                (state, changeId) => BuildPlanAsync(context, state, changeId, planChanges, replacements, reason, expected, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (outcome.NoChange && !accepted)
            {
                throw new BusinessException(Codes.CatalogNoChange, 422, "the change does not change anything");
            }
        }

        // Accepting is the LAST step: every other validation (and the policy command) has passed first, so a refused request never leaves
        // a language accepted. A retry after a failure here replays the policy command idempotently and accepts again (idempotent too).
        // (Accept-only requests carry no expected-head check: the Authority checks the entitlement revision, and a retry after a failed accept must not be refused for heads its own policy command advanced.)
        if (accepted)
        {
            await AcceptLanguagesAsync(context, accepting, cancellationToken).ConfigureAwait(false);
        }

        // The response describes the committed state (a fresh verified read; never the request's own claims).
        var after = await stateProvider.GetStateAsync(context.ToDelegatedUser(), context.OrganizationId, [.. types.Concat(replacesDefaults ? [CatalogHeadKeys.OrganizationDefaults] : []).Distinct(StringComparer.Ordinal)], context.LocalUserId, cancellationToken).ConfigureAwait(false);
        var results = types.Select(t =>
        {
            var disabled = after.IsVerified(t) ? after.PolicyDisabledCount(t) : 0;
            var revision = outcome is not null && outcome.HeadRevisions.TryGetValue(t, out var r) ? r : after.IsVerified(t) ? after.HeadRevision(t) : 0;
            var replacement = replacements.FirstOrDefault(x => x.CatalogTypeKey == t);
            return new CatalogPolicyTypeResult(t, revision, changes.Concat(acceptedOnly).Count(c => c.CatalogTypeKey == t), changes.Concat(acceptedOnly).Count(c => c.CatalogTypeKey == t && c.IsOptionEnabled), disabled, replacement?.DefaultOptionId);
        }).ToList();
        return new CatalogPolicyUpdateResponse(results, outcome?.HeadRevisions ?? new Dictionary<string, long>());
    }

    /// <summary>The languages the Authority is asked to accept, with the entitlement revision read with the request.</summary>
    private sealed record LanguageAcceptance(IReadOnlyList<string> Languages, long EntitlementRevision);

    /// <summary>
    /// BL-LANG-01 (C-245): plans the language entitlement for the LANGUAGE changes of a request (reads only; nothing is written here). Returns the
    /// changes the policy command still has to carry (a no-op change is dropped), the languages to accept afterwards, and the accept-only
    /// changes (counted as applied although no policy row changes).
    /// <list type="bullet">
    /// <item>Enabling a language that is not permitted: refused <c>LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION</c> (422), nothing changed.</item>
    /// <item>Enabling an awaiting language: accepted by the Authority after the policy command (delegated manager; the entitlement revision read
    /// with this request is the precondition); a language without a disabled policy row needs no policy change.</item>
    /// <item>Disabling an awaiting or non-permitted language: dropped (nothing to disable; it is already unavailable).</item>
    /// </list>
    /// An unknown language entry is left to the policy command (<c>CATALOG_ENTRY_UNAVAILABLE</c>).
    /// </summary>
    private async Task<(List<CatalogPolicyEntryChange> Changes, LanguageAcceptance Accepting, List<CatalogPolicyEntryChange> AcceptedOnly)> PlanLanguageEntitlementAsync(RequestContext context, List<CatalogPolicyEntryChange> changes, List<CatalogPolicyEntryChange> languageChanges, CancellationToken cancellationToken)
    {
        string[] heads = [CatalogTypeKeys.Language, CatalogHeadKeys.OrganizationDefaults];
        var state = await stateProvider.GetStateAsync(context.ToDelegatedUser(), context.OrganizationId, heads, context.LocalUserId, cancellationToken).ConfigureAwait(false);
        state.RequireVerified(heads);

        var awaiting = new List<string>();
        var acceptedOnly = new List<CatalogPolicyEntryChange>();
        var remaining = changes.ToList();
        foreach (var change in languageChanges)
        {
            if (state.Reference!.Find(CatalogTypeKeys.Language, change.EntryId) is not { } entry)
            {
                continue;
            }

            if (!state.IsLanguagePermitted(entry.Key))
            {
                if (change.IsOptionEnabled)
                {
                    throw CatalogueErrors.LanguageNotPermitted();
                }

                remaining.Remove(change);
                continue;
            }

            if (!state.IsLanguageAwaitingEnablement(entry.Key))
            {
                continue;
            }

            if (!change.IsOptionEnabled)
            {
                remaining.Remove(change);
                continue;
            }

            awaiting.Add(entry.Key);
            if (!state.IsDisabledByPolicy(CatalogTypeKeys.Language, entry.EntryId))
            {
                // Accepting is the whole change: no policy row to remove.
                remaining.Remove(change);
                acceptedOnly.Add(change);
            }
        }

        return (remaining, new LanguageAcceptance(awaiting, state.LanguageEntitlement?.EntitlementRevision ?? 0), acceptedOnly);
    }

    private async Task AcceptLanguagesAsync(RequestContext context, LanguageAcceptance accepting, CancellationToken cancellationToken)
    {
        try
        {
            await catalogAuthority.EnableLanguagesAsync(context.ToDelegatedUser(),
                new EnableOrganizationLanguagesRequest(context.OrganizationId, accepting.Languages, accepting.EntitlementRevision), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw CatalogueErrors.FromAuthority(ex, CatalogTypeKeys.Language);
        }
        catch (HttpRequestException)
        {
            throw CatalogueErrors.AuthorityUnavailable();
        }
    }

    private async Task<CatalogueCommandPlan?> BuildPlanAsync(RequestContext context, OrganizationCatalogState state, Guid changeId, List<CatalogPolicyEntryChange> changes,
        List<CatalogDefaultReplacement> replacements, string? reason, IReadOnlyDictionary<string, long> expected, CancellationToken cancellationToken)
    {
        var reference = state.Reference!;
        var rows = state.Rows;
        var now = clock.GetUtcNow();

        // Entries must exist and be in scope (one refusal code for unknown, foreign and unreadable; no existence signal).
        var fieldOptionIds = changes.Where(c => c.CatalogTypeKey == CatalogTypeKeys.FieldOption).Select(c => c.EntryId).ToList();
        var fieldFacts = await store.FindFieldOptionsAsync(context.OrganizationId, fieldOptionIds, cancellationToken).ConfigureAwait(false);
        if (fieldOptionIds.Count > 0)
        {
            var forms = await store.LoadPublishedOptionFormsAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
            var access = await readability.GetManyAsync(context, fieldFacts.Values.Select(f => f.FormDefinitionId), cancellationToken).ConfigureAwait(false);
            if (fieldOptionIds.Any(id => !fieldFacts.ContainsKey(id)))
            {
                // Security m-3: an unknown option costs the same Authority read as an option of an unreadable form.
                await readability.EqualizeTimingAsync(context, cancellationToken).ConfigureAwait(false);
            }

            // A designer may restrict the options of any published version (a field the current version no longer places, scenario 5).
            var designForms = fieldFacts.Values.Select(f => f.FormDefinitionId).Where(f => access.GetValueOrDefault(f) == FormReadAccess.Design).Distinct().ToList();
            var history = designForms.Count == 0 ? new Dictionary<Guid, IReadOnlyList<string>>() : await store.LoadPublishedLayoutHistoryAsync(context.OrganizationId, designForms, cancellationToken).ConfigureAwait(false);
            foreach (var id in fieldOptionIds)
            {
                // Form ids come from the organization's own rows, never from the request; only published options can be restricted.
                if (!fieldFacts.TryGetValue(id, out var fact) || access.GetValueOrDefault(fact.FormDefinitionId) == FormReadAccess.None
                    || !FormReadability.RestrictableOptionIds(forms.FirstOrDefault(f => f.FormDefinitionId == fact.FormDefinitionId), access.GetValueOrDefault(fact.FormDefinitionId), history.GetValueOrDefault(fact.FormDefinitionId)).Contains(id))
                {
                    throw CatalogueErrors.EntryUnavailable();
                }
            }
        }

        foreach (var change in changes.Where(c => c.CatalogTypeKey != CatalogTypeKeys.FieldOption))
        {
            var known = change.CatalogTypeKey == CatalogTypeKeys.ListOption ? state.FindListItem(change.EntryId) is not null : reference.Find(change.CatalogTypeKey, change.EntryId) is not null;
            if (!known)
            {
                throw CatalogueErrors.EntryUnavailable();
            }
        }

        // Candidate policy rows (absent row = enabled; enabling retires the row, disabling adds a disabled version).
        var newPolicies = new List<OrganizationCatalogOptionPolicy>();
        var retiredPolicies = new List<Guid>();
        var effectiveChanges = new List<CatalogPolicyEntryChange>();
        foreach (var change in changes)
        {
            var existing = rows.Policies.FirstOrDefault(p => p.CatalogTypeKey == change.CatalogTypeKey && CatalogTypedReferences.Read(p)?.EntryId == change.EntryId);
            var currentlyEnabled = existing?.IsOptionEnabled ?? true;
            if (currentlyEnabled == change.IsOptionEnabled && (existing is null || !existing.IsOptionEnabled))
            {
                continue;
            }

            effectiveChanges.Add(change);
            if (existing is not null)
            {
                retiredPolicies.Add(existing.OrganizationCatalogOptionPolicyId);
            }

            if (!change.IsOptionEnabled)
            {
                var policy = new OrganizationCatalogOptionPolicy
                {
                    OrganizationCatalogOptionPolicyId = Guid.CreateVersion7(),
                    TenantId = context.OrganizationId,
                    IsOptionEnabled = false,
                    PolicyReasonText = reason,
                    PolicyRevision = (existing?.PolicyRevision ?? 0) + 1,
                    PolicyModifiedOn = now,
                    PolicyModifiedByUserId = context.LocalUserId,
                    RowVersionStateName = CatalogRowVersionStates.Staged,
                    StagedByOrganizationCatalogChangeId = changeId,
                };
                CatalogTypedReferences.Write(policy, new CatalogEntryReference(change.CatalogTypeKey, change.EntryId));
                newPolicies.Add(policy);
            }
        }

        var candidatePolicies = rows.Policies.Where(p => !retiredPolicies.Contains(p.OrganizationCatalogOptionPolicyId)).Concat(newPolicies).ToList();
        var candidateFieldOptions = rows.PolicyFieldOptions.Concat(fieldFacts.Where(f => !rows.PolicyFieldOptions.ContainsKey(f.Key))).ToDictionary(f => f.Key, f => f.Value);

        // Default replacements.
        var (defaults, _, _) = CatalogueLookupHandlers.OrganizationContext(state);
        var candidateDefaults = defaults;
        var newConfigurations = new List<OrganizationListConfiguration>();
        var retiredConfigurations = new List<Guid>();
        var auditEntries = new List<CatalogueAuditEntry>();
        foreach (var replacement in replacements)
        {
            if (replacement.CatalogTypeKey == CatalogTypeKeys.ListOption)
            {
                var item = state.FindListItem(replacement.DefaultOptionId);
                if (item is null || item.OptionListId != replacement.OptionListId)
                {
                    throw CatalogueErrors.EntryUnavailable();
                }

                var current = rows.ListConfigurations.FirstOrDefault(c => c.OptionListId == item.OptionListId);
                if (current?.DefaultOptionListItemId == item.OptionListItemId)
                {
                    continue;
                }

                if (current is not null)
                {
                    retiredConfigurations.Add(current.OrganizationListConfigurationId);
                }

                newConfigurations.Add(new OrganizationListConfiguration
                {
                    // Deterministic per change (review M-1): the id is in the canonical body, so a retried Prepare must be byte-identical.
                    OrganizationListConfigurationId = CatalogueCommandExecutor.StagedRowId(changeId, "organization_list_configurations", item.OptionListId.ToString("N")),
                    TenantId = context.OrganizationId,
                    OptionListId = item.OptionListId,
                    DefaultOptionListItemId = item.OptionListItemId,
                    IsListEnabled = current?.IsListEnabled ?? true,
                    ListConfigurationRevision = (current?.ListConfigurationRevision ?? 0) + 1,
                    CreatedOn = now,
                    CreatedByUserId = context.LocalUserId,
                    RowVersionStateName = CatalogRowVersionStates.Staged,
                    StagedByOrganizationCatalogChangeId = changeId,
                });
                auditEntries.Add(new CatalogueAuditEntry(AuditActions.OrganizationListDefaultChanged, "organization list default changed",
                    new { optionListId = item.OptionListId, previousDefaultOptionListItemId = current?.DefaultOptionListItemId, defaultOptionListItemId = item.OptionListItemId, isListEnabled = current?.IsListEnabled ?? true, authorityCommandId = changeId },
                    "option_list", item.OptionListId));
                continue;
            }

            var entry = reference.Find(replacement.CatalogTypeKey, replacement.DefaultOptionId) ?? throw CatalogueErrors.EntryUnavailable();
            if (replacement.CatalogTypeKey == CatalogTypeKeys.Language)
            {
                // BL-LANG-01: the default language must be effective: permitted by the platform and accepted by the organization.
                if (!state.IsLanguagePermitted(entry.Key))
                {
                    throw CatalogueErrors.LanguageNotPermitted();
                }

                if (state.IsLanguageAwaitingEnablement(entry.Key))
                {
                    throw new BusinessException(Codes.OrganizationDefaultDisabled, 422, "a default is not available for the organization");
                }
            }

            candidateDefaults = replacement.CatalogTypeKey switch
            {
                CatalogTypeKeys.Country => candidateDefaults with { DefaultCountryCode = entry.Key },
                CatalogTypeKeys.Region => candidateDefaults with { DefaultRegionId = entry.EntryId },
                CatalogTypeKeys.TimeZone => candidateDefaults with { DefaultIanaTimeZoneId = entry.Key },
                CatalogTypeKeys.Language => candidateDefaults with { DefaultLanguageCode = entry.Key },
                CatalogTypeKeys.DateFormat => candidateDefaults with { DefaultDateFormatPresetKey = entry.Key },
                CatalogTypeKeys.NumberFormat => candidateDefaults with { DefaultNumberFormatPresetKey = entry.Key },
                _ => throw new BusinessException("INVALID_REQUEST", 422, "this catalogue type has no organization default") { Reason = ErrorReason.Of("CATALOG_TYPE_HAS_NO_DEFAULT") },
            };
        }

        if (effectiveChanges.Count == 0 && newConfigurations.Count == 0 && candidateDefaults == defaults)
        {
            return null;
        }

        var candidateConfigurations = rows.ListConfigurations.Where(c => !retiredConfigurations.Contains(c.OrganizationListConfigurationId)).Concat(newConfigurations).ToList();
        var settingChanged = candidateDefaults != defaults;
        var candidateRows = rows with
        {
            Policies = candidatePolicies,
            PolicyFieldOptions = candidateFieldOptions,
            ListConfigurations = candidateConfigurations,
            Setting = settingChanged ? SettingOf(rows, candidateDefaults) : rows.Setting,
        };

        // Organization rules on the whole candidate state (WP-A2 CatalogAvailabilityRules).
        var disabled = new HashSet<CatalogEntryReference>(candidatePolicies.Where(p => !p.IsOptionEnabled).Select(p => CatalogTypedReferences.Read(p)).OfType<CatalogEntryReference>());
        RequireOrganizationRules(reference, disabled, candidateDefaults, candidateConfigurations);

        // M10.
        if (effectiveChanges.Any(c => c.CatalogTypeKey is CatalogTypeKeys.FieldOption or CatalogTypeKeys.ListOption))
        {
            var forms = await store.LoadPublishedOptionFormsAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
            await CatalogueValidation.RequireRequiredFieldsKeepAnOptionAsync(context, state,
                disabled.Where(d => d.CatalogTypeKey == CatalogTypeKeys.FieldOption).Select(d => d.EntryId).ToHashSet(),
                disabled.Where(d => d.CatalogTypeKey == CatalogTypeKeys.ListOption).Select(d => d.EntryId).ToHashSet(), forms, readability, cancellationToken).ConfigureAwait(false);
        }

        var moved = effectiveChanges.Select(c => c.CatalogTypeKey).Distinct(StringComparer.Ordinal).ToList();
        if (settingChanged || newConfigurations.Count > 0)
        {
            moved.Add(CatalogHeadKeys.OrganizationDefaults);
        }

        var bodies = moved.ToDictionary(k => k, k => OrganizationCatalogBodyBuilder.Build(k, candidateRows, reference), StringComparer.Ordinal);
        foreach (var type in effectiveChanges.Select(c => c.CatalogTypeKey).Distinct(StringComparer.Ordinal))
        {
            var ofType = effectiveChanges.Where(c => c.CatalogTypeKey == type).ToList();
            auditEntries.Add(new CatalogueAuditEntry(AuditActions.OrganizationOptionPolicyUpdated, "organization catalogue availability changed",
                new { catalogTypeKey = type, changedOptionCount = ofType.Count, enabledOptionCount = ofType.Count(c => c.IsOptionEnabled), disabledOptionCount = ofType.Count(c => !c.IsOptionEnabled), defaultReplaced = replacements.Count > 0, catalogHeadRevision = state.HeadRevision(type) + 1, authorityCommandId = changeId }));
            foreach (var change in ofType)
            {
                auditEntries.Add(new CatalogueAuditEntry(change.IsOptionEnabled ? AuditActions.OrganizationCatalogOptionEnabled : AuditActions.OrganizationCatalogOptionDisabled,
                    change.IsOptionEnabled ? "organization catalogue option enabled" : "organization catalogue option disabled",
                    new { catalogTypeKey = type, catalogOptionId = change.EntryId, catalogOptionKey = reference.Find(type, change.EntryId)?.Key, catalogHeadRevision = state.HeadRevision(type) + 1, authorityCommandId = changeId },
                    "organization_catalog_option", change.EntryId));
            }
        }

        if (settingChanged)
        {
            auditEntries.Add(new CatalogueAuditEntry(AuditActions.OrganizationSettingsUpdated, "organization regional defaults replaced with a catalogue change", SettingsAudit(reference, defaults, candidateDefaults, rows.Setting), "organization_settings", rows.Setting?.OrganizationSettingId));
        }

        var candidate = settingChanged ? CandidateOf(context, changeId, rows, candidateDefaults, now) : null;
        return new CatalogueCommandPlan(
            AuthorityKinds.OptionPolicyUpdate, CatalogChangeKinds.OptionPolicies, state.Heads.Keys.ToList(), bodies,
            new OrganizationCatalogStagedRows(newPolicies, newConfigurations, [], [], candidate, retiredPolicies, retiredConfigurations, [], []),
            reason, expected, auditEntries);
    }

    /// <summary>§3.2 organization invariants on the candidate state.</summary>
    public static void RequireOrganizationRules(Reference.ReferenceCatalogSnapshot reference, IReadOnlySet<CatalogEntryReference> disabled, CatalogDefaults defaults, IEnumerable<OrganizationListConfiguration> configurations)
    {
        ArgumentNullException.ThrowIfNull(reference);
        var active = CatalogTypeKeys.Mandatory.ToDictionary(t => t, t => (IReadOnlyCollection<Guid>)[.. reference.EntriesOf(t).Where(e => e.IsGloballyActive).Select(e => e.EntryId)], StringComparer.Ordinal);
        var defaultRefs = new List<CatalogEntryReference>();
        void AddDefault(string type, string key)
        {
            defaultRefs.Add(new CatalogEntryReference(type, reference.FindByKey(type, key)?.EntryId ?? Guid.Empty));
        }

        AddDefault(CatalogTypeKeys.Country, defaults.DefaultCountryCode);
        AddDefault(CatalogTypeKeys.TimeZone, defaults.DefaultIanaTimeZoneId);
        AddDefault(CatalogTypeKeys.Language, defaults.DefaultLanguageCode);
        AddDefault(CatalogTypeKeys.DateFormat, defaults.DefaultDateFormatPresetKey);
        AddDefault(CatalogTypeKeys.NumberFormat, defaults.DefaultNumberFormatPresetKey);
        if (defaults.DefaultRegionId is { } region)
        {
            defaultRefs.Add(new CatalogEntryReference(CatalogTypeKeys.Region, region));
        }

        defaultRefs.AddRange(configurations.Where(c => c.DefaultOptionListItemId is not null).Select(c => new CatalogEntryReference(CatalogTypeKeys.ListOption, c.DefaultOptionListItemId!.Value)));
        var english = reference.FindByKey(CatalogTypeKeys.Language, "en")?.EntryId ?? Guid.Empty;
        var violations = CatalogAvailabilityRules.ValidateOrganizationState(active, disabled, defaultRefs, english);
        if (violations.Count > 0)
        {
            throw CatalogueValidation.FromViolation(violations[0]);
        }

        var countryRegion = reference.Countries.FirstOrDefault(c => c.CountryCode == defaults.DefaultCountryCode)?.GeographicRegionId;
        if (CatalogAvailabilityRules.ValidateDefaultRegion(defaults.DefaultRegionId, countryRegion) is { } mismatch)
        {
            throw CatalogueValidation.FromViolation(mismatch);
        }
    }

    public static Domain.Features.Organizations.OrganizationSetting SettingOf(OrganizationCatalogRows rows, CatalogDefaults defaults) => new()
    {
        OrganizationSettingId = rows.Setting?.OrganizationSettingId ?? Guid.Empty,
        TenantId = rows.OrganizationId,
        DefaultCountryCode = defaults.DefaultCountryCode,
        DefaultRegionId = defaults.DefaultRegionId,
        DefaultIanaTimeZoneId = defaults.DefaultIanaTimeZoneId,
        DefaultLanguageCode = defaults.DefaultLanguageCode,
        DefaultDateFormatPresetKey = defaults.DefaultDateFormatPresetKey,
        DefaultNumberFormatPresetKey = defaults.DefaultNumberFormatPresetKey,
    };

    public static OrganizationSettingCandidate CandidateOf(RequestContext context, Guid changeId, OrganizationCatalogRows rows, CatalogDefaults defaults, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new()
        {
            OrganizationSettingCandidateId = Guid.CreateVersion7(),
            TenantId = context.OrganizationId,
            OrganizationCatalogChangeId = changeId,
            DefaultCountryCode = defaults.DefaultCountryCode,
            DefaultRegionId = defaults.DefaultRegionId,
            DefaultIanaTimeZoneId = defaults.DefaultIanaTimeZoneId,
            DefaultLanguageCode = defaults.DefaultLanguageCode,
            DefaultDateFormatPresetKey = defaults.DefaultDateFormatPresetKey,
            DefaultNumberFormatPresetKey = defaults.DefaultNumberFormatPresetKey,
            ExpectedSettingRevision = rows.Setting?.OrganizationSettingRevision ?? 0,
            CandidateStateName = OrganizationSettingCandidateStates.Staged,
            CandidateStagedOn = now,
            CandidateStagedByUserId = context.LocalUserId,
        };
    }

    public static object SettingsAudit(Reference.ReferenceCatalogSnapshot reference, CatalogDefaults before, CatalogDefaults after, Domain.Features.Organizations.OrganizationSetting? setting)
    {
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        string? RegionCode(Guid? id) => id is { } r ? reference.Find(CatalogTypeKeys.Region, r)?.Key : null;
        return new
        {
            revision = (setting?.OrganizationSettingRevision ?? 0) + 1,
            previous = new { before.DefaultCountryCode, before.DefaultIanaTimeZoneId, before.DefaultLanguageCode, before.DefaultDateFormatPresetKey, before.DefaultNumberFormatPresetKey, defaultRegionCode = RegionCode(before.DefaultRegionId) },
            current = new { after.DefaultCountryCode, after.DefaultIanaTimeZoneId, after.DefaultLanguageCode, after.DefaultDateFormatPresetKey, after.DefaultNumberFormatPresetKey, defaultRegionCode = RegionCode(after.DefaultRegionId) },
        };
    }

    /// <summary>
    /// The Authority decides: LANGUAGE needs manage_organization_localization, every other type manage_organization_catalog, a default
    /// replacement additionally manage_organization_settings. Denied → 403 without counts or names.
    /// </summary>
    private async Task RequirePermissionsAsync(RequestContext context, IReadOnlyCollection<string> types, bool settings, CancellationToken cancellationToken)
    {
        var organization = new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId);
        var actions = types.Select(t => t == CatalogTypeKeys.Language ? ProtectedAction.ManageOrganizationLocalization : ProtectedAction.ManageOrganizationCatalog)
            .Concat(settings ? [ProtectedAction.ManageOrganizationSettings] : []).Distinct().ToList();
        var decisions = await authorityClient.CheckPermissionsBatchAsync(context.ToDelegatedUser(), [.. actions.Select(a => new PermissionCheckRequest(context.OrganizationId, organization, a))], cancellationToken).ConfigureAwait(false);
        if (decisions.Count != actions.Count || decisions.Any(d => !d.Allowed))
        {
            throw CatalogueErrors.Forbidden();
        }
    }

    private static Guid? DefaultIdOf(OrganizationCatalogState state, string type, CatalogDefaults defaults) => type switch
    {
        CatalogTypeKeys.Region => defaults.DefaultRegionId,
        CatalogTypeKeys.Country => state.Reference!.FindByKey(type, defaults.DefaultCountryCode)?.EntryId,
        CatalogTypeKeys.TimeZone => state.Reference!.FindByKey(type, defaults.DefaultIanaTimeZoneId)?.EntryId,
        CatalogTypeKeys.Language => state.Reference!.FindByKey(type, defaults.DefaultLanguageCode)?.EntryId,
        CatalogTypeKeys.DateFormat => state.Reference!.FindByKey(type, defaults.DefaultDateFormatPresetKey)?.EntryId,
        CatalogTypeKeys.NumberFormat => state.Reference!.FindByKey(type, defaults.DefaultNumberFormatPresetKey)?.EntryId,
        _ => null,
    };

    private static string Status(bool globallyActive, bool enabled) => globallyActive && enabled ? OptionAvailabilityStatuses.Available : OptionAvailabilityStatuses.DisabledByOrganization;

    private static DateTimeOffset? Modified(OrganizationCatalogState state, string type, Guid id) =>
        state.Rows.Policies.FirstOrDefault(p => p.CatalogTypeKey == type && CatalogTypedReferences.Read(p)?.EntryId == id)?.PolicyModifiedOn;
}
