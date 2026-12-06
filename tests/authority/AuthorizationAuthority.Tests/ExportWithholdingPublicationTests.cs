using System.Text.Json;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.DocumentSecurity;
using EnterpriseForms.Integrity.Exports;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-254; proposal §10.3, OD-DS-11b, OD-DS-11c): export publication re-verifies every withheld document through the
/// Authority's own level resolver (registered Protected at exactly the claimed registration revision), requires the included and withheld
/// documents together to be exactly the authorized document set (disjoint), and refuses an included document that is no longer Secured. A
/// hostile business database can neither withhold a releasable document nor omit one without listing it. Registrations are inserted
/// directly (the PIN core is lane A's).
/// </summary>
public sealed class ExportWithholdingPublicationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Two records of form A, each with an attachment (version 2 current); the second attachment registered at <paramref name="level"/>.</summary>
    private static async Task<(ExportWorld World, ExportScopeResolution Resolution, ExportWorld.RecordFacts Secured, ExportWorld.RecordFacts Protected)> SubmittedAsync(
        string level = "Protected", long revision = 2, bool documents = true)
    {
        var w = new ExportWorld();
        var secured = w.AddRecord(w.FormA);
        var protectedRecord = w.AddRecord(w.FormA);
        w.AllowExport(w.FormA, w.Owner);
        Register(w, protectedRecord, level, revision);
        var resolution = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Submit, [secured.FormRecordId, protectedRecord.FormRecordId]) with { DocumentsIncluded = documents },
            Guid.CreateVersion7(), Ct);
        return (w, resolution, secured, protectedRecord);
    }

    internal static void Register(ExportWorld w, ExportWorld.RecordFacts record, string level, long revision) => w.Store.DocumentRegistrations.Add(new DocumentSecurityRegistration
    {
        DocumentSecurityRegistrationId = Guid.CreateVersion7(), OrganizationId = w.Org, FormRecordId = record.FormRecordId, FileAttachmentId = record.AttachmentId!.Value, DocumentSecurityLevel = level,
        RegistrationRevision = revision, RegisteredByContentChangeOperationId = Guid.CreateVersion7(), RegisteredOnContentRevision = 1, RegistrationCreatedOn = DateTimeOffset.UtcNow,
    });

    /// <summary>The manifest with <paramref name="record"/>'s document withheld (removed from the included lists, listed as withheld).</summary>
    internal static ExportManifestV1 Withholding(ExportManifestV1 manifest, ExportWorld.RecordFacts record, string level = "Protected", long revision = 2, int version = 2) =>
        manifest with
        {
            Records = manifest.Records.Select(r => r.FormRecordId == record.FormRecordId ? r with { Documents = [] } : r).ToList(),
            Documents = manifest.Documents.Where(d => d.FormRecordId != record.FormRecordId).ToList(),
            WithheldDocuments = [new ExportManifestWithheldDocumentV1(record.FormRecordId, record.AttachmentId!.Value, version, level, revision, ExportManifestJsonV1.WithheldReasonPinRequired)],
            Fidelity = ExportManifestJsonV1.PartialFidelity,
        };

    private static Task<ExportPublication> BindAsync(ExportWorld w, ExportScopeResolution resolution, ExportManifestV1 manifest) =>
        w.Service.BindPublicationAsync(ExportWorld.Actor(w.Owner), resolution.ExportAuthorizationId!.Value, w.Bind(manifest, w.Owner), Guid.CreateVersion7(), Ct);

    private static async Task<string> RejectedAsync(ExportWorld w, ExportScopeResolution resolution, ExportManifestV1 manifest)
    {
        var ex = await Assert.ThrowsAsync<AuthorityException>(() => BindAsync(w, resolution, manifest));
        Assert.Equal(ExportErrorCodes.ManifestRejected, ex.ErrorCode);
        Assert.NotNull(w.Store.ExportAuthorizations.Single().AuthorizationRevokedOn);
        Assert.Null(w.Store.ExportAuthorizations.Single().PublishedOn);
        return ex.Message;
    }

    [Fact]
    public async Task ACorrectPartialManifestIsAcceptedAndRecordedAsPartial()
    {
        var (w, resolution, secured, protectedRecord) = await SubmittedAsync();
        using var world = w;
        var manifest = Withholding(w.Manifest(resolution, w.Owner), protectedRecord);

        var publication = await BindAsync(w, resolution, manifest);

        Assert.NotNull(publication);
        var authorization = w.Store.ExportAuthorizations.Single();
        Assert.Equal((1, 1), (authorization.PublishedDocumentCount, authorization.PublishedWithheldDocumentCount));
        var stored = JsonSerializer.Deserialize<List<ExportManifestWithheldDocumentV1>>(authorization.PublishedWithheldDocumentsJson!, CanonicalJson.Options)!;
        Assert.Equal(manifest.WithheldDocuments, stored);
        Assert.Equal([secured.AttachmentId!.Value], manifest.Documents.Select(d => d.FileAttachmentId));

        // The publication journal entry counts it (a count only; never the identifiers).
        var published = w.Store.Journal.Last(j => j.JournalEventKind == "ExportPublished");
        Assert.Contains("\"withheld_document_count\":1", published.JournalEventBodyJson, StringComparison.Ordinal);
        Assert.DoesNotContain(protectedRecord.AttachmentId!.Value.ToString("D"), published.JournalEventBodyJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AFullManifestStillPublishesWithoutAWithheldList()
    {
        var (w, resolution, _, _) = await SubmittedAsync(level: "Secured", revision: 1);
        using var world = w;
        await BindAsync(w, resolution, w.Manifest(resolution, w.Owner));
        var authorization = w.Store.ExportAuthorizations.Single();
        Assert.Equal((2, 0), (authorization.PublishedDocumentCount, authorization.PublishedWithheldDocumentCount));
        Assert.Null(authorization.PublishedWithheldDocumentsJson);
    }

    [Fact]
    public async Task ASecuredDocumentClaimedAsWithheldIsRefused()
    {
        // The business database mislabels a releasable document: the Authority's resolver says Secured (unregistered, pre-cut-over).
        var (w, resolution, secured, protectedRecord) = await SubmittedAsync();
        using var world = w;
        var manifest = Withholding(w.Manifest(resolution, w.Owner), protectedRecord);
        manifest = manifest with
        {
            Records = manifest.Records.Select(r => r with { Documents = [] }).ToList(),
            Documents = [],
            WithheldDocuments = [.. manifest.WithheldDocuments!, new ExportManifestWithheldDocumentV1(secured.FormRecordId, secured.AttachmentId!.Value, 2, "Protected", 1, ExportManifestJsonV1.WithheldReasonPinRequired)],
        };
        Assert.Equal("WITHHELD_DOCUMENT_UNCONFIRMED", await RejectedAsync(w, resolution, manifest));
    }

    [Fact]
    public async Task AWithheldEntryWhoseRegistrationIsMissingAfterTheCutOverIsRefused()
    {
        // Review m8: after the Phase 2 cut-over an attachment that is neither registered nor legacy resolves as RegistrationMissing, never as
        // Protected: a withheld claim on it is unconfirmed (a hostile delete of the registration cannot turn into a withheld listing).
        var (w, resolution, secured, protectedRecord) = await SubmittedAsync();
        using var world = w;
        w.Store.DocumentSecurityPolicies.Add(new OrganizationDocumentSecurityPolicy
        {
            OrganizationDocumentSecurityPolicyId = Guid.CreateVersion7(), OrganizationId = w.Org, EnforcementPhaseName = DocumentSecurityEnforcementPhaseNames.Enforced, EnforcementCutOverContentRevision = 1,
            EnforcementActivatedOn = DateTimeOffset.UtcNow,
        });
        w.Store.DocumentLegacyAttachments.Add(new DocumentSecurityLegacyAttachment
        {
            DocumentSecurityLegacyAttachmentId = Guid.CreateVersion7(), OrganizationId = w.Org, FormRecordId = secured.FormRecordId, FileAttachmentId = secured.AttachmentId!.Value, CutOverContentRevision = 1,
            LegacyRecordedOn = DateTimeOffset.UtcNow,
        });
        w.Store.DocumentRegistrations.RemoveAll(r => r.FileAttachmentId == protectedRecord.AttachmentId);
        var manifest = Withholding(w.Manifest(resolution, w.Owner), protectedRecord);
        Assert.Equal("WITHHELD_DOCUMENT_UNCONFIRMED", await RejectedAsync(w, resolution, manifest));
    }

    [Fact]
    public async Task AnUnlistedOmissionIsRefused()
    {
        var (w, resolution, _, protectedRecord) = await SubmittedAsync();
        using var world = w;
        var full = w.Manifest(resolution, w.Owner);
        var omitted = full with
        {
            Records = full.Records.Select(r => r.FormRecordId == protectedRecord.FormRecordId ? r with { Documents = [] } : r).ToList(),
            Documents = full.Documents.Where(d => d.FormRecordId != protectedRecord.FormRecordId).ToList(),
        };
        Assert.Equal("DOCUMENTS_INCOMPLETE", await RejectedAsync(w, resolution, omitted));
    }

    [Fact]
    public async Task AProtectedDocumentIncludedInsteadOfWithheldIsRefused()
    {
        // Moving an item from withheld to included (as if its content were released) is refused: it is not Secured.
        var (w, resolution, _, _) = await SubmittedAsync();
        using var world = w;
        Assert.Equal("DOCUMENT_SECURITY_CHANGED", await RejectedAsync(w, resolution, w.Manifest(resolution, w.Owner)));
    }

    [Theory]
    [InlineData(5L)]
    [InlineData(2L)]
    public async Task AWithheldEntryWhoseRegistrationRevisionDiffersIsRefused(long revision)
    {
        var (w, resolution, _, protectedRecord) = await SubmittedAsync(revision: 3);
        using var world = w;
        var manifest = Withholding(w.Manifest(resolution, w.Owner), protectedRecord, revision: revision);
        Assert.Equal("WITHHELD_DOCUMENT_UNCONFIRMED", await RejectedAsync(w, resolution, manifest));
    }

    [Fact]
    public async Task AWithheldRetainedVersionDoesNotStandInForTheCurrentOne()
    {
        // Version 1 is a confirmed retained version, but the current version 2 is then neither included nor withheld.
        var (w, resolution, _, protectedRecord) = await SubmittedAsync();
        using var world = w;
        var manifest = Withholding(w.Manifest(resolution, w.Owner), protectedRecord, version: 1);
        Assert.Equal("DOCUMENTS_INCOMPLETE", await RejectedAsync(w, resolution, manifest));
    }

    [Fact]
    public async Task ASealedDocumentIsNeitherWithheldNorIncluded()
    {
        // Sealed is refused as unavailable, never withheld: an export of a record with a Sealed document fails closed (as in DS-1).
        var (w, resolution, _, protectedRecord) = await SubmittedAsync(level: "Sealed");
        using var world = w;
        var manifest = Withholding(w.Manifest(resolution, w.Owner), protectedRecord);
        Assert.Equal("WITHHELD_DOCUMENT_UNCONFIRMED", await RejectedAsync(w, resolution, manifest));

        var (w2, resolution2, _, _) = await SubmittedAsync(level: "Sealed");
        using var world2 = w2;
        Assert.Equal("DOCUMENT_SECURITY_CHANGED", await RejectedAsync(w2, resolution2, w2.Manifest(resolution2, w2.Owner)));
    }

    [Fact]
    public async Task AWithheldEntryOfAnUnauthorizedAttachmentIsRefused()
    {
        var (w, resolution, _, protectedRecord) = await SubmittedAsync();
        using var world = w;
        var manifest = Withholding(w.Manifest(resolution, w.Owner), protectedRecord);
        var foreign = manifest with { WithheldDocuments = [manifest.WithheldDocuments!.Single() with { FileAttachmentId = Guid.CreateVersion7() }] };
        Assert.Equal("DOCUMENT_NOT_AUTHORIZED", await RejectedAsync(w, resolution, foreign));
    }

    [Fact]
    public async Task WithheldDocumentsWithoutDocumentsInTheScopeAreRefused()
    {
        var (w, resolution, _, protectedRecord) = await SubmittedAsync(documents: false);
        using var world = w;
        var manifest = w.Manifest(resolution, w.Owner, documents: false) with
        {
            WithheldDocuments = [new ExportManifestWithheldDocumentV1(protectedRecord.FormRecordId, protectedRecord.AttachmentId!.Value, 2, "Protected", 2, ExportManifestJsonV1.WithheldReasonPinRequired)],
            Fidelity = ExportManifestJsonV1.PartialFidelity,
        };
        Assert.Equal("DOCUMENTS_INCONSISTENT", await RejectedAsync(w, resolution, manifest));
    }

    [Fact]
    public async Task AnIncludedDocumentWhoseRecordedLevelDiffersFromTheAuthorityIsRefused()
    {
        var (w, resolution, _, protectedRecord) = await SubmittedAsync();
        using var world = w;
        var manifest = Withholding(w.Manifest(resolution, w.Owner), protectedRecord);
        // The Authority's level of the Secured (unregistered, pre-cut-over) attachment is Secured at revision 0, not 7.
        manifest = manifest with { Documents = manifest.Documents.Select(d => d with { DocumentSecurityLevel = "Secured", RegistrationRevision = 7 }).ToList() };
        Assert.Equal("DOCUMENT_SECURITY_CHANGED", await RejectedAsync(w, resolution, manifest));

        var (w2, resolution2, _, protectedRecord2) = await SubmittedAsync();
        using var world2 = w2;
        var matching = Withholding(w2.Manifest(resolution2, w2.Owner), protectedRecord2);
        matching = matching with { Documents = matching.Documents.Select(d => d with { DocumentSecurityLevel = "Secured", RegistrationRevision = 0 }).ToList() };
        Assert.NotNull(await BindAsync(w2, resolution2, matching));
    }
}
