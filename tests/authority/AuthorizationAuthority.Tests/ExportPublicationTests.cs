using System.Security.Cryptography;
using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Features.Exports;
using AuthorizationAuthority.Application.Features.SearchIndex;
using AuthorizationAuthority.Application.Features.SecurityCommands;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Organizations;
using EnterpriseForms.Integrity;
using EnterpriseForms.Integrity.Exports;
using EnterpriseForms.Integrity.Search;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// Phase C12 WP1 (WP-0 §3.8.1, §3.9; AC-C12-06, AC-C12-16): Bind publication checks 1-7 against Authority facts, bind once per job, the
/// ES256 statement verifiable with the pinned key alone, purpose separation from the search seal, and single-use download authorizations.
/// </summary>
public sealed class ExportPublicationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(ExportWorld World, ExportScopeResolution Resolution)> SubmittedAsync(bool related = false, bool documents = true, Action<ExportWorld>? arrange = null)
    {
        var w = new ExportWorld();
        var parent = w.AddRecord(w.FormA);
        w.AddRecord(w.FormB, parent: parent.FormRecordId);
        w.AllowExport(w.FormA, w.Owner);
        w.AllowExport(w.FormB, w.Owner);
        arrange?.Invoke(w);
        var resolution = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Submit, [parent.FormRecordId], related: related) with { DocumentsIncluded = documents }, Guid.CreateVersion7(), Ct);
        return (w, resolution);
    }

    private static Task<ExportPublication> BindAsync(ExportWorld w, ExportScopeResolution resolution, ExportManifestV1 manifest, IReadOnlyList<ExportArtifactPart>? parts = null) =>
        w.Service.BindPublicationAsync(ExportWorld.Actor(w.Owner), resolution.ExportAuthorizationId!.Value, w.Bind(manifest, w.Owner, parts: parts), Guid.CreateVersion7(), Ct);

    [Fact]
    public async Task PublicationSignsAStatementVerifiableWithThePinnedKeyAlone()
    {
        var (w, resolution) = await SubmittedAsync(related: true);
        using var world = w;
        var manifest = w.Manifest(resolution, w.Owner);
        var parts = new List<ExportArtifactPart> { new(1, Guid.CreateVersion7(), new string('1', 64)), new(2, Guid.CreateVersion7(), new string('2', 64)) };
        var publication = await BindAsync(w, resolution, manifest, parts);

        var statementBytes = Convert.FromBase64String(publication.StatementBase64);
        var signature = Convert.FromBase64String(publication.SignatureBase64);
        var statement = ExportManifestSealV1.Parse(statementBytes);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(ExportManifestJsonV1.Serialize(manifest))), statement.ManifestSha256);
        Assert.Equal(resolution.RecordSetDigestHex, statement.RecordSetDigest);
        Assert.Equal(ExportManifestSealV1.RecordSetDigest(manifest.Records.Select(r => new ExportRecordLineV1(r.FormRecordId, r.FormDefinitionId, r.CommittedOperationId))), statement.RecordSetDigest);
        Assert.Equal(ExportManifestSealV1.PartsDigest(parts.Select(p => new ExportArtifactPartV1(p.PartSequence, p.PartAttemptId, p.CiphertextSha256Hex))), statement.ArtifactPartsDigest);
        Assert.Equal((w.Org, resolution.ExportJobId!.Value, resolution.ExportAuthorizationId!.Value, w.Owner), (statement.OrganizationId, statement.ExportJobId, statement.ExportAuthorizationId, statement.RequestedByUserId));
        Assert.Null(statement.ContentSha256);
        Assert.Equal((ExportWorld.ExportKeyName, 1), (statement.SigningKeyName, statement.SigningKeyVersion));
        Assert.Equal(64, signature.Length);

        // A recipient needs only the statement bytes, the signature and the pinned public key.
        using var pinned = ECDsa.Create();
        pinned.ImportSubjectPublicKeyInfo(Convert.FromBase64String(w.Service.GetSigningKeys().Keys.Single().SubjectPublicKeyInfoBase64), out _);
        Assert.True(pinned.VerifyData(statementBytes, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.Equal(ExportSealVerificationOutcome.Valid, w.SealVerifier.Verify(statementBytes, signature));
        var key = w.Service.GetSigningKeys().Keys.Single();
        Assert.Equal(SearchSealSignatureV1.Thumbprint(w.SealKey.ExportSubjectPublicKeyInfo()), key.Sha256FingerprintHex);
        Assert.True(key.CurrentSigningKey);

        // Any modified byte, or another job's statement, fails.
        var tampered = (byte[])statementBytes.Clone();
        tampered[^20] ^= 1;
        Assert.NotEqual(ExportSealVerificationOutcome.Valid, w.SealVerifier.Verify(tampered, signature));
        var other = ExportManifestSealV1.Serialize(statement with { ExportJobId = Guid.CreateVersion7() });
        Assert.Equal(ExportSealVerificationOutcome.Invalid, w.SealVerifier.Verify(other, signature));
    }

    [Fact]
    public async Task AParentAndItsChildNamedExplicitlyWithoutRelatedRecordsBindWithoutChildLinks()
    {
        // C12 WP2 fix of check (4): the child links are the children the Authority resolved (none without related records, as check (7)
        // requires), not every parent edge between two records that the caller named explicitly.
        using var w = new ExportWorld();
        var parent = w.AddRecord(w.FormA);
        var child = w.AddRecord(w.FormB, parent: parent.FormRecordId);
        w.AllowExport(w.FormA, w.Owner);
        w.AllowExport(w.FormB, w.Owner);
        var resolution = await w.Service.ResolveAsync(ExportWorld.Actor(w.Owner), w.ListScope(ExportResolveModes.Submit, [parent.FormRecordId, child.FormRecordId]), Guid.CreateVersion7(), Ct);
        var manifest = w.Manifest(resolution, w.Owner);
        Assert.All(manifest.Records, r => Assert.Empty(r.ChildFormRecordIds));

        var publication = await BindAsync(w, resolution, manifest);
        Assert.Equal(resolution.RecordSetDigestHex, ExportManifestSealV1.Parse(Convert.FromBase64String(publication.StatementBase64)).RecordSetDigest);
    }

    [Fact]
    public async Task BindIsOncePerJobIdempotentForIdenticalInputsAndRevokingForOthers()
    {
        var (w, resolution) = await SubmittedAsync();
        using var world = w;
        var manifest = w.Manifest(resolution, w.Owner);
        var parts = new List<ExportArtifactPart> { new(1, Guid.CreateVersion7(), new string('d', 64)) };
        var first = await BindAsync(w, resolution, manifest, parts);
        var retry = await BindAsync(w, resolution, manifest, parts);
        Assert.Equal(first.SignatureBase64, retry.SignatureBase64);
        Assert.Equal(first.StatementBase64, retry.StatementBase64);
        Assert.Single(w.Store.Journal, j => j.JournalEventKind == ExportJournalKinds.Published);

        // A second, different publication of the same job (another part attempt): refused, and the authorization is revoked.
        var conflict = await Assert.ThrowsAsync<AuthorityException>(() => BindAsync(w, resolution, manifest, [new(1, Guid.CreateVersion7(), new string('d', 64))]));
        Assert.Equal(ExportErrorCodes.PublicationConflict, conflict.ErrorCode);
        Assert.NotNull(w.Store.ExportAuthorizations.Single().AuthorizationRevokedOn);
        Assert.Equal(first.StatementBase64, Convert.ToBase64String(w.Store.ExportAuthorizations.Single().PublishedStatementBytes!));
    }

    public static TheoryData<string> Tampering => new()
    {
        "identity", "record-missing", "form-swapped", "operation-swapped", "merkle", "merkle-on-partial", "child-link-missing", "child-link-extra",
        "item-unknown", "item-anchor", "document-unknown-version", "document-null-version", "classification", "time-zone", "content-changed", "field-not-selected",
    };

    [Theory]
    [MemberData(nameof(Tampering))]
    public async Task EveryClaimTheAuthorityCannotConfirmIsRejectedAndRevokes(string tampering)
    {
        // merkle-on-partial: the caller is a partial reader of the parent from submission on (a projection that changes after submission
        // is a scope change, C12 review finding 9), and the manifest still claims the complete projection's Merkle root.
        var (w, resolution) = await SubmittedAsync(related: true, arrange: tampering != "merkle-on-partial" ? null : x =>
        {
            var parentRecord = x.Records.Values.Single(r => r.FormDefinitionId == x.FormA);
            x.Deny(ResourceTypeNames.FormRecord, parentRecord.FormRecordId, "read", x.Owner);
            foreach (var item in parentRecord.Items)
            {
                x.Allow(ResourceTypeNames.FieldItem, item.ItemId, "read", x.Owner);
            }
        });
        using var world = w;
        var manifest = w.Manifest(resolution, w.Owner);
        var parent = manifest.Records[0].ChildFormRecordIds.Count > 0 ? manifest.Records[0] : manifest.Records[1];
        var child = manifest.Records.Single(r => r.FormRecordId != parent.FormRecordId);
        ExportManifestRecordV1 Swap(ExportManifestRecordV1 record, ExportManifestRecordV1 replacement) => replacement;
        List<ExportManifestRecordV1> With(ExportManifestRecordV1 changed) => [.. manifest.Records.Select(r => r.FormRecordId == changed.FormRecordId ? Swap(r, changed) : r)];
        var expected = "";
        switch (tampering)
        {
            case "identity":
                manifest = manifest with { ExportJobId = Guid.CreateVersion7() };
                expected = "MANIFEST_IDENTITY_MISMATCH";
                break;
            case "record-missing":
                manifest = manifest with { Records = [parent with { ChildFormRecordIds = [] }] };
                expected = "RECORD_SET_MISMATCH";
                break;
            case "form-swapped":
                manifest = manifest with { Records = With(child with { FormDefinitionId = w.FormA }) };
                expected = "RECORD_SET_MISMATCH";
                break;
            case "operation-swapped":
                manifest = manifest with { Records = With(child with { CommittedOperationId = Guid.CreateVersion7() }) };
                expected = "RECORD_SET_MISMATCH";
                break;
            case "merkle":
                manifest = manifest with { Records = With(parent with { MerkleRoot = new string('0', 64) }) };
                expected = "MERKLE_MISMATCH";
                break;
            case "merkle-on-partial":
                manifest = manifest with { Records = With(parent with { Documents = [] }), Documents = [.. manifest.Documents.Where(d => d.FormRecordId != parent.FormRecordId)] };
                expected = "MERKLE_MISMATCH";
                break;
            case "child-link-missing":
                manifest = manifest with { Records = With(parent with { ChildFormRecordIds = [] }) };
                expected = "CHILD_LINKS_MISMATCH";
                break;
            case "child-link-extra":
                manifest = manifest with { Records = With(child with { ChildFormRecordIds = [parent.FormRecordId] }) };
                expected = "CHILD_LINKS_MISMATCH";
                break;
            case "item-unknown":
                manifest = manifest with { Records = With(parent with { Items = [.. parent.Items, new ExportManifestItemV1("FieldValue", Guid.CreateVersion7(), w.FieldA1, null)] }) };
                expected = "ITEM_NOT_AUTHORIZED";
                break;
            case "item-anchor":
                manifest = manifest with { Records = With(parent with { Items = [parent.Items[0] with { FormRecordGroupId = Guid.CreateVersion7() }, .. parent.Items.Skip(1)] }) };
                expected = "ITEM_IDENTITY_UNCONFIRMED";
                break;
            case "document-unknown-version":
                manifest = manifest with { Records = With(parent with { Documents = [parent.Documents[0] with { VersionNumber = 7 }] }), Documents = [.. manifest.Documents.Select(d => d.FormRecordId == parent.FormRecordId ? d with { VersionNumber = 7 } : d)] };
                expected = "DOCUMENT_NOT_AUTHORIZED";
                break;
            case "document-null-version":
                var leaf = w.Store.ManifestLeaves.Single(l => l.ManifestItemId == parent.Documents[0].FileAttachmentId && l.RecordManifestCommitId == w.Records[parent.FormRecordId].Head!.RecordManifestCommitId);
                leaf.AttachmentVersionNumber = null;
                expected = "DOCUMENT_VERSION_UNCONFIRMED";
                break;
            case "classification":
                manifest = manifest with { Fields = [.. manifest.Fields.Select(f => f.FieldDefinitionId == w.FieldA2 ? f with { FieldClassification = "Public" } : f)] };
                expected = "FIELD_CLASSIFICATION_MISMATCH";
                break;
            case "time-zone":
                manifest = manifest with { ValueConventions = manifest.ValueConventions with { DateTimeTimeZone = "Europe/Paris" } };
                expected = "MANIFEST_CONVENTIONS_INVALID";
                break;
            case "content-changed":
                var head = w.Store.Heads.Single(h => h.FormRecordId == child.FormRecordId);
                head.CommittedOperationId = Guid.CreateVersion7();
                expected = "CONTENT_CHANGED";
                break;
            case "field-not-selected":
                w.Store.ExportAuthorizations.Single().SelectedFieldDefinitionIdsJson = CanonicalJson.Serialize(new[] { w.FieldA1 });
                expected = "FIELD_NOT_SELECTED";
                break;
        }

        var ex = await Assert.ThrowsAsync<AuthorityException>(() => BindAsync(w, resolution, manifest));
        Assert.Equal(ExportErrorCodes.ManifestRejected, ex.ErrorCode);
        Assert.Equal(expected, ex.Message);
        var row = w.Store.ExportAuthorizations.Single();
        Assert.NotNull(row.AuthorizationRevokedOn);
        Assert.Null(row.PublishedOn);
        Assert.Contains(w.Store.Journal, j => j.JournalEventKind == ExportJournalKinds.Refused && j.JournalEventBodyJson.Contains(ExportErrorCodes.ManifestRejected, StringComparison.Ordinal));
    }

    [Fact]
    public async Task RetainedDocumentVersionsAreConfirmedFromEarlierAcceptedCommitsForFullReadersOnly()
    {
        var (w, resolution) = await SubmittedAsync();
        using var world = w;
        var manifest = w.Manifest(resolution, w.Owner);
        var record = manifest.Records.Single();
        var attachment = record.Documents.Single().FileAttachmentId;
        var withRetained = manifest with
        {
            Records = [record with { Documents = [.. record.Documents, new(attachment, 1)] }],
            Documents = [.. manifest.Documents, new ExportManifestDocumentV1(attachment, 1, record.FormRecordId, "application/pdf", 9, new string('e', 64))],
        };
        var publication = await BindAsync(w, resolution, withRetained);
        Assert.Equal(2, w.Store.ExportAuthorizations.Single().PublishedDocumentCount);
        Assert.NotNull(publication.SignatureBase64);
    }

    [Fact]
    public async Task AnItemWhoseSelectionWasMigratedToAnEncryptedValueStillBindsForAPartialReader()
    {
        // C-222 (review M1): an option field migrated to encryption keeps its item id; its binding keeps the original FieldSelection
        // kind while the leaf is now a FieldValue. Value and selection are one identity class, so the export still binds.
        var (w, resolution) = await SubmittedAsync(documents: false, arrange: x =>
        {
            var record = x.Records.Values.Single(r => r.FormDefinitionId == x.FormA);
            x.Deny(ResourceTypeNames.FormRecord, record.FormRecordId, "read", x.Owner);
            x.Allow(ResourceTypeNames.FieldItem, record.Items[0].ItemId, "read", x.Owner);
            x.Store.ItemIdentities.Single(i => i.ManifestItemId == record.Items[0].ItemId).ManifestItemKindCode = (byte)ManifestItemKind.FieldSelection;
        });
        using var world = w;
        var full = w.Manifest(resolution, w.Owner, documents: false, completeProjection: false);
        var readable = full with { Records = [full.Records[0] with { Items = [full.Records[0].Items[0]] }], Fields = [.. full.Fields.Where(f => f.FieldDefinitionId == w.FieldA1)] };
        await BindAsync(w, resolution, readable);
    }

    [Fact]
    public async Task APartialReaderIsBoundToItsReadableItemsAndHasNoMerkleClaims()
    {
        var (w, resolution) = await SubmittedAsync(documents: false, arrange: x =>
        {
            var record = x.Records.Values.Single(r => r.FormDefinitionId == x.FormA);
            x.Deny(ResourceTypeNames.FormRecord, record.FormRecordId, "read", x.Owner);
            x.Allow(ResourceTypeNames.FieldItem, record.Items[0].ItemId, "read", x.Owner);
        });
        using var world = w;
        var full = w.Manifest(resolution, w.Owner, documents: false, completeProjection: false);
        var readable = full with { Records = [full.Records[0] with { Items = [full.Records[0].Items[0]] }], Fields = [.. full.Fields.Where(f => f.FieldDefinitionId == w.FieldA1)] };
        await BindAsync(w, resolution, readable);

        var (w2, resolution2) = await SubmittedAsync(documents: false, arrange: x =>
        {
            var record = x.Records.Values.Single(r => r.FormDefinitionId == x.FormA);
            x.Deny(ResourceTypeNames.FormRecord, record.FormRecordId, "read", x.Owner);
            x.Allow(ResourceTypeNames.FieldItem, record.Items[0].ItemId, "read", x.Owner);
        });
        using var world2 = w2;
        var hidden = w2.Manifest(resolution2, w2.Owner, documents: false, completeProjection: false);
        var ex = await Assert.ThrowsAsync<AuthorityException>(() => BindAsync(w2, resolution2, hidden));
        Assert.Equal("ITEM_NOT_AUTHORIZED", ex.Message);
    }

    [Fact]
    public async Task DownloadAuthorizationsAreSingleUseSessionBoundAndExpire()
    {
        var (w, resolution) = await SubmittedAsync();
        using var world = w;
        var id = resolution.ExportAuthorizationId!.Value;
        var actor = ExportWorld.Actor(w.Owner);
        var session = w.SessionOf(w.Owner);
        IssueExportDownloadRequest Issue(string? s = null, string? stepUp = HumanCommandStepUpGate.SyntheticStepUpEvidence) => new(w.Org, s ?? session, stepUp);

        var notReady = await Assert.ThrowsAsync<AuthorityException>(() => w.Service.IssueDownloadAuthorizationAsync(actor, id, Issue(), Guid.CreateVersion7(), Ct));
        Assert.Equal(ExportErrorCodes.NotPublished, notReady.ErrorCode);
        await BindAsync(w, resolution, w.Manifest(resolution, w.Owner));
        var noStepUp = await Assert.ThrowsAsync<AuthorityException>(() => w.Service.IssueDownloadAuthorizationAsync(actor, id, Issue(stepUp: null), Guid.CreateVersion7(), Ct));
        Assert.Equal(AuthorityErrorCodes.StepUpRequired, noStepUp.ErrorCode);

        // A download from another session of the same user is allowed: the download authorization carries its own session binding.
        var laterSession = w.NewSession(w.Owner);
        var download = await w.Service.IssueDownloadAuthorizationAsync(actor, id, Issue(laterSession), Guid.CreateVersion7(), Ct);
        var wrongSession = await Assert.ThrowsAsync<AuthorityException>(() => w.Service.ConsumeDownloadAuthorizationAsync(actor, id, download.ExportDownloadAuthorizationId, new(w.Org, session), Guid.CreateVersion7(), Ct));
        Assert.Equal(ExportErrorCodes.DownloadAuthorizationInvalid, wrongSession.ErrorCode);
        var unconsumedCheck = await Assert.ThrowsAsync<AuthorityException>(() => w.Service.CheckDownloadAsync(actor, id, new(w.Org, laterSession, download.ExportDownloadAuthorizationId), Guid.CreateVersion7(), Ct));
        Assert.Equal(ExportErrorCodes.DownloadAuthorizationInvalid, unconsumedCheck.ErrorCode);

        var admission = await w.Service.ConsumeDownloadAuthorizationAsync(actor, id, download.ExportDownloadAuthorizationId, new(w.Org, laterSession), Guid.CreateVersion7(), Ct);
        Assert.Equal(w.Store.ExportAuthorizations.Single().PublishedStatementBytes, Convert.FromBase64String(admission.Publication.StatementBase64));
        await w.Service.CheckDownloadAsync(actor, id, new(w.Org, laterSession, download.ExportDownloadAuthorizationId), Guid.CreateVersion7(), Ct);
        var reused = await Assert.ThrowsAsync<AuthorityException>(() => w.Service.ConsumeDownloadAuthorizationAsync(actor, id, download.ExportDownloadAuthorizationId, new(w.Org, laterSession), Guid.CreateVersion7(), Ct));
        Assert.Equal(ExportErrorCodes.DownloadAuthorizationInvalid, reused.ErrorCode);

        var expired = await w.Service.IssueDownloadAuthorizationAsync(actor, id, Issue(), Guid.CreateVersion7(), Ct);
        w.Store.ExportDownloadAuthorizations.Single(d => d.ExportDownloadAuthorizationId == expired.ExportDownloadAuthorizationId).DownloadAuthorizationExpiresOn = DateTimeOffset.UtcNow.AddSeconds(-1);
        Assert.Equal(ExportErrorCodes.DownloadAuthorizationInvalid, (await Assert.ThrowsAsync<AuthorityException>(() => w.Service.ConsumeDownloadAuthorizationAsync(actor, id, expired.ExportDownloadAuthorizationId, new(w.Org, session), Guid.CreateVersion7(), Ct))).ErrorCode);

        // Another user's export and another organization's request: the same not-available answer.
        var foreignUser = await Assert.ThrowsAsync<AuthorityException>(() => w.Service.IssueDownloadAuthorizationAsync(ExportWorld.Actor(w.Reader), id, Issue(w.SessionOf(w.Reader)), Guid.CreateVersion7(), Ct));
        Assert.Equal(ExportErrorCodes.AuthorizationNotAvailable, foreignUser.ErrorCode);
        w.AddUser(w.OtherOrg, w.Owner);
        var otherOrgSession = w.Store.Sessions.Last();
        var foreignOrg = await Assert.ThrowsAsync<AuthorityException>(() => w.Service.ConsumeDownloadAuthorizationAsync(actor, id, download.ExportDownloadAuthorizationId, new(w.OtherOrg, Convert.ToBase64String(otherOrgSession.SessionSecretDigest)), Guid.CreateVersion7(), Ct));
        Assert.Equal(ExportErrorCodes.AuthorizationNotAvailable, foreignOrg.ErrorCode);

        // Past the Authority-held artifact expiry nothing is issued, whatever BusinessDb says.
        w.Store.ExportAuthorizations.Single().ArtifactExpiresOn = DateTimeOffset.UtcNow.AddSeconds(-1);
        Assert.Equal(ExportErrorCodes.Expired, (await Assert.ThrowsAsync<AuthorityException>(() => w.Service.IssueDownloadAuthorizationAsync(actor, id, Issue(), Guid.CreateVersion7(), Ct))).ErrorCode);
    }

    [Fact]
    public void ExportAndSearchSealsCannotStandForEachOther()
    {
        using var w = new ExportWorld();
        using var searchKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var searchOptions = new SearchSealOptions { SigningKeyName = "search-entry-seal-v1", SigningKeyVersion = 1, PinnedKeys = [new PinnedSealKey { KeyName = "search-entry-seal-v1", KeyVersion = 1, SubjectPublicKeyInfoBase64 = Convert.ToBase64String(searchKey.ExportSubjectPublicKeyInfo()) }] };
        using var searchVerifier = new SearchSealVerifier(searchOptions);

        var statement = new ExportManifestStatementV1(w.Org, Guid.CreateVersion7(), Guid.CreateVersion7(), w.Owner, new string('1', 64), new string('2', 64), null, new string('3', 64), "AuthorizedProjection", "JsonArchive",
            DateTimeOffset.UnixEpoch.AddYears(56), ExportWorld.ExportKeyName, 1);
        var bytes = ExportManifestSealV1.Serialize(statement);
        var exportSignature = w.SealKey.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        Assert.Equal(ExportSealVerificationOutcome.Valid, w.SealVerifier.Verify(bytes, exportSignature));

        // The search verifier holds no export pin; the export verifier holds no search pin.
        Assert.Equal(SealVerificationOutcome.UnknownKey, searchVerifier.Verify(ExportWorld.ExportKeyName, 1, bytes, exportSignature));
        var searchSigned = searchKey.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        Assert.Equal(ExportSealVerificationOutcome.Invalid, w.SealVerifier.Verify(bytes, searchSigned));
        var renamed = ExportManifestSealV1.Serialize(statement with { SigningKeyName = "search-entry-seal-v1" });
        Assert.Equal(ExportSealVerificationOutcome.UnknownKey, w.SealVerifier.Verify(renamed, searchKey.SignData(renamed, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));

        // A search seal message is not an export statement (other domain): never Valid for the export verifier.
        var searchMessage = System.Text.Encoding.UTF8.GetBytes("DynamicForms/SearchEntrySeal/v1 anything");
        Assert.Equal(ExportSealVerificationOutcome.Invalid, w.SealVerifier.Verify(searchMessage, w.SealKey.SignData(searchMessage, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }

    [Fact]
    public void PinsVerifyOnlyInsideTheirValidityWindow()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var compromised = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
        using var verifier = new ExportManifestVerifier(new ExportManifestSealOptions
        {
            PinnedKeys = [new PinnedExportSealKey { KeyName = "export-manifest-seal-v1", KeyVersion = 1, SubjectPublicKeyInfoBase64 = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()), NotAfter = compromised }],
        });
        byte[] Statement(DateTimeOffset publishedOn) => ExportManifestSealV1.Serialize(new ExportManifestStatementV1(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(),
            new string('1', 64), new string('2', 64), new string('4', 64), new string('3', 64), "AuthorizedProjection", "Csv", publishedOn, "export-manifest-seal-v1", 1));
        var before = Statement(compromised.AddDays(-1));
        var after = Statement(compromised.AddSeconds(1));
        Assert.Equal(ExportSealVerificationOutcome.Valid, verifier.Verify(before, key.SignData(before, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
        Assert.Equal(ExportSealVerificationOutcome.OutsideValidityWindow, verifier.Verify(after, key.SignData(after, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
    }

    [Fact]
    public void TheStatementParserIsStrict()
    {
        var statement = new ExportManifestStatementV1(Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), Guid.CreateVersion7(), new string('1', 64), new string('2', 64), null, new string('3', 64),
            "AuthorizedProjection", "JsonArchive", new DateTimeOffset(2026, 11, 28, 12, 0, 0, 123, TimeSpan.Zero), "export-manifest-seal-v1", 1);
        var canonical = System.Text.Encoding.UTF8.GetString(ExportManifestSealV1.Serialize(statement));
        Assert.StartsWith("{\"domain\":\"EnterpriseForms/ExportManifestSeal/v1\",\"organizationId\":", canonical, StringComparison.Ordinal);
        Assert.Contains("\"publishedOn\":\"2026-11-28T12:00:00.123Z\"", canonical, StringComparison.Ordinal);
        Assert.Equal(statement, ExportManifestSealV1.Parse(System.Text.Encoding.UTF8.GetBytes(canonical)));

        foreach (var bad in new[]
        {
            canonical.Replace("{\"domain\"", "{\"domain\":\"x\",\"domain\"", StringComparison.Ordinal),                       // duplicate key
            canonical.TrimEnd('}') + ",\"extra\":1}",                                                                           // unknown property
            canonical.Replace(",\"organizationId\"", ", \"organizationId\"", StringComparison.Ordinal),                       // whitespace
            canonical.Replace("EnterpriseForms/ExportManifestSeal/v1", "DynamicForms/SearchEntrySeal/v1", StringComparison.Ordinal), // domain
            canonical.Replace(statement.OrganizationId.ToString("D"), statement.OrganizationId.ToString("D").ToUpperInvariant(), StringComparison.Ordinal),
            canonical.Replace(".123Z", "Z", StringComparison.Ordinal),
        })
        {
            Assert.Throws<IntegrityFormatException>(() => ExportManifestSealV1.Parse(System.Text.Encoding.UTF8.GetBytes(bad)));
        }

        Assert.Throws<IntegrityFormatException>(() => ExportManifestSealV1.Serialize(statement with { Format = "Csv" })); // CSV needs contentSha256
    }

    [Fact]
    public void StartupRefusesASharedKeyAndComposesUnavailableOutsideDevelopmentAndTesting()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var spki = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        ExportManifestSealOptions Options(string name, string pin) => new()
        {
            Provider = ExportManifestSealProviderKind.VaultTransit,
            SigningKeyName = name,
            SigningKeyVersion = 1,
            PinnedKeys = [new PinnedExportSealKey { KeyName = name, KeyVersion = 1, SubjectPublicKeyInfoBase64 = pin }],
        };

        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var otherSpki = Convert.ToBase64String(other.ExportSubjectPublicKeyInfo());
        Assert.Throws<InvalidOperationException>(() => ExportManifestSealPolicy.RequireSeparation(Options("search-entry-seal-v1", otherSpki), "search-entry-seal-v1", [spki]));
        Assert.Throws<InvalidOperationException>(() => ExportManifestSealPolicy.RequireSeparation(Options("export-manifest-seal-v1", spki), "search-entry-seal-v1", [spki]));
        Assert.Throws<InvalidOperationException>(() => ExportManifestSealPolicy.RequireSeparation(new ExportManifestSealOptions { Provider = ExportManifestSealProviderKind.LocalDevelopment }, "search-entry-seal-v1", []));
        ExportManifestSealPolicy.RequireSeparation(Options("export-manifest-seal-v1", otherSpki), "search-entry-seal-v1", [spki]);

        foreach (var kind in Enum.GetValues<ExportManifestSealProviderKind>())
        {
            Assert.Equal(ExportManifestSealProviderKind.Unconfigured, ExportManifestSealPolicy.Effective(kind, developmentOrTesting: false));
        }

        Assert.Equal(ExportManifestSealProviderKind.LocalDevelopment, ExportManifestSealPolicy.Effective(ExportManifestSealProviderKind.LocalDevelopment, true));
        Assert.Equal(ExportManifestSealProviderKind.VaultTransit, ExportManifestSealPolicy.Effective(ExportManifestSealProviderKind.VaultTransit, true));
        Assert.Equal(ExportManifestSealProviderKind.Unconfigured, ExportManifestSealPolicy.Effective(ExportManifestSealProviderKind.AzureManagedHsm, true));
    }
}
