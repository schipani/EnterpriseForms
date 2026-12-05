using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Ports;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Reference;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.Organizations;

namespace EnterpriseForms.Application.Features.Organizations.Catalogues.State;

/// <summary>How one requested head was verified.</summary>
/// <remarks><c>ObservedDigestHex</c>: the digest the business rows reproduced (null when they cannot be encoded); carried in mismatch reports.</remarks>
public sealed record VerifiedHead(string HeadKey, AuthorityCatalogHead Head, bool Verified, bool MarkerSelectsCommitted, string? FailureCode, string? ObservedDigestHex = null);

/// <summary>
/// Phase C14b: the verified catalogue state of one organization for one request (see <see cref="IOrganizationCatalogState"/>). Only rows of
/// verified heads are ever used; an unverified head contributes nothing and every resolution that needs it reports
/// <see cref="OptionAvailabilityResolution.IntegrityUnverified"/>.
/// </summary>
public sealed class OrganizationCatalogState : IOrganizationCatalogState
{
    private readonly Dictionary<string, VerifiedHead> heads;
    private readonly Dictionary<string, HashSet<Guid>> disabledByType = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<Guid>> policyDisabledByType = new(StringComparer.Ordinal);
    private readonly HashSet<string> permittedLanguages = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> awaitingLanguages = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, OptionListItem> organizationItems;
    private readonly Dictionary<Guid, OptionList> organizationLists;
    private readonly Dictionary<Guid, List<(Guid Child, int Order)>> childrenByParent = [];
    private readonly Dictionary<Guid, OrganizationListConfiguration> listConfigurations = [];

    /// <param name="organizationId">The organization.</param>
    /// <param name="reference">The verified reference snapshot.</param>
    /// <param name="rows">The organization's rows.</param>
    /// <param name="verifiedHeads">The verified heads of the request.</param>
    /// <param name="languageEntitlement">
    /// BL-LANG-01 (C-245): the Authority's language entitlement of the organization (null: no entitlement = unrestricted, behaviour identical to
    /// before the entitlement existed). It is merged into the LANGUAGE disabled set only while the LANGUAGE head is verified (an unverifiable
    /// LANGUAGE head stays unverified); it is never read from BusinessDb rows.
    /// </param>
    public OrganizationCatalogState(Guid organizationId, ReferenceCatalogSnapshot? reference, OrganizationCatalogRows rows, IReadOnlyCollection<VerifiedHead> verifiedHeads, AuthorityLanguageEntitlement? languageEntitlement = null)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(verifiedHeads);
        OrganizationId = organizationId;
        Reference = reference;
        Rows = rows;
        heads = verifiedHeads.ToDictionary(h => h.HeadKey, StringComparer.Ordinal);
        organizationItems = rows.OrganizationListItems.ToDictionary(i => i.OptionListItemId);
        organizationLists = rows.OrganizationLists.ToDictionary(l => l.OptionListId);

        foreach (var type in CatalogTypeKeys.All.Where(IsVerified))
        {
            disabledByType[type] = [.. rows.Policies.Where(p => p.CatalogTypeKey == type && !p.IsOptionEnabled).Select(p => CatalogTypedReferences.Read(p)?.EntryId ?? Guid.Empty)];
            policyDisabledByType[type] = [.. disabledByType[type]];
        }

        LanguageEntitlement = languageEntitlement;
        if (languageEntitlement is not null && IsVerified(CatalogTypeKeys.Language))
        {
            // The seam of BL-LANG-01: a supported language that is not permitted, or is permitted but awaiting the organization's
            // enablement, is "disabled" exactly like a LANGUAGE-policy-disabled one, so every consumer of language availability (preferences,
            // form source language, translations, display/preview, imports, exports, pickers) honours it without a per-consumer change.
            // English is the fallback of every form: it is always effective (the Authority enforces the same invariant).
            permittedLanguages.UnionWith(languageEntitlement.PermittedLanguageCodes);
            awaitingLanguages.UnionWith(languageEntitlement.AwaitingEnablementLanguageCodes);
            foreach (var entry in reference!.EntriesOf(CatalogTypeKeys.Language).Where(e => !IsLanguageEntitled(e.Key)))
            {
                disabledByType[CatalogTypeKeys.Language].Add(entry.EntryId);
            }
        }

        if (IsVerified(CatalogHeadKeys.ListDependency))
        {
            foreach (var d in (reference?.GlobalDependencies ?? []).Concat(rows.Dependencies).OrderBy(d => d.DependencySortOrder).ThenBy(d => d.ChildOptionListItemId))
            {
                if (!childrenByParent.TryGetValue(d.ParentOptionListItemId, out var list))
                {
                    childrenByParent[d.ParentOptionListItemId] = list = [];
                }

                if (list.All(c => c.Child != d.ChildOptionListItemId))
                {
                    list.Add((d.ChildOptionListItemId, d.DependencySortOrder));
                }
            }
        }

