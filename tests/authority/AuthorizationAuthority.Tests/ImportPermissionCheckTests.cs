using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C13 WP2 (WP-0 §3.3 "Who may start", AC-C13-13): the read-only import permission check the business asks at job creation, source
/// completion and dry run, before any approval exists. One 403 IMPORT_PERMISSION_REQUIRED for a missing import permission, a missing record
/// creation permission or an inactive or foreign form; no journal entry and no revision change.
/// </summary>
public sealed class ImportPermissionCheckTests
{
    private readonly ImportWorld world = new();

    private Task<ImportPermissionResult> CheckAsync(Guid user, params Guid[] forms) =>
        world.Service.CheckPermissionAsync(ImportWorld.Actor(user), new CheckImportPermissionRequest(world.Org, forms), Guid.CreateVersion7(), ImportWorld.Ct);

    private static async Task RefusedAsync(Func<Task> action)
    {
        var ex = await Assert.ThrowsAsync<AuthorityException>(action);
        Assert.Equal(ImportErrorCodes.PermissionRequired, ex.ErrorCode);
        Assert.Equal(403, ex.HttpStatusCode);
    }

    [Fact]
    public async Task TheImporterHoldingBothPermissionsOnEveryFormIsAllowedAndNothingMoves()
    {
        var before = world.State.AuthorizationRevision;
        var journal = world.Store.Journal.Count;
        var result = await CheckAsync(world.Importer, world.FormA, world.FormB);
        Assert.True(result.Allowed);
        Assert.Equal(before, world.State.AuthorizationRevision);
        Assert.Equal(journal, world.Store.Journal.Count);
    }

    [Fact]
    public async Task AMissingImportPermissionOrRecordCreationOnAnyFormIsOneRefusal()
    {
        await RefusedAsync(() => CheckAsync(world.Other, world.FormA)); // form user without record_importer
        await RefusedAsync(() => CheckAsync(world.Designer, world.FormA)); // a designer holds neither
        await RefusedAsync(() => CheckAsync(world.OrganizationOwner, world.FormA));
        world.RemoveEdge(ResourceTypeNames.FormDefinition, world.FormB, "form_user", world.Importer);
        await RefusedAsync(() => CheckAsync(world.Importer, world.FormA, world.FormB));
        world.RemoveEdge(ResourceTypeNames.FormDefinition, world.FormA, CommandPlanner.RecordImporterRelation, world.Importer);
        await RefusedAsync(() => CheckAsync(world.Importer, world.FormA));
    }

    [Fact]
    public async Task AnUnknownFormAnswersLikeAMissingPermission()
    {
        await RefusedAsync(() => CheckAsync(world.Importer, Guid.CreateVersion7()));
        var invalid = await Assert.ThrowsAsync<AuthorityException>(() => CheckAsync(world.Importer));
        Assert.Equal(422, invalid.HttpStatusCode);
    }

    /// <summary>
    /// Owner decision 2026-11-29 (item 1, verification): absent, foreign, inactive and unpermitted forms get one indistinguishable answer
    /// (same code, status, retryability and detail), whatever their position in the request, so the route discloses no form existence.
    /// </summary>
    [Fact]
    public async Task AbsentForeignInactiveAndUnpermittedFormsGetOneIndistinguishableAnswer()
    {
        // A form registered in another organization, with the importer's edges on it in that organization.
        var foreign = Guid.CreateVersion7();
        world.Store.Resources.Add(new AuthorityResource
        {
            AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = world.OtherOrg, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = foreign,
            ResourceLifecycleState = ResourceLifecycleStates.Active,
        });
        foreach (var relation in new[] { CommandPlanner.RecordImporterRelation, "form_user" })
        {
            world.Store.Edges.Add(new AuthorityRelationshipEdge
            {
                AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = world.OtherOrg, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = foreign,
                RelationshipName = relation, SubjectTypeName = ResourceTypeNames.User, SubjectEntityId = world.Importer, SubjectRelationName = string.Empty,
            });
        }

        // An inactive form of the organization on which the importer still holds both edges.
        var inactive = Guid.CreateVersion7();
        world.AddResource(ResourceTypeNames.FormDefinition, inactive, null);
        world.AddEdge(ResourceTypeNames.FormDefinition, inactive, CommandPlanner.RecordImporterRelation, world.Importer);
        world.AddEdge(ResourceTypeNames.FormDefinition, inactive, "form_user", world.Importer);
        world.Store.Resources.Single(r => r.ResourceEntityId == inactive).ResourceLifecycleState = ResourceLifecycleStates.Revoked;

        // A form of the organization on which the importer holds no edge at all.
        var unpermitted = Guid.CreateVersion7();
        world.AddResource(ResourceTypeNames.FormDefinition, unpermitted, null);

        var answers = new List<AuthorityException>();
        foreach (var form in new[] { Guid.CreateVersion7(), foreign, inactive, unpermitted })
        {
            answers.Add(await Assert.ThrowsAsync<AuthorityException>(() => CheckAsync(world.Importer, form)));
            answers.Add(await Assert.ThrowsAsync<AuthorityException>(() => CheckAsync(world.Importer, world.FormA, form))); // after a permitted form
            answers.Add(await Assert.ThrowsAsync<AuthorityException>(() => CheckAsync(world.Importer, form, world.FormA))); // before a permitted form
        }

        Assert.All(answers, a =>
        {
            Assert.Equal(ImportErrorCodes.PermissionRequired, a.ErrorCode);
            Assert.Equal(403, a.HttpStatusCode);
            Assert.Equal(answers[0].Retryable, a.Retryable);
            Assert.Equal(answers[0].Detail, a.Detail);
        });
    }

