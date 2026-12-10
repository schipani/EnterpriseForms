using AuthorizationAuthority.Contracts.V1;
using EnterpriseForms.PlatformConsole.Composition;
using EnterpriseForms.PlatformConsole.Features.OperatorApprovals;
using EnterpriseForms.PlatformConsole.Features.Session;
using EnterpriseForms.PlatformConsole.Infrastructure;
using Microsoft.AspNetCore.Http.HttpResults;

namespace EnterpriseForms.PlatformConsole.Features.OrganizationOffboarding;

/// <summary>A dry run as the browser may ask for it: the decision, the stage and its inputs; the Authority returns the statement to review.</summary>
public sealed record OffboardingPreviewInput(string Decision, string? Stage = null, Guid? ExportJobId = null, string? ExportManifestSha256 = null, string? LegalHoldDetermination = null, string? LegalHoldReference = null,
    string? PlaceHoldScope = null, Guid? PlaceHoldFormDefinitionId = null, Guid? PlaceHoldFormRecordId = null, bool? AcknowledgeDestructionWithoutTransfer = null, string? AcknowledgedExclusionInventorySha256 = null);

/// <summary>
/// C17 organization offboarding (PB-13, OD-AI-17): the operators' queue, case detail and stage decisions. Every endpoint needs a live
/// console session (and CSRF on POST); the operator is always the session's. The Authority decides everything (stage order, two distinct
/// operators for destructive stages, conflict of interest, single-use evidence); decisions use the console's dry run → fingerprint check →
/// signing → submit flow. Organization identity and case evidence only: no record, document, team or share data.
/// </summary>
public static class OrganizationOffboardingEndpoints
{
    public static IEndpointRouteBuilder MapOrganizationOffboardingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(ConsoleSessionCookie.ApiPath + "/v1").WithTags("OrganizationOffboarding").AddEndpointFilter<RequireOperatorSession>();

        group.MapGet("/offboarding", static async Task<Ok<OffboardingPage>> (string? status, string? cursor, int? limit, HttpContext http, AuthorityPlatformClient authority, OperatorSessionStore store, IHostEnvironment environment, CancellationToken cancellationToken) =>
            {
                var session = RequireOperatorSession.Current(http);
                return TypedResults.Ok(await OperatorSessionGuard.RunAsync(http, session, store, environment, () =>
                    authority.SearchOffboardingAsync(session.SubjectIdentifier, new OffboardingSearchRequest(status, cursor, limit), SessionEndpoints.Correlation(http), cancellationToken)).ConfigureAwait(false));
            })
            .WithName("SearchOrganizationOffboarding")
            .WithSummary("C17 queue: offboarding cases, newest first (15 per page by default, at most 50), optionally of one state.");

        group.MapGet("/offboarding/{caseId:guid}", static async Task<Ok<OffboardingCaseDetail>> (Guid caseId, Guid? exportJobId, HttpContext http, AuthorityPlatformClient authority, OperatorSessionStore store, IHostEnvironment environment, CancellationToken cancellationToken) =>
            {
                var session = RequireOperatorSession.Current(http);
                return TypedResults.Ok(await OperatorSessionGuard.RunAsync(http, session, store, environment, () =>
                    authority.GetOffboardingAsync(session.SubjectIdentifier, caseId, SessionEndpoints.Correlation(http), cancellationToken, exportJobId)).ConfigureAwait(false));
            })
            .WithName("GetOrganizationOffboarding")
            .WithSummary("C17 case: state, stage awaited, stage approvals, revocation counts, disposition report and receipt digest. The Authority records each view before it answers. BL-DOCSEC-01 DS-2a (C-255): the open stage's exclusion inventory (Verify/Freeze preview; Export binding inventory of exportJobId).");

        group.MapPost("/offboarding/{caseId:guid}/preview", static async Task<Ok<OffboardingDecisionResponse>> (Guid caseId, OffboardingPreviewInput input, HttpContext http, AuthorityPlatformClient authority, OperatorSessionStore store, IHostEnvironment environment, CancellationToken cancellationToken) =>
            {
                var session = RequireOperatorSession.Current(http);
                var request = new OffboardingDecisionRequest(input.Decision, input.Stage, null, OperatorDecisionService.StatusCheckJustification, null, null, DryRun: true, input.ExportJobId, input.ExportManifestSha256, input.LegalHoldDetermination, input.LegalHoldReference,
                    input.PlaceHoldScope, input.PlaceHoldFormDefinitionId, input.PlaceHoldFormRecordId, input.AcknowledgeDestructionWithoutTransfer, input.AcknowledgedExclusionInventorySha256);
                return TypedResults.Ok(await OperatorSessionGuard.RunAsync(http, session, store, environment, () =>
                    authority.DecideOffboardingAsync(session.SubjectIdentifier, caseId, request, SessionEndpoints.Correlation(http), cancellationToken)).ConfigureAwait(false));
            })
            .RequireRateLimiting(ConsoleRateLimits.DecisionPolicy)
            .WithName("PreviewOrganizationOffboardingDecision")
            .WithSummary("C17: the Authority's dry run of a decision: eligibility (or the refusal code) and the exact statement and SHA-256 the operator reviews and then signs. Nothing is recorded.");

        foreach (var decision in OffboardingDecisions.All)
        {
            var name = "DecideOrganizationOffboarding" + char.ToUpperInvariant(decision[0]) + decision[1..];
            group.MapPost("/offboarding/{caseId:guid}/" + decision, async Task<Ok<OffboardingDecisionResponse>> (Guid caseId, OffboardingDecisionInput input, HttpContext http, OperatorDecisionService decisions, CancellationToken cancellationToken) =>
                    TypedResults.Ok(await decisions.DecideOffboardingAsync(http, RequireOperatorSession.Current(http), caseId, decision, input, cancellationToken).ConfigureAwait(false)))
                .RequireRateLimiting(ConsoleRateLimits.DecisionPolicy)
                .WithName(name)
                .WithSummary($"C17: the signed-in operator's '{decision}' decision on the case (approve the awaited stage; destructive stages need two different operators).");
        }

        return endpoints;
    }
}
