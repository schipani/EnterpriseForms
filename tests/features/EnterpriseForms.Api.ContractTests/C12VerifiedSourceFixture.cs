using System.Reflection;
using System.Security.Cryptography;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports.Generation;
using EnterpriseForms.Application.Features.FormRecords.Encryption;
using EnterpriseForms.Application.Features.FormRecords.Projection;
using EnterpriseForms.Application.Features.FormRecords.Staging;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.FormDefinitions;
using EnterpriseForms.Domain.Features.FormRecords;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// C12 review finding 2: the real <see cref="VerifiedExportRecordSource"/> over in-memory content: staged headers, values and attachment
/// versions per (record, operation); an Authority stand-in answering heads, per-record and batch verification and content history the way
/// the Authority does (complete readers get every item; partial readers their readable and downloadable items); verified decryption that
/// copies the stored bytes. It uses the ids of <see cref="C12ExportWorld"/> (form, version, text and file fields) so the two run together.
/// </summary>
internal sealed class C12VerifiedSourceFixture
{
    internal sealed class Record
    {
        public Guid FormRecordId { get; init; }

        public List<(Guid OperationId, long Revision)> Operations { get; } = [];

        public Dictionary<Guid, (FormRecordRevision Header, List<ISignedContentRow> Rows)> Staged { get; } = [];

        public bool Complete { get; set; } = true;

        public HashSet<Guid> Readable { get; } = [];

        public HashSet<Guid> Downloadable { get; } = [];

        public (Guid OperationId, long Revision) Head => Operations[^1];

        /// <summary>C-211: when set, batch verification answers this failure code for the record (e.g. RECORD_UNAVAILABLE, AWAITING_ARCHIVE).</summary>
        public string? BatchFailure { get; set; }
    }

    public Dictionary<Guid, Record> Records { get; } = [];

    /// <summary>The record ids of every batch verification call, and of every per-record (current head) verification call.</summary>
    public List<List<Guid>> BatchCalls { get; } = [];

    public List<Guid> SingleCalls { get; } = [];

    public List<FieldDefinition> Fields { get; } = [];

    public IBusinessStore Store { get; }

    public IAuthorizationAuthorityClient Authority { get; }

    public C12VerifiedSourceFixture(C12ExportWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        World = world;
        Fields.AddRange(world.Source.Fields.Select(f => new FieldDefinition
        {
            FieldDefinitionId = f.FieldDefinitionId, FormDefinitionId = f.FormDefinitionId, FieldKey = f.FieldKey, FieldDisplayName = f.FieldDisplayName, FieldDataType = f.FieldDataType,
            FieldClassification = f.FieldClassification,
        }));
        Store = new ContentStore(this);
        Authority = C12ExportWorld.Create<IAuthorizationAuthorityClient>(AuthorityCall);
    }

    public C12ExportWorld World { get; }

    /// <summary>BL-DOCSEC-01 DS-1: the Authority's document-security stand-in the verified source asks for release decisions.</summary>
    public BlDocSec01DocumentSecurityFake DocumentSecurity { get; } = new();

    public VerifiedExportRecordSource Source(C12ExportWorld world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var stager = new RecordCandidateStager(Store, Authority, world.Clock, new NoWriteFaults());
        var fieldEncryption = C12ExportWorld.Create<IFieldEncryptionService>((method, _) => method.Name == "get_ProviderName" ? "Test" : throw new NotSupportedException(method.Name));
        var reader = new VerifiedRecordReader(Store, Authority, stager, fieldEncryption, world.Incidents);
        return new VerifiedExportRecordSource(reader, stager, Authority, world.Storage, new CopyDecryption(this), world.Incidents, DocumentSecurity);
    }

