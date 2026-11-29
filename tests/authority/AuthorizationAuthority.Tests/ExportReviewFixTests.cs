using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.FieldSearch;
using AuthorizationAuthority.Domain.Features.SecurityCommands;
using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.Sharing;
using EnterpriseForms.Integrity.Exports;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// C12 AI implementation review, Authority findings: exact projections at Bind (3), retained fields classified from the latest version
/// containing them (5), documents and the selection (7), shortened share expiry lowering <c>scopeExpiresOn</c> (8), narrowing during
/// generation as a scope change (9) and the published-read purpose of the signature document (10).
/// </summary>
public sealed class ExportReviewFixTests
{
    private static readonly string[] Floor = ["Confidential", "Restricted"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(ExportWorld World, ExportScopeResolution Resolution, ExportWorld.RecordFacts Record)> SubmittedAsync(bool documents = true, Func<ExportWorld, IReadOnlyList<Guid>>? fields = null, Action<ExportWorld, ExportWorld.RecordFacts>? arrange = null)
    {
        var w = new ExportWorld();
        var record = w.AddRecord(w.FormA);
        w.AllowExport(w.FormA, w.Owner);
        arrange?.Invoke(w, record);
        var resolution = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit, documents: documents, fields: fields?.Invoke(w)), Guid.CreateVersion7(), Ct);
        return (w, resolution, record);
    }

    private static Task<ExportPublication> BindAsync(ExportWorld w, ExportScopeResolution resolution, ExportManifestV1 manifest) =>
        w.Service.BindPublicationAsync(ExportWorld.Actor(w.Owner), resolution.ExportAuthorizationId!.Value, w.Bind(manifest, w.Owner), Guid.CreateVersion7(), Ct);

    private static async Task<AuthorityException> RejectedAsync(ExportWorld w, ExportScopeResolution resolution, ExportManifestV1 manifest, string code)
    {
        var ex = await Assert.ThrowsAsync<AuthorityException>(() => BindAsync(w, resolution, manifest));
        Assert.Equal(code, ex.ErrorCode);
        Assert.NotNull(w.Store.ExportAuthorizations.Single().AuthorizationRevokedOn);
        Assert.Null(w.Store.ExportAuthorizations.Single().PublishedOn);
        return ex;
    }

    /// <summary>Finding 3: a complete projection must list every field item; omitting one is refused (no silent omission under "Complete").</summary>
    [Fact]
    public async Task ACompleteProjectionThatOmitsAReadableItemOrDocumentIsRejected()
    {
        var (w, resolution, _) = await SubmittedAsync();
        using var world = w;
        var manifest = w.Manifest(resolution, w.Owner);
        var record = manifest.Records.Single();
        var omitted = manifest with { Records = [record with { Items = [record.Items[0]] }] };
        Assert.Equal("ITEMS_INCOMPLETE", (await RejectedAsync(w, resolution, omitted, ExportErrorCodes.ManifestRejected)).Message);

        var (w2, resolution2, _) = await SubmittedAsync();
        using var world2 = w2;
        var full = w2.Manifest(resolution2, w2.Owner);
        var withoutDocument = full with { Records = [full.Records.Single() with { Documents = [] }], Documents = [] };
        Assert.Equal("DOCUMENTS_INCOMPLETE", (await RejectedAsync(w2, resolution2, withoutDocument, ExportErrorCodes.ManifestRejected)).Message);
    }

    /// <summary>Finding 3: a partial projection must list exactly the readable top-level items (one more readable item left out is refused).</summary>
    [Fact]
    public async Task APartialProjectionMustListEveryReadableTopLevelItem()
    {
        var (w, resolution, record) = await SubmittedAsync(documents: false, arrange: (x, r) =>
        {
            x.Deny(ResourceTypeNames.FormRecord, r.FormRecordId, "read", x.Owner);
            x.Allow(ResourceTypeNames.FieldItem, r.Items[0].ItemId, "read", x.Owner);
            x.Allow(ResourceTypeNames.FieldItem, r.Items[1].ItemId, "read", x.Owner);
        });
        using var world = w;
        var full = w.Manifest(resolution, w.Owner, documents: false, completeProjection: false);
        var onlyFirst = full with { Records = [full.Records[0] with { Items = [full.Records[0].Items[0]] }], Fields = [.. full.Fields.Where(f => f.FieldDefinitionId == w.FieldA1)] };
        Assert.Equal("ITEMS_INCOMPLETE", (await RejectedAsync(w, resolution, onlyFirst, ExportErrorCodes.ManifestRejected)).Message);

        // A readable value inside a repeating section is not part of a partial projection (V1 never releases it to a partial reader).
        var (w2, resolution2, record2) = await SubmittedAsync(documents: false, arrange: (x, r) =>
        {
            x.Deny(ResourceTypeNames.FormRecord, r.FormRecordId, "read", x.Owner);
            x.Allow(ResourceTypeNames.FieldItem, r.Items[0].ItemId, "read", x.Owner);
            x.Allow(ResourceTypeNames.FieldItem, r.Items[1].ItemId, "read", x.Owner);
            x.Store.ItemIdentities.Single(i => i.ManifestItemId == r.Items[1].ItemId).BoundFormRecordGroupId = Guid.CreateVersion7();
        });
        using var world2 = w2;
        var partial = w2.Manifest(resolution2, w2.Owner, documents: false, completeProjection: false);
        await BindAsync(w2, resolution2, partial with { Records = [partial.Records[0] with { Items = [partial.Records[0].Items[0]] }], Fields = [.. partial.Fields.Where(f => f.FieldDefinitionId == w2.FieldA1)] });
        _ = record;
        _ = record2;
    }

    /// <summary>Finding 7: documents follow the selection (their file field), and a listed document's file field must be a listed field.</summary>
    [Fact]
    public async Task DocumentsFollowTheSelectionAndTheirFileFieldIsListed()
    {
        // All readable fields: the document is expected, and its file field must be listed with its classification.
        var (w, resolution, _) = await SubmittedAsync();
        using var world = w;
        var manifest = w.Manifest(resolution, w.Owner);
        Assert.Contains(manifest.Fields, f => f.FieldDefinitionId == w.FileA && f.FieldClassification == "Confidential");
        var withoutFileField = manifest with { Fields = [.. manifest.Fields.Where(f => f.FieldDefinitionId != w.FileA)] };
        Assert.Equal("DOCUMENT_FIELD_NOT_LISTED", (await RejectedAsync(w, resolution, withoutFileField, ExportErrorCodes.ManifestRejected)).Message);

        // The file field is not selected: no document is expected; listing one is refused, leaving it out binds.
        static IReadOnlyList<Guid> textOnly(ExportWorld x) => [x.FieldA1, x.FieldA2];
        var (w2, resolution2, _) = await SubmittedAsync(fields: textOnly);
        using var world2 = w2;
        var selected = w2.Manifest(resolution2, w2.Owner);
        var listingDocument = selected with { Fields = [.. selected.Fields.Where(f => f.FieldDefinitionId != w2.FileA)] };
        Assert.Equal("DOCUMENT_NOT_AUTHORIZED", (await RejectedAsync(w2, resolution2, listingDocument, ExportErrorCodes.ManifestRejected)).Message);

        var (w3, resolution3, _) = await SubmittedAsync(fields: textOnly);
        using var world3 = w3;
        var plain = w3.Manifest(resolution3, w3.Owner, documents: false);
        await BindAsync(w3, resolution3, plain);
    }

    /// <summary>Finding 9: a projection that narrows after submission (full read lost) is a scope change: 409, revoked, never published.</summary>
    [Fact]
    public async Task NarrowingDuringGenerationIsAScopeChange()
    {
        var (w, resolution, record) = await SubmittedAsync(documents: false);
        using var world = w;
        var manifest = w.Manifest(resolution, w.Owner, documents: false);
        w.Deny(ResourceTypeNames.FormRecord, record.FormRecordId, "read", w.Owner);
        w.Allow(ResourceTypeNames.FieldItem, record.Items[0].ItemId, "read", w.Owner);
        await RejectedAsync(w, resolution, manifest, ExportErrorCodes.ScopeChanged);
        Assert.Equal(ExportRevocationReasonsNames.ScopeChanged, w.Store.ExportAuthorizations.Single().AuthorizationRevocationReasonCode);

        // A widened partial projection is a scope change too (the bound digest describes exactly what was authorized).
        var (w2, resolution2, record2) = await SubmittedAsync(documents: false, arrange: (x, r) =>
        {
            x.Deny(ResourceTypeNames.FormRecord, r.FormRecordId, "read", x.Owner);
            x.Allow(ResourceTypeNames.FieldItem, r.Items[0].ItemId, "read", x.Owner);
        });
        using var world2 = w2;
        var partial = w2.Manifest(resolution2, w2.Owner, documents: false, completeProjection: false);
        w2.Allow(ResourceTypeNames.FieldItem, record2.Items[1].ItemId, "read", w2.Owner);
        await RejectedAsync(w2, resolution2, partial, ExportErrorCodes.ScopeChanged);
    }

    /// <summary>Finding 9: resume refuses a narrowed projection as a scope change too (and revokes).</summary>
    [Fact]
    public async Task ResumeRefusesANarrowedProjection()
    {
        var (w, resolution, record) = await SubmittedAsync(documents: false);
        using var world = w;
        w.Deny(ResourceTypeNames.FormRecord, record.FormRecordId, "read", w.Owner);
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner),
            w.FormScope(ExportResolveModes.Resume, resolution.ExportJobId, documents: false) with { SessionDigestBase64 = w.NewSession(w.Owner) }, Guid.CreateVersion7(), Ct));
        Assert.Equal(ExportErrorCodes.ScopeChanged, refused.ErrorCode);
        Assert.NotNull(w.Store.ExportAuthorizations.Single().AuthorizationRevokedOn);
    }

    /// <summary>Finding 5: a field removed from the latest version keeps its last published classification; the organization floor applies.</summary>
    [Fact]
    public async Task RetainedFieldsAreClassifiedFromTheLatestVersionContainingThemAndNeverBelowTheFloor()
    {
        using var w = new ExportWorld();
        w.AddRecord(w.FormA, withAttachment: false);
        w.AllowExport(w.FormA, w.Owner);
        var v1 = w.Store.PublishedVersions.Single(v => v.FormDefinitionId == w.FormA);
        w.Store.PublishedVersions.Add(new PublishedFormVersion
        {
            PublishedFormVersionId = Guid.CreateVersion7(), OrganizationId = w.Org, FormDefinitionId = w.FormA, FormVersionNumber = 2, LayoutDigest = new byte[32],
            FieldManifestJson = FieldSearchRules.WriteManifest([new(w.FieldA1, "String", "Internal", "Standard", "Surname")]),
        });
        var preview = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Preview), Guid.CreateVersion7(), Ct);
        Assert.Equal("Internal", preview.Fields.Single(f => f.FieldDefinitionId == w.FieldA1).FieldClassification);   // the latest version wins
        Assert.Equal("Confidential", preview.Fields.Single(f => f.FieldDefinitionId == w.FieldA2).FieldClassification); // retained, from v1
        _ = v1;

        // The organization floor raises every weaker classification.
        w.Store.Policies.Add(new OrganizationProtectionPolicy { OrganizationProtectionPolicyId = Guid.CreateVersion7(), OrganizationId = w.Org, MinimumFieldClassification = "Confidential" });
        var floored = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Preview), Guid.CreateVersion7(), Ct);
        Assert.All(floored.Fields, f => Assert.Contains(f.FieldClassification, Floor));

        // "All readable fields" with a retained field publishes: its classification is Authority-held.
        var submitted = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit, documents: false), Guid.CreateVersion7(), Ct);
        var manifest = w.Manifest(submitted, w.Owner, documents: false);
        var reclassified = manifest with { Fields = [.. manifest.Fields.DistinctBy(f => f.FieldDefinitionId).Select(f => f with { FieldClassification = floored.Fields.Single(c => c.FieldDefinitionId == f.FieldDefinitionId).FieldClassification })] };
        await BindAsync(w, submitted, reclassified);
    }

    /// <summary>Finding 5: a submission selecting a field the Authority cannot classify is refused (422) and journaled; preview is not.</summary>
    [Fact]
    public async Task ASubmissionSelectingAnUnclassifiableFieldIsRefused()
    {
        using var w = new ExportWorld();
        w.AddRecord(w.FormA);
        w.AllowExport(w.FormA, w.Owner);
        var unknown = Guid.CreateVersion7();
        await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Preview, fields: [w.FieldA1, unknown]), Guid.CreateVersion7(), Ct);
        var refused = await Assert.ThrowsAsync<AuthorityException>(() => w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.FormScope(ExportResolveModes.Submit, fields: [w.FieldA1, unknown]), Guid.CreateVersion7(), Ct));
        Assert.Equal((ExportErrorCodes.FieldNotExportable, 422), (refused.ErrorCode, refused.HttpStatusCode));
        Assert.Empty(w.Store.ExportAuthorizations);
        Assert.Contains(w.Store.Journal, j => j.JournalEventKind == ExportJournalKinds.Refused && j.JournalEventBodyJson.Contains(ExportErrorCodes.FieldNotExportable, StringComparison.Ordinal));
    }

    /// <summary>Finding 8: a share that expires earlier than at resolution lowers scopeExpiresOn at the next Check (never later).</summary>
    [Fact]
    public async Task AShortenedShareExpiryLowersTheScopeExpiryAtTheNextCheck()
    {
        var (w, resolution, record) = await SubmittedAsync();
        using var world = w;
        var row = w.Store.ExportAuthorizations.Single();
        Assert.Null(row.ScopeExpiresOn);
        ExportAuthorizationCheckRequest Generation() => new(w.Org, w.SessionOf(w.Owner), ExportCheckPurposes.Generation);
        var id = resolution.ExportAuthorizationId!.Value;

        // A share held by the requester whose expiry is now set (the share is shortened mid-generation).
        var share = Guid.CreateVersion7();
        var expires = DateTimeOffset.UtcNow.AddMinutes(10);
        w.Store.Resources.Add(new AuthorityResource { AuthorityResourceId = Guid.CreateVersion7(), OrganizationId = w.Org, ResourceTypeName = ResourceTypeNames.RecordShare, ResourceEntityId = share, ParentResourceEntityId = record.FormRecordId, ResourceLifecycleState = ResourceLifecycleStates.Active });
        w.Store.ShareMetadata.Add(new ShareResourceMetadata { ShareResourceMetadataId = Guid.CreateVersion7(), OrganizationId = w.Org, RecordShareId = share, ShareExpiresOn = expires });
        w.Store.Edges.Add(new AuthorityRelationshipEdge { AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = w.Org, ResourceTypeName = ResourceTypeNames.RecordShare, ResourceEntityId = share, RelationshipName = "reader", SubjectTypeName = ResourceTypeNames.User, SubjectEntityId = w.Owner });

        var check = await w.Service.CheckAsync(ExportWorld.Actor(w.Owner), id, Generation(), Guid.CreateVersion7(), Ct);
        Assert.Equal(expires, check.ScopeExpiresOn);
        Assert.Equal(expires, row.ScopeExpiresOn);

        // Moved even earlier: lowered again; a later expiry never raises it.
        var earlier = DateTimeOffset.UtcNow.AddMinutes(2);
        w.Store.ShareMetadata.Single(m => m.RecordShareId == share).ShareExpiresOn = earlier;
        Assert.Equal(earlier, (await w.Service.CheckAsync(ExportWorld.Actor(w.Owner), id, Generation(), Guid.CreateVersion7(), Ct)).ScopeExpiresOn);
        w.Store.ShareMetadata.Single(m => m.RecordShareId == share).ShareExpiresOn = DateTimeOffset.UtcNow.AddHours(5);
        Assert.Equal(earlier, (await w.Service.CheckAsync(ExportWorld.Actor(w.Owner), id, Generation(), Guid.CreateVersion7(), Ct)).ScopeExpiresOn);
    }

    /// <summary>Finding 15: the record exporters are listed from the desired state (users only), for security administrators only.</summary>
    [Fact]
    public async Task RecordExportersAreListedForSecurityAdministratorsOnlyWithoutARevisionChange()
    {
        using var w = new ExportWorld();
        var service = new AuthorizationAuthority.Application.Features.FieldSearch.FieldSearchCapabilityService(w.Store, new AuthorizationAuthority.Application.Features.Authorization.PermissionCheckService(w.Store, w.Verifier), FieldSearchApprovalGate.Unavailable);
        AuthorityRelationshipEdge Edge(string relation, string subjectType, Guid subject) => new()
        {
            AuthorityRelationshipEdgeId = Guid.CreateVersion7(), OrganizationId = w.Org, ResourceTypeName = ResourceTypeNames.FormDefinition, ResourceEntityId = w.FormA, RelationshipName = relation,
            SubjectTypeName = subjectType, SubjectEntityId = subject, SubjectRelationName = string.Empty,
        };
        w.Store.Edges.Add(Edge("record_exporter", ResourceTypeNames.User, w.Reader));
        w.Store.Edges.Add(Edge("record_exporter", ResourceTypeNames.User, w.Other));
        w.Store.Edges.Add(Edge("record_exporter", ResourceTypeNames.Team, Guid.CreateVersion7())); // never a team subject in C12; not listed
        w.Store.Edges.Add(Edge("field_searcher", ResourceTypeNames.User, w.Owner));                 // another relation
        var removed = Edge("record_exporter", ResourceTypeNames.User, w.Owner);
        removed.RemovedBySecurityCommandId = Guid.CreateVersion7();
        w.Store.Edges.Add(removed);
        var before = w.Revisions();

        var refused = await Assert.ThrowsAsync<AuthorityException>(() => service.GetRecordExportersAsync(ExportWorld.Actor(w.Owner), new RecordExportersRequest(w.Org, w.FormA), Guid.CreateVersion7(), Ct));
        Assert.Equal(403, refused.HttpStatusCode);

        w.Allow(ResourceTypeNames.Organization, w.Org, "administer_security", w.Owner);
        var listed = await service.GetRecordExportersAsync(ExportWorld.Actor(w.Owner), new RecordExportersRequest(w.Org, w.FormA), Guid.CreateVersion7(), Ct);
        Assert.Equal(new[] { w.Reader, w.Other }.Order(), listed.UserIds);
        Assert.Equal(w.FormA, listed.FormDefinitionId);
        Assert.Equal(before, w.Revisions());

        // An unknown form and another organization's form get the same 404.
        foreach (var form in new[] { Guid.CreateVersion7(), w.FormB })
        {
            if (form == w.FormB)
            {
                w.Store.Resources.Single(r => r.ResourceEntityId == w.FormB).OrganizationId = w.OtherOrg;
            }

            var missing = await Assert.ThrowsAsync<AuthorityException>(() => service.GetRecordExportersAsync(ExportWorld.Actor(w.Owner), new RecordExportersRequest(w.Org, form), Guid.CreateVersion7(), Ct));
            Assert.Equal((404, "NOT_FOUND"), (missing.HttpStatusCode, missing.ErrorCode));
        }
    }

    /// <summary>Finding 10: the signature document is readable by the requester from any live session until the artifact expiry.</summary>
    [Fact]
    public async Task PublishedReadIsBoundToTheRequesterAndTheArtifactExpiryNotTheGenerationDeadline()
    {
        var (w, resolution, _) = await SubmittedAsync();
        using var world = w;
        var id = resolution.ExportAuthorizationId!.Value;
        var other = w.NewSession(w.Owner);
        ExportAuthorizationCheckRequest Read(string session) => new(w.Org, session, ExportCheckPurposes.PublishedRead);

        Assert.Equal(ExportErrorCodes.NotPublished, (await Assert.ThrowsAsync<AuthorityException>(() => w.Service.CheckAsync(ExportWorld.Actor(w.Owner), id, Read(other), Guid.CreateVersion7(), Ct))).ErrorCode);
        await BindAsync(w, resolution, w.Manifest(resolution, w.Owner));
        var row = w.Store.ExportAuthorizations.Single();
        row.GenerationDeadlineOn = DateTimeOffset.UtcNow.AddSeconds(-1);

        var read = await w.Service.CheckAsync(ExportWorld.Actor(w.Owner), id, Read(other), Guid.CreateVersion7(), Ct);
        Assert.NotNull(read.Publication);
        Assert.Equal(ExportErrorCodes.Expired, (await Assert.ThrowsAsync<AuthorityException>(() => w.Service.CheckAsync(ExportWorld.Actor(w.Owner), id, new(w.Org, w.SessionOf(w.Owner), ExportCheckPurposes.Publication), Guid.CreateVersion7(), Ct))).ErrorCode);

        // Another user, and past the artifact expiry: refused.
        Assert.Equal(ExportErrorCodes.AuthorizationNotAvailable, (await Assert.ThrowsAsync<AuthorityException>(() => w.Service.CheckAsync(ExportWorld.Actor(w.Reader), id, Read(w.SessionOf(w.Reader)), Guid.CreateVersion7(), Ct))).ErrorCode);
        row.ArtifactExpiresOn = DateTimeOffset.UtcNow.AddSeconds(-1);
        Assert.Equal(ExportErrorCodes.Expired, (await Assert.ThrowsAsync<AuthorityException>(() => w.Service.CheckAsync(ExportWorld.Actor(w.Owner), id, Read(other), Guid.CreateVersion7(), Ct))).ErrorCode);
    }
}