    /// <summary>Item 1: the caller is the delegated, independently verified principal, bound to the named organization by its identity binding.</summary>
    [Fact]
    public async Task ThePrincipalMustBeBoundToTheNamedOrganization()
    {
        Task<ImportPermissionResult> As(VerifiedActor actor, Guid organization) =>
            world.Service.CheckPermissionAsync(actor, new CheckImportPermissionRequest(organization, [world.FormA]), Guid.CreateVersion7(), ImportWorld.Ct);

        // A principal with no binding in the organization; the importer naming an organization it is not bound to; the importer's subject
        // under another issuer; a disabled binding.
        var refusals = new List<AuthorityException>
        {
            await Assert.ThrowsAsync<AuthorityException>(() => As(ImportWorld.Actor(Guid.CreateVersion7()), world.Org)),
            await Assert.ThrowsAsync<AuthorityException>(() => As(ImportWorld.Actor(world.Importer), world.OtherOrg)),
            await Assert.ThrowsAsync<AuthorityException>(() => As(new VerifiedActor("https://other-issuer.test", world.Importer.ToString("D"), "enterpriseforms-api"), world.Org)),
        };
        world.Store.Bindings.Single(b => b.OrganizationId == world.Org && b.AuthorityUserId == world.Importer).IdentityBindingEnabled = false;
        refusals.Add(await Assert.ThrowsAsync<AuthorityException>(() => CheckAsync(world.Importer, world.FormA)));

        Assert.All(refusals, r =>
        {
            Assert.Equal(AuthorityErrorCodes.ActorNotBound, r.ErrorCode);
            Assert.Equal(403, r.HttpStatusCode);
        });
    }

    /// <summary>
    /// Item 1: the check is read-only (no revision, journal, command, edge, resource, authorization or item change) on success and on refusal,
    /// and confers nothing: approval, the per-step check and registration each evaluate import_records and create_record themselves.
    /// </summary>
    [Fact]
    public async Task TheCheckRecordsNothingAndConfersNoPermissionOnLaterSteps()
    {
        var revision = world.State.AuthorizationRevision;
        var journal = world.Store.Journal.Count;
        var commands = world.Store.Commands.Count;
        var edges = world.Store.Edges.Count;
        var resources = world.Store.Resources.Count;
        Assert.True((await CheckAsync(world.Importer, world.FormA, world.FormB)).Allowed);
        await RefusedAsync(() => CheckAsync(world.Other, world.FormA));
        await RefusedAsync(() => CheckAsync(world.Importer, Guid.CreateVersion7()));
        Assert.Equal(revision, world.State.AuthorizationRevision);
        Assert.Equal(journal, world.Store.Journal.Count);
        Assert.Equal(commands, world.Store.Commands.Count);
        Assert.Equal(edges, world.Store.Edges.Count);
        Assert.Equal(resources, world.Store.Resources.Count);
        Assert.Empty(world.Store.ImportAuthorizations);
        Assert.Empty(world.Store.ImportItems);

        // A passed check is no approval: there is no authorization to check or to register under.
        var unknown = await Assert.ThrowsAsync<AuthorityException>(() =>
            world.Service.CheckAsync(ImportWorld.Actor(world.Importer), Guid.CreateVersion7(), new CheckImportRequest(world.Org, world.Sessions[world.Importer], []), Guid.CreateVersion7(), ImportWorld.Ct));
        Assert.Equal(ImportErrorCodes.AuthorizationNotAvailable, unknown.ErrorCode);

        // Approval evaluates the permissions itself: a permission lost after a passed check refuses the approval.
        world.RemoveEdge(ResourceTypeNames.FormDefinition, world.FormA, CommandPlanner.RecordImporterRelation, world.Importer);
        var approval = await Assert.ThrowsAsync<AuthorityException>(() => world.ApproveAsync(world.Approval([world.Root(1, "r/1")])));
        Assert.Equal(ImportErrorCodes.PermissionRequired, approval.ErrorCode);
        Assert.Empty(world.Store.ImportAuthorizations);

        // The per-step check and registration evaluate them again: after an approval and a passed permission check, a lost record
        // creation permission refuses CheckImport and registers nothing.
        world.AddEdge(ResourceTypeNames.FormDefinition, world.FormA, CommandPlanner.RecordImporterRelation, world.Importer);
        var root = world.Root(1, "r/1");
        var approved = await world.ApproveAsync(world.Approval([root]));
        var item = (await world.ItemsAsync(approved.ImportAuthorizationId, "r/1")).Single();
        Assert.True((await CheckAsync(world.Importer, world.FormA)).Allowed);
        world.RemoveEdge(ResourceTypeNames.FormDefinition, world.FormA, "form_user", world.Importer);
        var before = world.State.AuthorizationRevision;
        var check = await Assert.ThrowsAsync<AuthorityException>(() =>
            world.Service.CheckAsync(ImportWorld.Actor(world.Importer), approved.ImportAuthorizationId, new CheckImportRequest(world.Org, world.Sessions[world.Importer], []), Guid.CreateVersion7(), ImportWorld.Ct));
        Assert.Equal(ImportErrorCodes.PermissionRequired, check.ErrorCode);
        var register = await Assert.ThrowsAsync<AuthorityException>(() => world.RegisterAsync(approved.ImportAuthorizationId, [ImportWorld.Registration(item)]));
        Assert.Equal(ImportErrorCodes.PermissionRequired, register.ErrorCode);
        Assert.Equal(before, world.State.AuthorizationRevision);
        Assert.DoesNotContain(world.Store.Resources, r => r.ResourceEntityId == root.FormRecordId);
    }
}
