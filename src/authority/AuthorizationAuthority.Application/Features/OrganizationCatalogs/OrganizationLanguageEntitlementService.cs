using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.OrganizationOffboarding;
using AuthorizationAuthority.Application.Features.PlatformOperators;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.OrganizationCatalogs;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using EnterpriseForms.Integrity.Catalogs;

namespace AuthorizationAuthority.Application.Features.OrganizationCatalogs;

/// <summary>
/// BL-LANG-01 (C-245, design docs/architecture/BL_LANG_01_LANGUAGE_ENTITLEMENTS.md): the Authority-held language pack entitlement of an
/// organization. Two writers only.
/// <list type="bullet">
/// <item><b>Platform plane</b> (<see cref="SetAsync"/>; Platform Console credential plus an active operator assertion): replaces the permitted
/// set. Newly permitted languages start awaiting enablement (permitting never enables); withdrawn languages leave the awaiting set;
/// <c>en</c> and the organization's default language can never be withdrawn. Stored translations, form versions and preferences are never
/// touched. The change is journalled on the organization's audit stream and committed in the same transaction before the response (fail closed).</item>
/// <item><b>Organization</b> (<see cref="EnableAsync"/>; business workload with the delegated organization-localization manager): accepts
/// permitted, awaiting languages. A language that is not permitted is refused. Idempotent for languages already accepted.</item>
/// </list>
/// No row means unrestricted (every supported language permitted, none awaiting). The row is Authority state outside the security-command
/// journal and never advances the authorization revision. Reads reach the business through <see cref="OrganizationCatalogHeads.LanguageEntitlement"/>.
/// </summary>
public sealed class OrganizationLanguageEntitlementService(IAuthorityStore store, PlatformOperatorPolicy platformPolicy, PlatformJournal journal, TimeProvider clock)
{
    public const string ChangedEvent = "PlatformOrganizationLanguageEntitlementChanged";
    public const string EnabledEvent = "OrganizationLanguagesEnabled";
    public const string InitializedEvent = "OrganizationLanguageEntitlementInitialized";