    /// <summary>
    /// A record of the world's form with a text value and (optionally) one attachment: version 1 accepted first, then (when
    /// <paramref name="replaced"/>) a second operation whose head carries version 2 of the same attachment.
    /// </summary>
    public Record AddRecord(bool attachment = true, bool replaced = false, bool secondAttachment = false)
    {
        var record = new Record { FormRecordId = Guid.CreateVersion7() };
        var text = Guid.CreateVersion7();
        var file = Guid.CreateVersion7();
        var other = Guid.CreateVersion7();
        var operations = replaced ? 2 : 1;
        for (var revision = 1; revision <= operations; revision++)
        {
            var operation = Guid.CreateVersion7();
            record.Operations.Add((operation, revision));
            var header = Signed(new FormRecordRevision
            {
                FormRecordRevisionId = Guid.CreateVersion7(), TenantId = C12ExportWorld.Organization, FormRecordId = record.FormRecordId, FormDefinitionId = C12ExportWorld.Form,
                CreatedFormVersionId = C12ExportWorld.FormVersion, CreatedByUserId = C12ExportWorld.Owner, RecordStatus = "Submitted", RowSignatureSchemaVersion = 3,
            }, operation, revision);
            var rows = new List<ISignedContentRow>
            {
                Signed(new FieldStringValue { FieldStringValueId = Guid.CreateVersion7(), TenantId = C12ExportWorld.Organization, FormRecordId = record.FormRecordId, FieldDefinitionId = C12ExportWorld.TextField, FieldValueItemId = text, StringValue = "inspection notes " + revision, RowSignatureSchemaVersion = 1 }, operation, revision),
            };
            if (attachment)
            {
                rows.Add(Attachment(record.FormRecordId, file, revision, operation, revision));
                if (secondAttachment)
                {
                    rows.Add(Attachment(record.FormRecordId, other, 1, operation, revision));
                }
            }

            record.Staged[operation] = (header, rows);
        }

        Records[record.FormRecordId] = record;
        return record;
    }

    /// <summary>What the Authority resolves for the fixture's records (their heads).</summary>
    public IReadOnlyList<EnterpriseForms.Application.Features.Exports.Ports.AuthorityExportResolvedRecord> Resolved() =>
        Records.Values.Select(r => new EnterpriseForms.Application.Features.Exports.Ports.AuthorityExportResolvedRecord(r.FormRecordId, C12ExportWorld.Form, r.Head.OperationId, r.Head.Revision, null)).ToList();

    private FileAttachmentVersion Attachment(Guid formRecordId, Guid fileAttachmentId, int version, Guid operation, long revision)
    {
        var bytes = RandomNumberGenerator.GetBytes(2500 + version);
        var key = "documents/" + Guid.CreateVersion7().ToString("N");
        World.Storage.Objects[(StorageArea.Documents, key)] = bytes;
        return Signed(new FileAttachmentVersion
        {
            FileAttachmentVersionId = Guid.CreateVersion7(), TenantId = C12ExportWorld.Organization, FormRecordId = formRecordId, FileAttachmentId = fileAttachmentId, FieldDefinitionId = C12ExportWorld.FileField,
            VersionNumber = version, OriginalFileName = "report-" + version + ".pdf", DetectedContentType = "application/pdf", PlaintextSizeBytes = bytes.Length, PlaintextSha256 = SHA256.HashData(bytes),
            CiphertextSizeBytes = bytes.Length, CiphertextSha256 = SHA256.HashData(bytes), StorageProviderName = "Memory", StorageObjectKey = key, EncryptionKeyReference = "ref", WrappedDataKey = new byte[40],
            EncryptionNoncePrefix = new byte[8], EncryptionSegmentSizeBytes = 65536, ScanVerdict = "Clean", ScannerName = "test", ScannedOn = DateTimeOffset.UnixEpoch, UploadedByUserId = C12ExportWorld.Owner,
            UploadedOn = DateTimeOffset.UnixEpoch, RowSignatureSchemaVersion = 1, VersionState = "Committed",
        }, operation, revision);
    }

