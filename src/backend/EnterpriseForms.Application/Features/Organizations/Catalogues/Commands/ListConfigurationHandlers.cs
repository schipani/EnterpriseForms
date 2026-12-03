using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Catalogues.Abstractions;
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
/// Phase C14b (WP-0 §3.2 organization defaults; §4F <c>OrganizationListConfigurations</c>; PG-044 organization lists): the lists an
/// OrganizationOwner governs and their configuration (list-level enablement and default item) under the <c>ORGANIZATION_DEFAULTS</c> head.
/// Authority <c>manage_organization_catalog</c>; changes are Authority-anchored commands through the <see cref="CatalogueCommandExecutor"/>
/// (LIST_OPTION is a validated head: a default must be an available item). Disabling a list never erases per-item policies and never changes
/// fields already bound; new bindings of a disabled list are refused by the designer (<c>LIST_DISABLED_BY_ORGANIZATION</c>, lane L-BE-WRITE).
/// </summary>
public sealed class ListConfigurationHandlers(
    IAuthorizationAuthorityClient authorityClient,
    IOrganizationCatalogueStore store,
    OrganizationCatalogStateProvider stateProvider,
    CatalogueCommandExecutor executor,
    FormReadability readability,
    TimeProvider clock) : IGetCatalogListsHandler, IUpdateListConfigurationHandler
{
    private static readonly string[] Heads = [CatalogHeadKeys.OrganizationDefaults, CatalogTypeKeys.ListOption];

    public async Task<CatalogListsResponse> HandleAsync(RequestContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        await RequireCatalogPermissionAsync(context, cancellationToken).ConfigureAwait(false);
        var state = await stateProvider.GetStateAsync(context.ToDelegatedUser(), context.OrganizationId, Heads, context.LocalUserId, cancellationToken).ConfigureAwait(false);
        state.RequireVerified(Heads);
        var reference = state.Reference!;
        // Security review M-1: bound fields are counted only over the forms (and published options for create_record only) the caller may
        // read, global lists included; a form the caller cannot read contributes nothing.
        var forms = await store.LoadPublishedOptionFormsAsync(context.OrganizationId, cancellationToken).ConfigureAwait(false);
        var access = await readability.GetManyAsync(context, forms.Select(f => f.FormDefinitionId), cancellationToken).ConfigureAwait(false);
        var bound = FormReadability.ReadableOptions(forms, access).Where(o => o.OptionListItemId is not null)
            .Select(o => (List: state.ListOf(o.OptionListItemId!.Value), o.FieldDefinitionId)).Where(x => x.List is not null).Distinct()
            .GroupBy(x => x.List!.Value).ToDictionary(g => g.Key, g => g.Count());
        var lists = reference.GlobalLists.Select(l => (List: l, Items: reference.GlobalListItems.Count(i => i.OptionListId == l.OptionListId)))
            .Concat(state.Rows.OrganizationLists.Where(l => l.LifecycleStatus != "Deleted").Select(l => (List: l, Items: state.Rows.OrganizationListItems.Count(i => i.OptionListId == l.OptionListId))))
            .Select(x => new CatalogListResponse(x.List.OptionListId, x.List.OptionListName, x.List.TenantId is null ? CatalogRowScopes.Global : CatalogRowScopes.Organization, x.List.GlobalListKey,
                x.Items, state.IsListEnabled(x.List.OptionListId), state.ListDefaultItemId(x.List.OptionListId), bound.GetValueOrDefault(x.List.OptionListId)))
            .OrderBy(l => l.ListScope, StringComparer.Ordinal).ThenBy(l => l.OptionListName, StringComparer.CurrentCulture).ThenBy(l => l.OptionListId).ToList();
        return new CatalogListsResponse(state.HeadRevision(CatalogHeadKeys.OrganizationDefaults), state.HeadRevision(CatalogTypeKeys.ListOption), lists);
    }

    public Task<CatalogListsResponse> HandleAsync(RequestContext context, UpdateListConfigurationRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken) =>
        executor.AuditRefusalsAsync(context, AuditActions.OrganizationListDefaultChanged, () => UpdateCoreAsync(context, request, expectedPolicyRevision, idempotencyKey, cancellationToken));
    private async Task<CatalogListsResponse> UpdateCoreAsync(RequestContext context, UpdateListConfigurationRequest request, long expectedPolicyRevision, string idempotencyKey, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        if (request.OptionListId == Guid.Empty || request.DefaultOptionListItemId == Guid.Empty)
        {
            throw new BusinessException("INVALID_REQUEST", 422, "a list id (and, when given, a default item id) is required") { Reason = ErrorReason.Of("LIST_CONFIGURATION_INVALID") };
        }

        var reason = CatalogueValidation.Reason(request.ReasonText, required: false);
        await RequireCatalogPermissionAsync(context, cancellationToken).ConfigureAwait(false);
        var expected = new Dictionary<string, long>(request.ExpectedHeadRevisions ?? new Dictionary<string, long>(), StringComparer.Ordinal) { [CatalogHeadKeys.OrganizationDefaults] = expectedPolicyRevision };
        var digest = CatalogueCommandExecutor.RequestDigest(new { request.OptionListId, request.IsListEnabled, request.DefaultOptionListItemId, reason, expected = expected.OrderBy(e => e.Key, StringComparer.Ordinal) });
        var outcome = await executor.ExecuteAsync(context, idempotencyKey, digest, Heads, (state, changeId) => Task.FromResult(Plan(context, state, changeId, request, reason, expected)), cancellationToken).ConfigureAwait(false);
        if (outcome.NoChange)
        {
            throw new BusinessException(Codes.CatalogNoChange, 422, "the change does not change anything");
        }

        return await HandleAsync(context, cancellationToken).ConfigureAwait(false);
    }

    private CatalogueCommandPlan? Plan(RequestContext context, OrganizationCatalogState state, Guid changeId, UpdateListConfigurationRequest request, string? reason, IReadOnlyDictionary<string, long> expected)
    {
        var list = state.FindList(request.OptionListId) ?? throw new BusinessException("NOT_FOUND", 404, "option list not found");
        if (request.DefaultOptionListItemId is { } item && (state.ListOf(item) != list.OptionListId || !state.ResolveListItem(item).IsAvailable || !request.IsListEnabled))
        {
            throw new BusinessException(Codes.OrganizationDefaultDisabled, 422, "the default must be an available item of an enabled list");
        }

        var current = state.Rows.ListConfigurations.FirstOrDefault(c => c.OptionListId == list.OptionListId);
        if ((current?.IsListEnabled ?? true) == request.IsListEnabled && current?.DefaultOptionListItemId == request.DefaultOptionListItemId)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var replacement = new OrganizationListConfiguration
        {
            // Deterministic per change (review M-1): the id is in the canonical body, so a retried Prepare must be byte-identical.
            OrganizationListConfigurationId = CatalogueCommandExecutor.StagedRowId(changeId, "organization_list_configurations", list.OptionListId.ToString("N")),
            TenantId = context.OrganizationId,
            OptionListId = list.OptionListId,
            DefaultOptionListItemId = request.DefaultOptionListItemId,
            IsListEnabled = request.IsListEnabled,
            ListConfigurationRevision = (current?.ListConfigurationRevision ?? 0) + 1,
            CreatedOn = now,
            CreatedByUserId = context.LocalUserId,
            RowVersionStateName = CatalogRowVersionStates.Staged,
            StagedByOrganizationCatalogChangeId = changeId,
        };
        var candidate = state.Rows with { ListConfigurations = [.. state.Rows.ListConfigurations.Where(c => c.OptionListId != list.OptionListId), replacement] };
        return new CatalogueCommandPlan(AuthorityKinds.ListConfigurationUpdate, CatalogChangeKinds.ListConfigurations, Heads,
            new Dictionary<string, OrganizationCatalogBodyV1>(StringComparer.Ordinal) { [CatalogHeadKeys.OrganizationDefaults] = OrganizationCatalogBodyBuilder.Build(CatalogHeadKeys.OrganizationDefaults, candidate, state.Reference!) },
            new OrganizationCatalogStagedRows([], [replacement], [], [], null, [], current is null ? [] : [current.OrganizationListConfigurationId], [], []),
            reason, expected,
            [new CatalogueAuditEntry(AuditActions.OrganizationListDefaultChanged, "organization list configuration changed",
                new { optionListId = list.OptionListId, previousDefaultOptionListItemId = current?.DefaultOptionListItemId, defaultOptionListItemId = request.DefaultOptionListItemId, isListEnabled = request.IsListEnabled, organizationDefaultsHeadRevision = state.HeadRevision(CatalogHeadKeys.OrganizationDefaults) + 1, authorityCommandId = changeId },
                "option_list", list.OptionListId)]);
    }

    private async Task RequireCatalogPermissionAsync(RequestContext context, CancellationToken cancellationToken)
    {
        var decision = await authorityClient.CheckPermissionAsync(context.ToDelegatedUser(),
            new PermissionCheckRequest(context.OrganizationId, new ResourceReference(ProtectedResourceKind.Organization, context.OrganizationId), ProtectedAction.ManageOrganizationCatalog), cancellationToken).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            throw CatalogueErrors.Forbidden();
        }
    }
}
