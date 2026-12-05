using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Documents.UploadSessions;
using EnterpriseForms.Application.Features.FormRecords.CreateFormRecord;
using EnterpriseForms.Contracts.Features;

namespace EnterpriseForms.Application.Features.Imports.Ports;

/// <summary>
/// Phase C13 WP3 (WP-0 §3.13): the FormRecords public port the import uses for each item's content commit — the existing create and
/// create-child path with an expected form version (<see cref="CreateFormRecordHandler.CreateImportedAsync"/>). Nothing else creates records.
/// </summary>
public interface IImportRecordWriter
{
    Task<FormRecordResponse> CreateAsync(RequestContext context, ImportedRecordCreation creation, CancellationToken cancellationToken);
}

/// <summary>
/// Phase C13 WP3 (WP-0 §3.8, finding M8): the Documents public port for held-bytes intake — the existing upload-session Begin, chunk
/// Accept, Complete, status and Commit, called under the importer's own context, so every BeginAsync check (verified Edit read,
/// RequireContentEditable, EditLayoutGuard, the Authority Edit check, the type allowlist, sizes, MaxFiles), the staging area, the
/// DocumentProcessingJob, scanning, quarantine, encryption under <c>document</c> and the user-context commit are unchanged.
/// </summary>
public interface IImportDocumentWriter
{
    /// <summary>The upload pipeline's fixed chunk size; an upload session reporting another one is not trusted (second AI review B5).</summary>
    public const int ChunkSizeBytes = UploadLimits.ChunkSizeBytes;

    /// <summary>The importer's session opened with this deterministic key, or null (never opens one).</summary>
    Task<UploadSessionResponse?> FindAsync(RequestContext context, string idempotencyKey, CancellationToken cancellationToken);

    /// <summary>
    /// Begin with the server-side content binding (BL-DOCSEC-01 DS-1): every import and migration document's Authority intent is bound to
    /// the digest of its verified manifest; there is no unbound import Begin.
    /// </summary>
    Task<UploadSessionResponse> BeginAsync(RequestContext context, BeginUploadRequest request, string idempotencyKey, ServerDocumentContentBinding binding, CancellationToken cancellationToken);

    Task AcceptChunkAsync(RequestContext context, Guid uploadSessionId, int chunkIndex, Stream content, long length, CancellationToken cancellationToken);

    Task<UploadSessionResponse> CompleteAsync(RequestContext context, Guid uploadSessionId, CancellationToken cancellationToken);

    Task<UploadSessionResponse> GetAsync(RequestContext context, Guid uploadSessionId, CancellationToken cancellationToken);

    Task<UploadSessionResponse> CommitAsync(RequestContext context, Guid uploadSessionId, string idempotencyKey, CancellationToken cancellationToken);
}

public sealed class ImportRecordWriter(CreateFormRecordHandler handler) : IImportRecordWriter
{
    public Task<FormRecordResponse> CreateAsync(RequestContext context, ImportedRecordCreation creation, CancellationToken cancellationToken) =>
        handler.CreateImportedAsync(context, creation, cancellationToken);
}

public sealed class ImportDocumentWriter(UploadSessionHandlers handlers) : IImportDocumentWriter
{
    public Task<UploadSessionResponse?> FindAsync(RequestContext context, string idempotencyKey, CancellationToken cancellationToken) =>
        handlers.FindByIdempotencyKeyAsync(context, idempotencyKey, cancellationToken);

    public Task<UploadSessionResponse> BeginAsync(RequestContext context, BeginUploadRequest request, string idempotencyKey, ServerDocumentContentBinding binding, CancellationToken cancellationToken) =>
        handlers.BeginWithServerBindingAsync(context, request, idempotencyKey, binding, cancellationToken);

    public async Task AcceptChunkAsync(RequestContext context, Guid uploadSessionId, int chunkIndex, Stream content, long length, CancellationToken cancellationToken) =>
        _ = await handlers.AcceptChunkAsync(context, uploadSessionId, chunkIndex, content, length, cancellationToken).ConfigureAwait(false);

    public Task<UploadSessionResponse> CompleteAsync(RequestContext context, Guid uploadSessionId, CancellationToken cancellationToken) =>
        handlers.CompleteAsync(context, uploadSessionId, cancellationToken);

    public Task<UploadSessionResponse> GetAsync(RequestContext context, Guid uploadSessionId, CancellationToken cancellationToken) =>
        handlers.GetAsync(context, uploadSessionId, cancellationToken);

    public Task<UploadSessionResponse> CommitAsync(RequestContext context, Guid uploadSessionId, string idempotencyKey, CancellationToken cancellationToken) =>
        handlers.CommitAsync(context, uploadSessionId, idempotencyKey, cancellationToken);
}
