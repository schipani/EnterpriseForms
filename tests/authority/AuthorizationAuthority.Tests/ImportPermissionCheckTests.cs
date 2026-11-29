using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Imports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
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
}