    private static T Signed<T>(T row, Guid operation, long revision) where T : ISignedContentRow
    {
        row.ContentChangeOperationId = operation;
        row.ContentRevision = revision;
        row.RowRevision = 1;
        row.RowSignature = RandomNumberGenerator.GetBytes(32);
        row.RowSignatureKeyVersion = 1;
        return row;
    }

    private object? AuthorityCall(MethodInfo method, object?[] args)
    {
        switch (method.Name)
        {
            case nameof(IAuthorizationAuthorityClient.GetCommittedContentRevisionAsync):
            {
                var record = Records[(Guid)args[2]!];
                return Task.FromResult(new AcceptedContentRevision(record.FormRecordId, record.Head.Revision, record.Head.OperationId, Convert.ToBase64String(new byte[32]), 7, 1, 1, "Archived", Guid.CreateVersion7()));
            }

            case nameof(IAuthorizationAuthorityClient.VerifyRecordProjectionAsync):
            {
                var request = (VerifyRecordProjectionRequest)args[1]!;
                var record = Records[request.FormRecordId];
                var operation = request.HistoricCommittedOperationId ?? record.Head.OperationId;
                if (request.HistoricCommittedOperationId is null)
                {
                    SingleCalls.Add(request.FormRecordId);
                }

                var revision = record.Operations.Single(o => o.OperationId == operation).Revision;
                var granted = Granted(record, request.ObservedItems);
                var downloadable = record.Complete
                    ? request.ObservedItems.Where(i => i.ItemKind == ManifestItemKind.Attachment).Select(i => new VerifiedProjectionItem(i.ItemKind, i.ItemId)).ToList()
                    : request.ObservedItems.Where(i => i.ItemKind == ManifestItemKind.Attachment && record.Downloadable.Contains(i.ItemId)).Select(i => new VerifiedProjectionItem(i.ItemKind, i.ItemId)).ToList();
                return Task.FromResult(new VerifyRecordProjectionResult(true, null, revision, operation, 7, granted, record.Complete, Guid.CreateVersion7(), ReadableItems: granted, DownloadableItems: downloadable));
            }

            case nameof(IAuthorizationAuthorityClient.VerifyRecordProjectionsAsync):
            {
                var request = (VerifyRecordProjectionsRequest)args[1]!;
                BatchCalls.Add(request.Records.Select(r => r.FormRecordId).ToList());
                var results = request.Records.Select(item =>
                {
                    var record = Records[item.FormRecordId];
                    return record.BatchFailure is { } failure
                        ? new BatchVerificationResult(item.FormRecordId, false, failure, 0, null, false, [])
                        : item.ExpectedCommittedOperationId != record.Head.OperationId
                        ? new BatchVerificationResult(item.FormRecordId, false, "HEAD_CHANGED", record.Head.Revision, record.Head.OperationId, false, [])
                        : new BatchVerificationResult(item.FormRecordId, true, null, record.Head.Revision, record.Head.OperationId, record.Complete, Granted(record, item.ObservedItems));
                }).ToList();
                return Task.FromResult(new VerifyRecordProjectionsResponse(results, 7, Guid.CreateVersion7()));
            }

            case nameof(IAuthorizationAuthorityClient.GetContentHistoryAsync):
            {
                var record = Records[(Guid)args[2]!];
                var entries = record.Operations.Select(o => new ContentHistoryEntry(o.Revision, o.OperationId, DateTimeOffset.UnixEpoch, "User", C12ExportWorld.Owner, null, 3, 1, true, o.OperationId == record.Head.OperationId)).ToList();
                return Task.FromResult(new ContentHistoryPage(C12ExportWorld.Organization, record.FormRecordId, record.Head.Revision, entries, null, 7, Guid.CreateVersion7()));
            }

            default:
                throw new NotSupportedException(method.Name);
        }
    }

    private static List<VerifiedProjectionItem> Granted(Record record, IReadOnlyList<StagedContentItem> observed) =>
        observed.Where(i => record.Complete || i.ItemKind == ManifestItemKind.RecordHeader || record.Readable.Contains(i.ItemId)).Select(i => new VerifiedProjectionItem(i.ItemKind, i.ItemId)).ToList();

