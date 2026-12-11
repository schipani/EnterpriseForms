using System.Security.Cryptography;
using System.Text.Json;
using EnterpriseForms.Application.Features.Exports.ArtifactFormat;
using EnterpriseForms.Application.Features.Exports.Download;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Application.Features.FormDefinitions.Layout;
using EnterpriseForms.Domain.Features.Imports;
using EnterpriseForms.Integrity.Exports;
using Xunit;
using Package = EnterpriseForms.Api.ContractTests.C17MigrationImportTests.Package;
using World = EnterpriseForms.Api.ContractTests.C17MigrationImportTests.World;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C17 integration (OD-AI-15/16): a MigrationPackage written with the export lane's own format — the typed entry records, the
/// <see cref="ExportJson"/> and manifest serializers, the entry names, the ES256 manifest seal and signature document and the stored ZIP
/// writer the generator and the download use — is imported by the import lane's reader and service with full fidelity: forms and every
/// published version, history replayed as revisions, values (no value skipped), both document versions, the root's lifecycle and the
/// provenance of every revision. A field the export writes that the import does not read, or the reverse, fails here.
/// </summary>
public sealed class C17MigrationRoundTripTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private const string Zone = "America/Toronto";

    [Fact]
    public async Task APackageWrittenInTheExportFormatImportsWithFullFidelity()
    {
        using var package = new Package { Builder = BuildAsync };
        var world = new World(package);
        var job = await world.VerifiedAsync();
        Assert.Equal(MigrationImportJobStates.Verified, job.MigrationJobState);
        Assert.Equal((2, 3, 2, 2), (job.FormCount, job.VersionCount, job.RecordCount, job.HistoryRevisionCount));
        Assert.Equal((2, 0), (job.DocumentCount, job.ExcludedChallengedRecordCount));

        await world.MapAndApproveAsync(job, ignoreAll: true);
        var done = await world.RunAsync(job.MigrationImportJobId);
        Assert.Equal(MigrationImportJobStates.Completed, done.MigrationJobState);
        Assert.Equal((2, 3, 2, 4), (done.ImportedFormCount, done.PublishedVersionCount, done.ImportedRecordCount, done.ImportedRevisionCount));
        Assert.Equal((0, 0), (done.SkippedValueCount, done.SkippedDocumentCount));

        // Forms and versions: new identities, the exported keys, every published version in order.
        var caseForm = world.Forms.Single(f => f.Name == "Case");
        Assert.Equal(["evidence", "family_name", "notes", "phone", "status"], caseForm.Fields.Select(f => f.Key).Order(StringComparer.Ordinal));
        Assert.Equal(2, caseForm.Published.Count);
        Assert.Single(world.Forms.Single(f => f.Name == "Address").Published);
        Assert.All(world.Forms.SelectMany(f => f.Published), layout => Assert.DoesNotContain(package.SourceIds, id => layout.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase)));

        // Values and history: each revision under the imported counterpart of its version; the option by its key; nothing skipped.
        var root = world.Records.Single(r => r.ParentId is null);
        Assert.Equal(["Tremblay", "Tremblay-Roy", "Roy"], root.Revisions.Select(v => v.GetValueOrDefault("family_name")));
        Assert.Equal([1, 1, 2], root.PublishedVersionsAtRevision);
        Assert.Equal(("open", "555-0100"), (root.Revisions[0]["status"], root.Revisions[0]["phone"]));
        Assert.Equal("1 rue Principale", world.Records.Single(r => r.ParentId == root.Id).Revisions[^1]["street"]);

        // Documents: both versions with the exported bytes, version 2 replacing version 1.
        Assert.Equal(2, world.Documents.Sessions.Count);
        Assert.Equal(package.DocumentV1, C17MigrationImportTests.DocumentWriter.Bytes(world.Documents.Sessions[0]));
        Assert.Equal(package.DocumentV2, C17MigrationImportTests.DocumentWriter.Bytes(world.Documents.Sessions[1]));
        Assert.Equal(world.Documents.Sessions[0].Response.FileAttachmentId, world.Documents.Sessions[1].Replaces);

        // Lifecycle and provenance (source actor and time as metadata only).
        Assert.Equal([(root.Id, "Submit")], world.Transitions);
        var provenance = world.Provenance.Where(p => p.FormRecordId == root.Id).OrderBy(p => p.ContentRevision).ToList();
        Assert.Equal([1L, 2L, 2L, 3L, 3L, 3L], provenance.Select(p => p.SourceContentRevision));
        Assert.All(provenance, p => Assert.Equal((C17MigrationImportTests.Importer, C17MigrationImportTests.Organization), (p.ImportedByUserId, p.SourceOrganizationId)));
        Assert.Equal((package.Author, package.EditedOn), (provenance[1].SourceActorPrincipalId, provenance[1].SourceAcceptedOn));
    }

    /// <summary>The package scenario of <see cref="C17MigrationImportTests"/> written exactly as the export generator writes it.</summary>
    private static async Task<byte[]> BuildAsync(Package p)
    {
        var zone = ExportJson.Zone(Zone);
        var entries = new List<(string Name, byte[] Data)>();
        var listed = new List<ExportManifestEntryV1>();
        void Add(string name, byte[] data)
        {
            entries.Add((name, data));
            listed.Add(new ExportManifestEntryV1(name, Package.Sha(data), data.Length));
        }

        ExportRecordValueV1 Text(Guid field, Guid? group, string text, string type = "String") =>
            new(field, group, "FieldValue", Guid.CreateVersion7(), type, ExportJson.TypedValue(type, text, zone), null, null);
        ExportRecordValueV1 Selection(Guid field, Guid option, string label) =>
            new(field, null, "FieldSelection", Guid.CreateVersion7(), "Option", JsonSerializer.SerializeToElement(option.ToString("D")), option, label);

        var ops = new[] { Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7() };
        var witness = Guid.CreateVersion7();
        var rootValues = new List<ExportRecordValueV1> { Text(p.FamilyName, null, "Roy"), Text(p.Notes, witness, "seen at noon"), Text(p.Phone, null, "555-0100") };
        var childValues = new List<ExportRecordValueV1> { Text(p.Street, null, "1 rue Principale") };
        var doc1 = new ExportRecordDocumentV1(p.Attachment, 1, p.Evidence, ExportEntryNames.Document(p.Attachment, 1, "evidence.pdf"), "application/pdf", p.DocumentV1.Length, Package.Sha(p.DocumentV1), true);
        var doc2 = new ExportRecordDocumentV1(p.Attachment, 2, p.Evidence, ExportEntryNames.Document(p.Attachment, 2, "evidence.pdf"), "application/pdf", p.DocumentV2.Length, Package.Sha(p.DocumentV2), false);
        var owner = new ExportPrincipalClaimV1("User", p.Owner);
        var author = new ExportPrincipalClaimV1("User", p.Author);

        // Records (schema 2 for a governance export), each followed by its history and its documents, as the generator writes them.
        var root = new ExportRecordEntryV1(2, p.Root, p.CaseForm, p.CaseV2, 3, ops[2], "Complete", "Submitted", p.EditedOn.AddDays(1), Zone, rootValues, [p.Child], [doc1, doc2], owner, author);
        Add(ExportEntryNames.Record(p.Root), ExportJson.Serialize(root));
        var history1Values = new List<ExportRecordValueV1> { Text(p.FamilyName, null, "Tremblay"), Selection(p.Status, p.Open, "Open"), Text(p.Phone, null, "555-0100") };
        var history2Values = new List<ExportRecordValueV1> { Text(p.FamilyName, null, "Tremblay-Roy"), Selection(p.Status, p.Open, "Open"), Text(p.Phone, null, "555-0100") };
        var history1 = new ExportHistoryEntryV1(1, p.Root, p.CaseForm, p.CaseV1, 1, ops[0], "Draft", null, Zone, history1Values, [], p.EditedOn.AddDays(-1), "Unknown", null);
        var history2 = new ExportHistoryEntryV1(1, p.Root, p.CaseForm, p.CaseV1, 2, ops[1], "Draft", null, Zone, history2Values, [new ExportHistoryDocumentReferenceV1(p.Attachment, 1, p.Evidence)], p.EditedOn, "User", author);
        Add(ExportEntryNames.History(p.Root, 1), ExportJson.Serialize(history1));
        Add(ExportEntryNames.History(p.Root, 2), ExportJson.Serialize(history2));
        Add(doc1.EntryName, p.DocumentV1);
        Add(doc2.EntryName, p.DocumentV2);
        var child = new ExportRecordEntryV1(2, p.Child, p.AddressForm, p.AddressV1, 1, ops[3], "Complete", "Draft", null, Zone, childValues, [], [], null, author, new ExportParentLinkV1(p.Root, p.Relationship, 1));
        Add(ExportEntryNames.Record(p.Child), ExportJson.Serialize(child));

        // Layouts part: the record versions' layouts, then the governance definitions and identity claims.
        static JsonElement Layout(string title, params (Guid Field, string Label)[] fields) => JsonSerializer.SerializeToElement(new
        {
            layoutSchemaVersion = 1,
            title,
            sections = new[] { new { sectionKey = "main", title, gridColumns = 4, elements = fields.Select(f => new { kind = "field", fieldDefinitionId = f.Field, control = "text", label = f.Label }).ToArray() } },
        });
        var caseV1 = Layout("Case", (p.FamilyName, "Family name"), (p.Status, "Status"), (p.Phone, "Phone"), (p.Evidence, "Evidence"));
        var caseV2 = Layout("Case", (p.FamilyName, "Family name"), (p.Status, "Status"), (p.Notes, "Notes"), (p.Evidence, "Evidence"));
        var addressV1 = Layout("Address", (p.Street, "Street"));
        Add(ExportEntryNames.Layout(p.CaseV2), JsonSerializer.SerializeToUtf8Bytes(caseV2));
        Add(ExportEntryNames.Layout(p.AddressV1), JsonSerializer.SerializeToUtf8Bytes(addressV1));

        static ExportFieldDefinitionV1 Field(Guid id, string key, string name, string type, string classification, string protection, Guid? group = null, IReadOnlyList<ExportFieldOptionV1>? options = null) =>
            new(id, key, name, string.Empty, type, classification, protection, false, "Available", "Single", group, options ?? []);
        var caseDefinition = new ExportFormDefinitionEntryV1(1, p.CaseForm, "Case", string.Empty, "en", "Latest", "Active", p.CaseV2,
            new[]
            {
                Field(p.Evidence, "evidence", "Evidence", "File", "Confidential", "ApplicationEncrypted"),
                Field(p.FamilyName, "family_name", "Family name", "String", "Confidential", "ApplicationEncrypted"),
                Field(p.Notes, "notes", "Notes", "String", "Confidential", "ApplicationEncrypted", p.Witnesses),
                Field(p.Phone, "phone", "Phone", "String", "Internal", "Standard"),
                Field(p.Status, "status", "Status", "Option", "Internal", "Standard", options: [new(p.Open, "open", "Open", 1, true), new(p.Closed, "closed", "Closed", 2, false)]),
            },
            [new ExportGroupDefinitionV1(p.Witnesses, "witnesses", "Witnesses", "Available")],
            [new ExportRelationshipDefinitionV1(p.Relationship, "addresses", "Addresses", p.AddressForm, 0, 250, "Active")],
            [new ExportFormVersionSummaryV1(p.CaseV1, 1, 1, p.EditedOn, "first", null), new ExportFormVersionSummaryV1(p.CaseV2, 2, 1, p.EditedOn, "second", null)]);
        var addressDefinition = new ExportFormDefinitionEntryV1(1, p.AddressForm, "Address", string.Empty, "fr", "Latest", "Active", p.AddressV1,
            [Field(p.Street, "street", "Street", "String", "Internal", "Standard")], [], [], [new ExportFormVersionSummaryV1(p.AddressV1, 1, 1, p.EditedOn, "first", null)]);
        foreach (var (definition, versions) in new[] { (caseDefinition, new[] { (p.CaseV1, 1, caseV1), (p.CaseV2, 2, caseV2) }), (addressDefinition, new[] { (p.AddressV1, 1, addressV1) }) }.OrderBy(d => d.Item1.FormDefinitionId))
        {
            Add(ExportEntryNames.DefinitionForm(definition.FormDefinitionId), ExportJson.Serialize(definition));
            foreach (var (versionId, number, layout) in versions)
            {
                Add(ExportEntryNames.DefinitionVersion(versionId), ExportJson.Serialize(new ExportFormVersionEntryV1(1, versionId, definition.FormDefinitionId, number, 1, layout)));
            }
        }

        var users = new[] { p.Owner, p.Author }.Order().Select(u => new ExportUserClaimV1(u, "Person " + u.ToString("N")[..6], null, "subject-" + u.ToString("N")[..6])).ToList();
        Add(ExportEntryNames.Principals, ExportJson.Serialize(new ExportPrincipalsEntryV1(1, users, [])));

        // The schema 3 manifest, sealed and signed exactly as the generator and the download do.
        var job = Guid.CreateVersion7();
        var authorization = Guid.CreateVersion7();
        var requester = Guid.CreateVersion7();
        var publishedOn = new DateTimeOffset(2026, 12, 3, 10, 30, 0, 123, TimeSpan.Zero);
        static IReadOnlyList<ExportManifestItemV1> Items(IEnumerable<ExportRecordValueV1> values) => values.Select(v => new ExportManifestItemV1(v.ItemKind, v.ItemId, v.FieldDefinitionId, v.FormRecordGroupId)).ToList();
        var records = new List<ExportManifestRecordV1>
        {
            new(p.Root, p.CaseForm, p.CaseV2, 3, ops[2], new string('a', 64), 6, Items(rootValues), [new(p.Attachment, 1), new(p.Attachment, 2)], [p.Child]),
            new(p.Child, p.AddressForm, p.AddressV1, 1, ops[3], new string('c', 64), 2, Items(childValues), [], []),
        };
        var recordSetDigest = ExportManifestSealV1.RecordSetDigest(records.Select(r => new ExportRecordLineV1(r.FormRecordId, r.FormDefinitionId, r.CommittedOperationId)));
        // Review C17-m6: each definition version names the canonical digest of its layout (the generator reads it from the version entry).
        var layoutOf = new Dictionary<Guid, JsonElement> { [p.CaseV1] = caseV1, [p.CaseV2] = caseV2, [p.AddressV1] = addressV1 };
        var definitions = new[] { caseDefinition, addressDefinition }.OrderBy(d => d.FormDefinitionId)
            .Select(d => new ExportManifestDefinitionV3(d.FormDefinitionId, ExportEntryNames.DefinitionForm(d.FormDefinitionId), d.Versions.Select(v => new ExportManifestDefinitionVersionV3(v.FormVersionId, v.VersionNumber, ExportEntryNames.DefinitionVersion(v.FormVersionId),
                FormLayoutDigests.CanonicalDigestHex(layoutOf[v.FormVersionId].GetRawText()))).ToList()))
            .ToList();
        var manifest = new ExportManifestV1(ExportManifestJsonV1.SchemaVersion3, job, p.SourceOrganization, p.Intent, "JsonArchive", publishedOn.AddMinutes(-1), requester, authorization, recordSetDigest, 7,
            new ExportManifestValueConventionsV1(ExportManifestJsonV1.InvariantValueFormat, Zone), new ExportManifestIdentityMappingV1(ExportManifestJsonV1.OrganizationLocalIdentifiers, true),
            [new(p.FamilyName, p.CaseForm, "Family name", "String", "Confidential", "en"), new(p.Street, p.AddressForm, "Street", "String", "Internal", "fr")],
            records,
            [new(p.Attachment, 1, p.Root, "application/pdf", p.DocumentV1.Length, Package.Sha(p.DocumentV1)), new(p.Attachment, 2, p.Root, "application/pdf", p.DocumentV2.Length, Package.Sha(p.DocumentV2))],
            listed, false, null,
            [new(p.CaseForm, p.CaseV2, "en"), new(p.AddressForm, p.AddressV1, "fr")])
        {
            Governance = new ExportManifestGovernanceV3(Guid.CreateVersion7(), "Organization", null, Guid.CreateVersion7(), p.TargetOrganization, p.TargetApprovedBy, true, p.ExcludedChallengedRecords, RetainedVersionsComplete: true),
            Definitions = definitions,
            // Review C17-m5: each revision carries the accepted commit's leaf count and its field items.
            Histories = [new ExportManifestHistoryV3(p.Root, [new(1, ops[0], ExportEntryNames.History(p.Root, 1), 4, Items(history1Values)), new(2, ops[1], ExportEntryNames.History(p.Root, 2), 5, Items(history2Values))])],
            IdentitiesEntryName = ExportEntryNames.Principals,
        };
        var manifestBytes = ExportManifestJsonV1.Serialize(manifest);
        var statement = new ExportManifestStatementV1(p.SourceOrganization, job, authorization, requester, recordSetDigest, Package.Sha(manifestBytes), null, new string('b', 64), p.Intent, "JsonArchive",
            publishedOn, C17MigrationImportTests.KeyName, 1);
        var statementBytes = ExportManifestSealV1.Serialize(statement);
        var signature = p.Key.SignData(statementBytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var publication = new AuthorityExportPublication(statement.ManifestSha256, statement.RecordSetDigest, statement.ArtifactPartsDigest, null, [],
            Convert.ToBase64String(statementBytes), Convert.ToBase64String(signature), "ES256", C17MigrationImportTests.KeyName, 1, publishedOn, publishedOn.AddDays(1));
        entries.Add((ExportEntryNames.Manifest, manifestBytes));
        entries.Add((ExportEntryNames.ManifestSignature, ExportJson.Serialize(ExportSignatureDocuments.Build(publication))));

        using var output = new MemoryStream();
        var zip = new StoredZipWriter(output, publishedOn);
        foreach (var (name, data) in entries)
        {
            var crc = Crc32Accumulator.Create();
            crc.Append(data);
            await zip.BeginEntryAsync(new StoredZipEntry(name, data.Length, crc.Value), Ct);
            await zip.WriteAsync(data, Ct);
            zip.EndEntry();
        }

        await zip.FinishAsync(Ct);
        return output.ToArray();
    }
}