    /// <summary>The organization's entitlement as the platform operator edits it. Read-only; language lists are configuration, not personal data, so a read is not audited.</summary>
    public async Task<OrganizationLanguageEntitlementView> GetAsync(VerifiedActor actor, Guid organizationId, Guid correlationId, CancellationToken cancellationToken)
    {
        platformPolicy.RequireOperational();
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var head = await scope.ReadPlatformJournalAsync(cancellationToken).ConfigureAwait(false) ?? new PlatformJournalHead();
        await journal.EnsureCurrentAsync(scope, head, requireAnchored: false, correlationId, cancellationToken).ConfigureAwait(false);
        await PlatformOperatorAccess.ResolveActiveAsync(scope, actor, cancellationToken).ConfigureAwait(false);
        var state = await scope.ReadOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false, "no such organization");
        var row = await scope.OrganizationCatalogs.GetLanguageEntitlementAsync(organizationId, cancellationToken).ConfigureAwait(false);
        return View(state.OrganizationId, (await DefaultLanguageAsync(scope, organizationId, cancellationToken).ConfigureAwait(false)) ?? OrganizationCatalogBodies.SystemDefaults.DefaultLanguageCode, row, correlationId);
    }

    /// <summary>Replaces the permitted set (design §2). Committed with its audit event before the response; refused while the organization is offboarding.</summary>
    public async Task<OrganizationLanguageEntitlementView> SetAsync(VerifiedActor actor, Guid organizationId, SetOrganizationLanguageEntitlementRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        platformPolicy.RequireOperational();
        var justification = PlatformOperatorAccess.RequireJustification(request.Justification);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var head = await scope.ReadPlatformJournalAsync(cancellationToken).ConfigureAwait(false) ?? new PlatformJournalHead();
        await journal.EnsureCurrentAsync(scope, head, requireAnchored: false, correlationId, cancellationToken).ConfigureAwait(false);
        var me = await PlatformOperatorAccess.ResolveActiveAsync(scope, actor, cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false, "no such organization");
        OrganizationWriteFence.Require(state);

        var defaultLanguage = await DefaultLanguageAsync(scope, organizationId, cancellationToken).ConfigureAwait(false);
        if (defaultLanguage is null)
        {
            // The default language is unknown (the organization has no committed defaults head): a set that could withdraw it cannot be verified.
            var existing = await scope.OrganizationCatalogs.GetLanguageEntitlementAsync(organizationId, cancellationToken).ConfigureAwait(false);
            var current = existing?.PermittedLanguageCodes ?? [.. OrganizationLanguageEntitlementRules.SupportedLanguageCodes];
            if (request.PermittedLanguageCodes is not null && current.Except(request.PermittedLanguageCodes, StringComparer.Ordinal).Any())
            {
                throw new AuthorityException(OrganizationCatalogErrorCodes.HeadMissing, 409, false, "the organization has no catalogue head for its defaults; it is not bootstrapped, so the permitted languages cannot be narrowed");
            }

            defaultLanguage = OrganizationCatalogBodies.SystemDefaults.DefaultLanguageCode;
        }

        switch (OrganizationLanguageEntitlementRules.Check(request.PermittedLanguageCodes, defaultLanguage))
        {
            case EntitlementCheck.Invalid:
                throw new AuthorityException(OrganizationLanguageEntitlementErrorCodes.PermittedSetInvalid, 422, false, "the permitted languages are a non-empty set of supported languages without duplicates and include en");
            case EntitlementCheck.DefaultLanguageWithdrawn:
                throw new AuthorityException(OrganizationLanguageEntitlementErrorCodes.DefaultLanguageWithdrawn, 422, false, "the organization's default language stays permitted; change the default first");
        }

        var row = await scope.OrganizationCatalogs.GetLanguageEntitlementAsync(organizationId, cancellationToken).ConfigureAwait(false);
        var currentRevision = row?.EntitlementRevision ?? 0;
        if (request.ExpectedEntitlementRevision != currentRevision)
        {
            throw new AuthorityException(OrganizationLanguageEntitlementErrorCodes.RevisionStale, 409, false, "the language entitlement changed; reload it and try again");
        }

        var permitted = OrganizationLanguageEntitlementRules.Ordered(request.PermittedLanguageCodes!);
        var previousPermitted = row?.PermittedLanguageCodes ?? [.. OrganizationLanguageEntitlementRules.SupportedLanguageCodes];
        var previousAwaiting = row?.AwaitingEnablementLanguageCodes ?? [];
        if (permitted.SequenceEqual(previousPermitted, StringComparer.Ordinal))
        {
            return View(organizationId, defaultLanguage, row, correlationId); // nothing changes: no revision, no audit event
        }

        var awaiting = OrganizationLanguageEntitlementRules.NextAwaiting(previousPermitted, previousAwaiting, permitted);
        var now = clock.GetUtcNow();
        if (row is null)
        {
            row = new OrganizationLanguageEntitlementRow
            {
                OrganizationLanguageEntitlementId = Guid.CreateVersion7(),
                OrganizationId = organizationId,
                EntitlementCreatedOn = now,
            };
            scope.OrganizationCatalogs.AddLanguageEntitlement(row);
        }

        row.PermittedLanguageCodes = permitted;
        row.AwaitingEnablementLanguageCodes = awaiting;
        row.EntitlementRevision = currentRevision + 1;
        row.EntitlementModifiedOn = now;
        row.ModifiedByPlatformOperatorId = me.PlatformOperatorId;
        row.ModifiedByAuthorityUserId = null;
        AuditJournal.Append(scope, state, ChangedEvent, new
        {
            platform_operator_id = me.PlatformOperatorId,
            operator_issuer_uri = me.OperatorIssuerUri,
            operator_subject_identifier = me.OperatorSubjectIdentifier,
            previous_permitted_language_codes = previousPermitted,
            permitted_language_codes = permitted,
            previous_awaiting_enablement_language_codes = previousAwaiting,
            awaiting_enablement_language_codes = awaiting,
            previous_entitlement_revision = currentRevision,
            entitlement_revision = row.EntitlementRevision,
            justification_sha256 = PlatformOperatorEvidenceVerifier.JustificationSha256(justification),
            justification_length = justification.Length,
            correlation_id = correlationId,
        }, clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false); // fail closed: no committed audit event, no change
        return View(organizationId, defaultLanguage, row, correlationId);
    }

    /// <summary>
    /// The organization accepts permitted languages (delegated localization manager). Idempotent: when every named language is already
    /// accepted the current entitlement is returned without a write, whatever revision the caller holds. Never enables a language that is not permitted.
    /// </summary>
    public async Task<OrganizationLanguageEntitlement> EnableAsync(VerifiedActor actor, EnableOrganizationLanguagesRequest request, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(request);
        var requested = request.LanguageCodes ?? [];
        if (requested.Count == 0 || requested.Any(c => !OrganizationLanguageEntitlementRules.IsSupported(c)) || requested.Distinct(StringComparer.Ordinal).Count() != requested.Count)
        {
            throw AuthorityException.Invalid("language_codes is a non-empty set of distinct supported languages");
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = await scope.LockOrganizationAsync(request.OrganizationId, cancellationToken).ConfigureAwait(false)
                    ?? throw AuthorityException.NotRegistered("organization is not registered");
        OrganizationWriteFence.Require(state);
        if (state.IntegrityQuarantineEnabled)
        {
            throw AuthorityException.Quarantined("organization quarantined");
        }

        OrganizationGate.RequireOpen(await OrganizationGate.EvaluateAsync(scope, state, cancellationToken).ConfigureAwait(false));
        var bound = await ActorResolver.BindAsync(scope, state.OrganizationId, actor, cancellationToken).ConfigureAwait(false);
        var graph = new DesiredStateGraph(await scope.GetActiveEdgesAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false));
        if (!OrganizationCatalogPermissions.Holds(graph, state.OrganizationId, bound.AuthorityUserId, OrganizationCatalogPermissions.ManageLocalization))
        {
            throw new AuthorityException(OrganizationCatalogErrorCodes.PermissionRequired, 403, false, $"{OrganizationCatalogPermissions.ManageLocalization} is required");
        }

        var row = await scope.OrganizationCatalogs.GetLanguageEntitlementAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false);
        if (requested.Any(c => !OrganizationLanguageEntitlementRules.IsPermitted(row, c)))
        {
            throw new AuthorityException(OrganizationLanguageEntitlementErrorCodes.NotPermitted, 422, false, "a language is not permitted for the organization");
        }

        if (row is null || requested.All(c => !row.AwaitingEnablementLanguageCodes.Contains(c, StringComparer.Ordinal)))
        {
            return Wire(row); // nothing awaits: already accepted (or unrestricted)
        }

        if (request.ExpectedEntitlementRevision != row.EntitlementRevision)
        {
            throw new AuthorityException(OrganizationLanguageEntitlementErrorCodes.RevisionStale, 409, false, "the language entitlement changed; reload it and try again");
        }

        var previousAwaiting = row.AwaitingEnablementLanguageCodes;
        var now = clock.GetUtcNow();
        row.AwaitingEnablementLanguageCodes = OrganizationLanguageEntitlementRules.Ordered(previousAwaiting.Except(requested, StringComparer.Ordinal));
        row.EntitlementRevision++;
        row.EntitlementModifiedOn = now;
        row.ModifiedByPlatformOperatorId = null;
        row.ModifiedByAuthorityUserId = bound.AuthorityUserId;
        AuditJournal.Append(scope, state, EnabledEvent, new
        {
            actor_identity_binding_id = bound.Binding.IdentityBindingId,
            actor_authority_user_id = bound.AuthorityUserId,
            enabled_language_codes = OrganizationLanguageEntitlementRules.Ordered(requested.Intersect(previousAwaiting, StringComparer.Ordinal)),
            awaiting_enablement_language_codes = row.AwaitingEnablementLanguageCodes,
            entitlement_revision = row.EntitlementRevision,
            correlation_id = correlationId,
        }, clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        return Wire(row);
    }

    /// <summary>
    /// The onboarding hook: the entitlement of a newly initialized organization that was approved with an explicit permitted set, in the
    /// caller's transaction (organization row locked). Everything but <c>en</c> and the default language awaits enablement.
    /// </summary>
    public static void RegisterInitial(IAuthorityScope scope, OrganizationAuthorizationState state, IReadOnlyList<string> permittedLanguageCodes, string defaultLanguageCode, Guid platformOperatorId, Guid correlationId, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(permittedLanguageCodes);
        ArgumentNullException.ThrowIfNull(clock);
        if (OrganizationLanguageEntitlementRules.Check(permittedLanguageCodes, defaultLanguageCode) != EntitlementCheck.Valid)
        {
            throw new AuthorityException(OrganizationLanguageEntitlementErrorCodes.PermittedSetInvalid, 422, false, "the approved permitted languages are invalid");
        }

        var permitted = OrganizationLanguageEntitlementRules.Ordered(permittedLanguageCodes);
        var awaiting = OrganizationLanguageEntitlementRules.InitialAwaiting(permitted, defaultLanguageCode);
        var now = clock.GetUtcNow();
        scope.OrganizationCatalogs.AddLanguageEntitlement(new OrganizationLanguageEntitlementRow
        {
            OrganizationLanguageEntitlementId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            PermittedLanguageCodes = permitted,
            AwaitingEnablementLanguageCodes = awaiting,
            EntitlementRevision = 1,
            EntitlementCreatedOn = now,
            EntitlementModifiedOn = now,
            ModifiedByPlatformOperatorId = platformOperatorId,
        });
        AuditJournal.Append(scope, state, InitializedEvent, new
        {
            initialized_by_platform_operator_id = platformOperatorId,
            default_language_code = defaultLanguageCode,
            permitted_language_codes = permitted,
            awaiting_enablement_language_codes = awaiting,
            entitlement_revision = 1,
            correlation_id = correlationId,
        }, clock);
    }

    /// <summary>The wire form the business reads (null: no row, unrestricted).</summary>
    public static OrganizationLanguageEntitlement? ForHeads(OrganizationLanguageEntitlementRow? row) =>
        row is null ? null : new OrganizationLanguageEntitlement([.. row.PermittedLanguageCodes], [.. row.AwaitingEnablementLanguageCodes], row.EntitlementRevision);

    /// <summary>The organization's default language: the committed ORGANIZATION_DEFAULTS body, or null while it has no defaults head.</summary>
    internal static async Task<string?> DefaultLanguageAsync(IAuthorityScope scope, Guid organizationId, CancellationToken cancellationToken)
    {
        var head = (await scope.OrganizationCatalogs.GetHeadsAsync(organizationId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(h => h.CatalogTypeKey == OrganizationCatalogTypeKeys.OrganizationDefaults);
        if (head is null)
        {
            return null;
        }

        var stored = await scope.OrganizationCatalogs.FindRevisionAsync(head.CommittedCatalogCommandId, head.CatalogTypeKey, cancellationToken).ConfigureAwait(false)
                     ?? throw new InvalidOperationException("a catalogue head has no stored committed body");
        return (OrganizationCatalogBodies.Parse(stored.PolicyBodyJson).OrganizationDefaults ?? OrganizationCatalogBodies.SystemDefaults).DefaultLanguageCode;
    }

    private static OrganizationLanguageEntitlement Wire(OrganizationLanguageEntitlementRow? row) =>
        ForHeads(row) ?? new OrganizationLanguageEntitlement([.. OrganizationLanguageEntitlementRules.SupportedLanguageCodes], [], 0);

    private static OrganizationLanguageEntitlementView View(Guid organizationId, string defaultLanguage, OrganizationLanguageEntitlementRow? row, Guid correlationId)
    {
        var wire = Wire(row);
        return new OrganizationLanguageEntitlementView(organizationId, defaultLanguage, [.. OrganizationLanguageEntitlementRules.SupportedLanguageCodes], wire.PermittedLanguageCodes, wire.AwaitingEnablementLanguageCodes,
            wire.EntitlementRevision, row is not null && (row.PermittedLanguageCodes.Length < OrganizationLanguageEntitlementRules.SupportedLanguageCodes.Count || row.AwaitingEnablementLanguageCodes.Length > 0), row?.EntitlementModifiedOn, correlationId);
    }
}