    private sealed class ContentStore(C12VerifiedSourceFixture fixture) : IBusinessStore
    {
        public Task<IBusinessScope> BeginScopeAsync(CancellationToken cancellationToken) => Task.FromResult(C12ExportWorld.Create<IBusinessScope>((method, args) => method.Name switch
        {
            nameof(IBusinessScope.FindStagedHeaderAsync) => Task.FromResult(fixture.Records.TryGetValue((Guid)args[0]!, out var r) && r.Staged.TryGetValue((Guid)args[1]!, out var s) ? s.Header : null),
            nameof(IBusinessScope.GetStagedRowsAsync) => Task.FromResult(fixture.Records.TryGetValue((Guid)args[0]!, out var r) && r.Staged.TryGetValue((Guid)args[1]!, out var s) ? s.Rows.ToList() : []),
            nameof(IBusinessScope.FindFormDefinitionAsync) => Task.FromResult<FormDefinition?>(new FormDefinition { FormDefinitionId = C12ExportWorld.Form, TenantId = C12ExportWorld.Organization, FormDefinitionName = "Inspection", CurrentFormVersionId = C12ExportWorld.FormVersion }),
            nameof(IBusinessScope.FindFormVersionAsync) => Task.FromResult<FormVersion?>((Guid)args[0]! == C12ExportWorld.FormVersion ? fixture.World.Source.Version : null),
            nameof(IBusinessScope.GetFieldDefinitionsAsync) => Task.FromResult(fixture.Fields.ToList()),
            nameof(IBusinessScope.GetFieldOptionsAsync) => Task.FromResult(new List<FieldOption>()),
            nameof(IBusinessScope.GetGroupDefinitionsAsync) => Task.FromResult(new List<GroupDefinition>()),
            nameof(IBusinessScope.ProjectAcceptedHeadAsync) => Task.FromResult(false),
            nameof(IBusinessScope.ProjectLifecycleAsync) => Task.FromResult(false),
            nameof(IBusinessScope.CommitAsync) => Task.CompletedTask,
            nameof(IAsyncDisposable.DisposeAsync) => ValueTask.CompletedTask,
            _ => throw new NotSupportedException(method.Name),
        }));
    }

    /// <summary>Verified decryption stand-in: the stored bytes are the plaintext (the export path, not the document cipher, is under test).</summary>
    private sealed class CopyDecryption(C12VerifiedSourceFixture fixture) : IFileEncryptionService
    {
        public Task<EncryptionOutcome> EncryptAsync(Stream plaintext, Stream ciphertextSink, FileEncryptionContext context, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task DecryptAsync(Stream ciphertext, Stream plaintextSink, FileEncryptionEnvelope envelope, FileEncryptionContext context, CancellationToken cancellationToken) => throw new NotSupportedException();

        public async Task DecryptVerifiedAsync(Stream ciphertext, Stream plaintextSink, VerifiedDocumentEnvelope envelope, FileEncryptionContext context, CancellationToken cancellationToken)
        {
            lock (fixture.DecryptedAttachments)
            {
                fixture.DecryptedAttachments.Add(context.FileAttachmentId);
            }

            if (TamperedObjects.Contains(context.FileAttachmentId))
            {
                throw new AuthenticationTagMismatchException("segment does not authenticate");
            }

            await ciphertext.CopyToAsync(plaintextSink, cancellationToken);
        }
    }

    /// <summary>WP-D round-2 minor 7: every attachment whose stored content the source decrypted (one entry per decryption).</summary>
    public List<Guid> DecryptedAttachments { get; } = [];

    /// <summary>Attachments whose stored ciphertext no longer authenticates (verified decryption throws, finding 13).</summary>
    public static HashSet<Guid> TamperedObjects { get; } = [];
}