        if (IsVerified(CatalogHeadKeys.OrganizationDefaults))
        {
            foreach (var c in rows.ListConfigurations)
            {
                listConfigurations[c.OptionListId] = c;
            }
        }
    }

    public Guid OrganizationId { get; }

    /// <summary>BL-LANG-01: the Authority's language entitlement (null: unrestricted); only meaningful while the LANGUAGE head is verified.</summary>
    public AuthorityLanguageEntitlement? LanguageEntitlement { get; }

    /// <summary>True when the platform permits the supported language for the organization (no entitlement: every language). <c>en</c> always.</summary>
    public bool IsLanguagePermitted(string languageCode) =>
        LanguageEntitlement is null || string.Equals(languageCode, "en", StringComparison.Ordinal) || permittedLanguages.Contains(languageCode);

    /// <summary>True when the language is permitted but not yet accepted by the organization (so not available to its users). Never <c>en</c>.</summary>
    public bool IsLanguageAwaitingEnablement(string languageCode) =>
        LanguageEntitlement is not null && !string.Equals(languageCode, "en", StringComparison.Ordinal) && IsLanguagePermitted(languageCode) && awaitingLanguages.Contains(languageCode);

    /// <summary>Permitted and not awaiting enablement (the entitlement half of "effective"; the LANGUAGE policy is the other half).</summary>
    public bool IsLanguageEntitled(string languageCode) => IsLanguagePermitted(languageCode) && !IsLanguageAwaitingEnablement(languageCode);

    public ReferenceCatalogSnapshot? Reference { get; }

    /// <summary>The organization's rows (use only the parts of verified heads).</summary>
    public OrganizationCatalogRows Rows { get; }

    public string CatalogVersion => Reference?.CatalogVersion ?? Domain.Features.Organizations.ReferenceCatalog.ReferenceCatalogSeed.CatalogVersion;

    public IReadOnlyCollection<string> VerifiedHeadKeys => [.. heads.Values.Where(h => h.Verified).Select(h => h.HeadKey)];

    public IReadOnlyCollection<string> UnverifiedHeadKeys => [.. heads.Values.Where(h => !h.Verified).Select(h => h.HeadKey)];

    public IReadOnlyDictionary<string, VerifiedHead> Heads => heads;

    /// <summary>Verified head AND (for reference-backed types) a verified reference snapshot of that type.</summary>
    public bool IsVerified(string headKey) => heads.TryGetValue(headKey, out var h) && h.Verified && (Reference?.IsTypeVerified(headKey) ?? false);

    public long HeadRevision(string headKey) =>
        IsVerified(headKey) ? heads[headKey].Head.HeadRevision : throw UnverifiedError(headKey);

    /// <summary>
    /// The refusal for an unverified head (review minor): an Authority outage is <c>AUTHORITY_UNAVAILABLE</c> and a new organization whose rows
    /// are still being materialized <c>AUTHORITY_NOT_READY</c> (both 503, retryable, no incident); everything else (mismatch, RecoveryBlocked,
    /// not bootstrapped, unverified reference) is <c>CATALOG_INTEGRITY_UNVERIFIED</c>.
    /// </summary>
    public BusinessException UnverifiedError(string headKey) =>
        heads.TryGetValue(headKey, out var h) && h.FailureCode == OrganizationCatalogStateProvider.SourceUnavailableCode ? CatalogueErrors.AuthorityUnavailable()
        : heads.TryGetValue(headKey, out var n) && n.FailureCode == OrganizationCatalogStateProvider.NotMaterializedCode ? CatalogueErrors.AuthorityNotReady()
        : CatalogueErrors.IntegrityUnverified(headKey);

    /// <summary>The Prepared command pending on the head, if any (a retry of the same attempt may continue its own command).</summary>
    public Guid? PendingCommandId(string headKey) =>
        heads.TryGetValue(headKey, out var h) ? h.Head.PendingCommand?.OrganizationCatalogCommandId : null;

    public bool IsCommittedNotFinalized(string headKey) =>
        heads.TryGetValue(headKey, out var h) && h.Head.HeadStateName == OrganizationCatalogHeadStates.Committed;

    /// <summary>True when a Prepared or Committed command is pending on the head (a new command is refused, never superseding).</summary>
    public bool HasPendingCommand(string headKey) =>
        heads.TryGetValue(headKey, out var h) && (h.Head.PendingCommand is not null || h.Head.HeadStateName == OrganizationCatalogHeadStates.Committed);

    public void RequireVerified(params string[] headKeys)
    {
        ArgumentNullException.ThrowIfNull(headKeys);
        foreach (var key in headKeys)
        {
            if (!IsVerified(key))
            {
                throw UnverifiedError(key);
            }
        }
    }

    public void RequireSettledForBusinessOnlyCheck(params string[] headKeys)
    {
        RequireVerified(headKeys);
        foreach (var key in headKeys)
        {
            if (IsCommittedNotFinalized(key))
            {
                throw CatalogueErrors.PolicyPending(key);
            }
        }
    }

    public IReadOnlyList<CatalogPolicyFenceEntry> Fence(IEnumerable<string> headKeys)
    {
        ArgumentNullException.ThrowIfNull(headKeys);
        var entries = new List<CatalogPolicyFenceEntry>();
        foreach (var key in headKeys.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (key == CatalogHeadKeys.OptionAffinity)
            {
                throw new ArgumentException("OPTION_AFFINITY affects ordering only and is never fenced", nameof(headKeys));
            }

            RequireVerified(key);
            var head = heads[key];
            // A Committed head whose rows were not yet switched was validated against its PREVIOUS state; the Authority would refuse
            // such a commit (it fences the committed revision), so refuse here with the retryable pending code.
            if (head.Head.HeadStateName == OrganizationCatalogHeadStates.Committed && !head.MarkerSelectsCommitted)
            {
                throw CatalogueErrors.PolicyPending(key);
            }

            entries.Add(new CatalogPolicyFenceEntry(key, head.Head.HeadRevision));
        }

        return entries;
    }

    public bool IsDisabled(string catalogTypeKey, Guid entryId) => disabledByType.TryGetValue(catalogTypeKey, out var set) && set.Contains(entryId);

    public IReadOnlySet<Guid> DisabledEntries(string catalogTypeKey) => disabledByType.TryGetValue(catalogTypeKey, out var set) ? set : [];

    /// <summary>The entries the organization's own policy rows disable (without the BL-LANG-01 entitlement merge): what PG-044 shows and counts.</summary>
    public bool IsDisabledByPolicy(string catalogTypeKey, Guid entryId) => policyDisabledByType.TryGetValue(catalogTypeKey, out var set) && set.Contains(entryId);

    /// <summary>The number of entries the organization's own policy rows disable (excludes languages unavailable through the platform entitlement).</summary>
    public int PolicyDisabledCount(string catalogTypeKey) => policyDisabledByType.TryGetValue(catalogTypeKey, out var set) ? set.Count : 0;

    public OptionAvailabilityResolution ResolveFieldOption(FieldOptionAvailabilityRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!IsVerified(CatalogTypeKeys.FieldOption))
        {
            return Unverified(CatalogTypeKeys.FieldOption);
        }

        if (request.OptionListItemId is not null && !IsVerified(CatalogTypeKeys.ListOption))
        {
            return Unverified(CatalogTypeKeys.ListOption);
        }

        if (request.ParentOptionListItemId is not null && !IsVerified(CatalogHeadKeys.ListDependency))
        {
            return Unverified(CatalogHeadKeys.ListDependency);
        }

        // Designer deactivation wins (an overlay can only narrow, OD-C14b-9 (c)).
        if (!request.IsDesignerActive)
        {
            return new(CatalogAvailabilityStatus.DeactivatedByDesigner, OptionUnavailabilityCause.DesignerDeactivated);
        }

        if (IsDisabled(CatalogTypeKeys.FieldOption, request.FieldOptionId) || (request.OptionListItemId is { } item && !IsListItemAvailable(item)))
        {
            return new(CatalogAvailabilityStatus.DisabledByOrganization, OptionUnavailabilityCause.DisabledByOrganization);
        }

        if (request.ParentOptionListItemId is { } parent && (request.OptionListItemId is not { } child || !IsDependencyAllowedCore(parent, child)))
        {
            return new(CatalogAvailabilityStatus.IncompatibleWithParent, OptionUnavailabilityCause.IncompatibleWithParent);
        }

        return new(CatalogAvailabilityStatus.Available, OptionUnavailabilityCause.None);
    }

    public OptionAvailabilityResolution ResolveListItem(Guid optionListItemId)
    {
        if (!IsVerified(CatalogTypeKeys.ListOption))
        {
            return Unverified(CatalogTypeKeys.ListOption);
        }

        return IsListItemAvailable(optionListItemId)
            ? new(CatalogAvailabilityStatus.Available, OptionUnavailabilityCause.None)
            : new(CatalogAvailabilityStatus.DisabledByOrganization, OptionUnavailabilityCause.DisabledByOrganization);
    }

    public bool IsDependencyAllowed(Guid parentOptionListItemId, Guid childOptionListItemId)
    {
        RequireVerified(CatalogHeadKeys.ListDependency);
        return IsDependencyAllowedCore(parentOptionListItemId, childOptionListItemId);
    }

    public IReadOnlyList<Guid> AllowedChildren(Guid parentOptionListItemId)
    {
        RequireVerified(CatalogHeadKeys.ListDependency);
        return childrenByParent.TryGetValue(parentOptionListItemId, out var list) ? [.. list.Select(c => c.Child)] : [];
    }

    public bool HasDependencyMap(Guid parentOptionListId, Guid childOptionListId)
    {
        RequireVerified(CatalogHeadKeys.ListDependency);
        return childrenByParent.Any(p => ListOf(p.Key) == parentOptionListId && p.Value.Any(c => ListOf(c.Child) == childOptionListId));
    }

    public bool IsListEnabled(Guid optionListId)
    {
        RequireVerified(CatalogHeadKeys.OrganizationDefaults);
        return !listConfigurations.TryGetValue(optionListId, out var c) || c.IsListEnabled;
    }

    public Guid? ListDefaultItemId(Guid optionListId)
    {
        RequireVerified(CatalogHeadKeys.OrganizationDefaults);
        return listConfigurations.TryGetValue(optionListId, out var c) ? c.DefaultOptionListItemId : null;
    }

    public OptionAvailabilityResolution ResolveReferenceEntry(string catalogTypeKey, string naturalKey)
    {
        if (!Domain.Features.Organizations.CatalogTypeKeys.Named.Contains(catalogTypeKey, StringComparer.Ordinal))
        {
            throw new ArgumentException("not a reference catalogue type", nameof(catalogTypeKey));
        }

        if (!IsVerified(catalogTypeKey))
        {
            return Unverified(catalogTypeKey);
        }

        var entry = Reference!.FindByKey(catalogTypeKey, naturalKey);
        return entry is not null && entry.IsGloballyActive && !IsDisabled(catalogTypeKey, entry.EntryId)
            ? new(CatalogAvailabilityStatus.Available, OptionUnavailabilityCause.None)
            : new(CatalogAvailabilityStatus.DisabledByOrganization, OptionUnavailabilityCause.DisabledByOrganization);
    }

    public bool IsKnownReferenceKey(string catalogTypeKey, string naturalKey) => Reference?.FindByKey(catalogTypeKey, naturalKey) is not null;

    /// <summary>The list that holds an item (global or the organization's own), or null.</summary>
    public Guid? ListOf(Guid optionListItemId) =>
        Reference?.GlobalListItemsById.TryGetValue(optionListItemId, out var g) == true ? g.OptionListId
        : organizationItems.TryGetValue(optionListItemId, out var o) ? o.OptionListId : null;

    /// <summary>A list item of a global list or of this organization's own lists (another organization's is unknown).</summary>
    public OptionListItem? FindListItem(Guid optionListItemId) =>
        Reference?.GlobalListItemsById.TryGetValue(optionListItemId, out var g) == true ? g : organizationItems.GetValueOrDefault(optionListItemId);

    public OptionList? FindList(Guid optionListId) =>
        Reference?.GlobalListsById.TryGetValue(optionListId, out var g) == true ? g : organizationLists.GetValueOrDefault(optionListId);

    /// <summary>
    /// Global list items must be globally active; organization list items only need to exist in this organization (their designer
    /// activity reaches bound fields through the explicit C2 sync, never implicitly). Both must not be disabled by a LIST_OPTION policy.
    /// </summary>
    private bool IsListItemAvailable(Guid optionListItemId)
    {
        if (IsDisabled(CatalogTypeKeys.ListOption, optionListItemId))
        {
            return false;
        }

        if (Reference?.GlobalListItemsById.TryGetValue(optionListItemId, out var global) == true)
        {
            return global.IsActive && Reference.GlobalListsById.TryGetValue(global.OptionListId, out var list) && list.LifecycleStatus == "Active";
        }

        return organizationItems.ContainsKey(optionListItemId);
    }

    private bool IsDependencyAllowedCore(Guid parent, Guid child) =>
        childrenByParent.TryGetValue(parent, out var list) && list.Any(c => c.Child == child);

    private static OptionAvailabilityResolution Unverified(string headKey) =>
        new(CatalogAvailabilityStatus.DisabledByOrganization, OptionUnavailabilityCause.DisabledByOrganization, IntegrityUnverified: true, UnverifiedCatalogTypeKey: headKey);
}
