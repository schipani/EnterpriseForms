using AuthorizationAuthority.Api.Composition;
using AuthorizationAuthority.Api.Features.SecurityCommands;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.OrganizationCatalogs;
using AuthorizationAuthority.Contracts.V1;
using Microsoft.AspNetCore.Http.HttpResults;

namespace AuthorizationAuthority.Api.Features.OrganizationCatalogs;

/// <summary>
/// Phase C14b (design §3.7; delta-review M5–M8; re-review CM-1, CM-2, X-1): the organization catalogue heads. Business workload credential
/// plus, where stated, the delegated user assertion. No route is a security command, none changes the authorization revision and none signs
/// anything; the Authority recomputes every digest from the bodies it receives. Command states: Prepared → Committed (the commit point) →
/// Finalized; Abandoned (only from Prepared); RecoveryBlocked.
/// </summary>
public static class OrganizationCatalogEndpoints
{
    public static IEndpointRouteBuilder MapOrganizationCatalogEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(InternalApi.Prefix + "/organization-catalogs").WithTags("OrganizationCatalogs").RequireAuthorization(InternalAuthentication.WorkloadPolicy);

        group.MapPost("/heads", static async Task<Ok<OrganizationCatalogHeads>> (OrganizationCatalogHeadsQuery query, HttpContext context, OrganizationCatalogService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.GetHeadsAsync(InternalAuthentication.TryActor(context, validator), query, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("GetOrganizationCatalogHeads")
            .WithSummary("Batched read of the organization's catalogue heads (all twelve or the named keys): state (Finalized, Committed, RecoveryBlocked, Missing), committed revision, Authority-computed committed digest and command, the previous digest while Committed (readers without the finalize marker verify against it), provenance and any pending command. A bound member or the business workload alone. Read-only.");

        group.MapPost("/head-body", static async Task<Ok<OrganizationCatalogHeadBody>> (OrganizationCatalogHeadBodyQuery query, HttpContext context, OrganizationCatalogService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.GetHeadBodyAsync(InternalAuthentication.TryActor(context, validator), query, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("GetOrganizationCatalogHeadBody")
            .WithSummary("The committed canonical body of a head, or the body a named command wrote for it, for the business switch and journal-based recovery. A bound member or the business workload alone. Read-only.");

        group.MapPost("/commands", static async Task<Ok<OrganizationCatalogCommandView>> (PrepareOrganizationCatalogCommandRequest request, HttpContext context, OrganizationCatalogService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.PrepareAsync(InternalAuthentication.RequireActor(context, validator), request, SecurityCommandEndpoints.RequireIdempotencyKey(context), InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("PrepareOrganizationCatalogCommand")
            .WithSummary("Prepare (delegated user; organization owner: manage_organization_catalog / _localization / _settings per moved head, from the Authority's own desired state). Multi-head CAS over every head the change validated against; a pending, RecoveryBlocked or missing head refuses (never superseded). The Authority recomputes each candidate digest from the complete body, checks the cross-head invariants and, for FIELD_OPTION, that every changed row's form is directly readable (create_record-only callers: options of the latest registered published version only). Stores the candidates; no head moves. Idempotency-Key bound to the canonical request and actor. Refusals are journalled.");

        group.MapPost("/commands/{commandId:guid}/commit", static async Task<Ok<OrganizationCatalogCommandView>> (Guid commandId, OrganizationCatalogCommandReference reference, HttpContext context, OrganizationCatalogService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.CommitAsync(InternalAuthentication.TryActor(context, validator), reference.OrganizationId, commandId, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("CommitOrganizationCatalogCommand")
            .WithSummary("The commit point (the issuing user or the business workload). Every Prepare check is repeated against the issuing user's current permissions and the current heads; any refusal abandons the command. Then every moved head advances atomically to Committed and the bodies are journalled. Idempotent.");

        group.MapPost("/commands/{commandId:guid}/finalize", static async Task<Ok<OrganizationCatalogCommandView>> (Guid commandId, FinalizeOrganizationCatalogCommandRequest request, HttpContext context, OrganizationCatalogService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.FinalizeAsync(WorkloadOnly(commandId, context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("FinalizeOrganizationCatalogCommand")
            .WithSummary("The business switched and its visible rows reproduce every committed digest (the issuing user or the business workload). Idempotent; a mismatch changes nothing (409 CATALOG_SWITCH_UNVERIFIED).");

        group.MapPost("/commands/{commandId:guid}/abandon", static async Task<Ok<OrganizationCatalogCommandView>> (Guid commandId, AbandonOrganizationCatalogCommandRequest request, HttpContext context, OrganizationCatalogService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.AbandonAsync(WorkloadOnly(commandId, context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("AbandonOrganizationCatalogCommand")
            .WithSummary("Abandons a Prepared command (never a Committed one; its candidate was never in force). The issuing user or the business workload. Idempotent.");

        group.MapPost("/commands/{commandId:guid}/block", static async Task<Ok<OrganizationCatalogCommandView>> (Guid commandId, BlockOrganizationCatalogCommandRequest request, HttpContext context, OrganizationCatalogService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.BlockAsync(WorkloadOnly(commandId, context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("BlockOrganizationCatalogCommand")
            .WithSummary("Business workload only. A Committed command whose switched rows verify against neither the committed nor the previous digest (or, with reason CHANGE_RECORD_MISSING, RECONCILIATION_UNVERIFIED or SWITCH_FAILED, do not reproduce the committed digest): the command and its heads become RecoveryBlocked (fail closed until the separately authorized operator recovery). Journalled on the audit stream.");

        group.MapPost("/commands/{commandId:guid}/status", static async Task<Ok<OrganizationCatalogCommandView>> (Guid commandId, OrganizationCatalogCommandReference reference, HttpContext context, OrganizationCatalogService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.GetCommandAsync(InternalAuthentication.TryActor(context, validator), reference.OrganizationId, commandId, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("GetOrganizationCatalogCommand")
            .WithSummary("The command's state (the issuing user or the business workload): how the business learns whether the Authority committed after a lost response. Read-only.");

        group.MapPost("/mismatches", static async Task<Ok<OrganizationCatalogHeadView>> (ReportOrganizationCatalogMismatchRequest request, HttpContext context, OrganizationCatalogService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.ReportMismatchAsync(WorkloadOnly(request, context, validator), InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("ReportOrganizationCatalogMismatch")
            .WithSummary("Visible business rows reproduce no acceptable digest of a head: the head (and its Committed command) becomes RecoveryBlocked and an integrity incident is journalled on the Authority audit stream. A bound member or the business workload alone.");

        group.MapPost("/bootstrap", static async Task<Ok<OrganizationCatalogHeads>> (BootstrapOrganizationCatalogueHeadsRequest request, HttpContext context, OrganizationCatalogService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
            {
                if (InternalAuthentication.TryActor(context, validator) is not null)
                {
                    throw AuthorityException.Forbidden("the bootstrap is a business workload operation, never a user's");
                }

                return TypedResults.Ok(await service.BootstrapAsync(request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("BootstrapOrganizationCatalogueHeads")
            .WithSummary("Business workload only (CM-2). Registers all twelve heads of an existing organization, accepted only while it has none: the nine policy heads as the empty set (provenance Command, no business data); ORGANIZATION_DEFAULTS, and LIST_DEPENDENCY / OPTION_AFFINITY when rows exist, as TrustOnFirstUse only where the Authority's deployment permits it (Development/Testing; 403 CATALOG_BOOTSTRAP_NOT_PERMITTED elsewhere). An identical replay returns the heads; otherwise 409 CATALOG_ALREADY_BOOTSTRAPPED.");

        // BL-LANG-01 (C-245): the organization accepts permitted languages (delegated localization manager). The platform plane sets the
        // permitted set (OrganizationLanguageEntitlementEndpoints); nothing here can permit a language.
        group.MapPost("/language-entitlement/enable", static async Task<Ok<OrganizationLanguageEntitlement>> (EnableOrganizationLanguagesRequest request, HttpContext context, OrganizationLanguageEntitlementService service, DelegatedUserAssertionValidator validator, CancellationToken cancellationToken) =>
                TypedResults.Ok(await service.EnableAsync(InternalAuthentication.RequireActor(context, validator), request, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false)))
            .WithName("EnableOrganizationLanguages")
            .WithSummary("BL-LANG-01 (delegated user; organization owner: manage_organization_localization). Clears the awaiting-enablement flag of permitted languages (the organization accepts them) with CAS on the entitlement revision. A language that is not permitted is refused (422 LANGUAGE_NOT_PERMITTED_FOR_ORGANIZATION); a stale revision is 409 LANGUAGE_ENTITLEMENT_REVISION_STALE; languages already accepted are an idempotent success. The accepted languages still need the existing LANGUAGE catalogue policy to be enabled. Journalled on the audit stream before the response.");

        // m13: the exit from RecoveryBlocked is an operator-plane operation (operator credential + two independent approvals), never the
        // business workload credential and never an organization member.
        var operatorGroup = endpoints.MapGroup(InternalApi.Prefix + "/operator").WithTags("Operator").RequireAuthorization(InternalAuthentication.OperatorPolicy);
        operatorGroup.MapPost("/organizations/{organizationId:guid}/catalog-heads/reconciliation", static async Task<Ok<OrganizationCatalogReconciliationResponse>> (Guid organizationId, OrganizationCatalogReconciliationRequest request, HttpContext context, OrganizationCatalogReconciliationService service, CancellationToken cancellationToken) =>
            {
                var operatorName = context.User.FindFirst("workload_name")?.Value ?? "operator";
                return TypedResults.Ok(await service.ReconcileAsync(organizationId, request, operatorName, InternalAuthentication.Correlation(context), cancellationToken).ConfigureAwait(false));
            })
            .WithName("ReconcileOrganizationCatalogHead")
            .WithSummary("m13: reconciliation of a RecoveryBlocked catalogue head. dry_run previews the head, its committed revision and digest and the statement to approve; execution needs two ES256 approvals from distinct registered approvers (OPERATOR_DUAL_CONTROL_UNAVAILABLE where approvals are not available). The Authority re-registers the head from its own stored committed body (never business data) as a new Committed revision of a RECONCILIATION command, which the business then finalizes after verifying its rebuilt rows (or blocks again). Single-use operation id; journaled and alerted.");

        return endpoints;
    }

    /// <summary>Review M-2: integrity outcomes (finalize, abandon, block, mismatch) come from the business workload alone, never a user assertion.</summary>
    private static T WorkloadOnly<T>(T value, HttpContext context, DelegatedUserAssertionValidator validator)
    {
        if (InternalAuthentication.TryActor(context, validator) is not null)
        {
            throw AuthorityException.Forbidden("integrity outcomes are business workload operations, never a user's");
        }

        return value;
    }
}
