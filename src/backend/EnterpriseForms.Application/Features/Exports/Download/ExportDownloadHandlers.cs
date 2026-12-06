using System.Globalization;
using System.Security.Cryptography;
using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Documents.Documents;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports.ArtifactFormat;
using EnterpriseForms.Application.Features.Exports.Generation;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Application.Features.Notifications;
using EnterpriseForms.Application.Features.SecurityOperations.Incidents;
using EnterpriseForms.Contracts.Features;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Exports;
using EnterpriseForms.Domain.Features.Notifications;
using EnterpriseForms.Domain.Features.SecurityOperations;
using EnterpriseForms.Integrity.Exports;
using EnterpriseForms.Integrity.Search;

namespace EnterpriseForms.Application.Features.Exports.Download;

/// <summary>
/// Phase C12 WP3 (WP-0 §3.8.1, §3.9, §4; PB13-16/17): authorized export download.
/// <list type="number">
/// <item><c>download-authorizations</c> (step-up): a single-use Authority authorization (5 minutes, bound to this session).</item>
/// <item>Admission: consume it at the Authority, session valid, Authority Check (Download), then an <b>authentication pass</b> over every
/// committed part before the first byte — ciphertext digests against the Authority's part list and parts digest, AEAD of every segment, frame
/// trailers, entry hashes against the authenticated manifest, the manifest digest against the Authority-held one, the record set against the
/// Authority digest, the ES256 statement against the pinned keys and against the request, and (CSV) the rendered content digest. Then a full
/// re-verification of the manifest's records and document versions at their exported operations.</item>
/// <item>Streaming through <see cref="RecheckedDownloadStream"/>: every interval the session, the Authority Check, the job state and expiry,
/// <c>scopeExpiresOn</c> (abort even without a revision change) and the authorization revision (a newer one → full re-verification).</item>
/// </list>
/// Tamper at either pass: abort, job Invalidated, security incident. Bytes already transmitted cannot be recalled (G10).
/// </summary>
public sealed class ExportDownloadHandlers(
    IBusinessStore store,
    IExportAuthorizationAuthority authority,
    IExportRecordSource source,
    IExportArtifactCipher cipher,
    IFileStorageProvider storage,
    IBrowserSessionStateAuthority sessions,
    ISecurityIncidentRecorder incidents,
    TimeProvider clock,
    ExportOptions options,
    DocumentStreamOptions streamOptions)
{
    private readonly ExportArtifactReader reader = new(cipher, storage);

    public sealed record ExportDownloadContent(string FileName, string ContentType, long Length, Func<Stream, CancellationToken, Task> WriteTo);

    public async Task<ExportDownloadAuthorizationResponse> AuthorizeAsync(RequestContext context, Guid exportJobId, CreateExportDownloadAuthorizationRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(request);
        var session = ExportJobLifecycle.RequireSession(context);
        var job = await RequireReadyAsync(context, exportJobId, cancellationToken).ConfigureAwait(false);
        try
        {
            var issued = await authority.IssueDownloadAuthorizationAsync(context.ToDelegatedUser(), job.AuthorityExportAuthorizationId!.Value,
                new AuthorityIssueExportDownloadRequest(context.OrganizationId, session, ExportJobLifecycle.StepUp(request.UseDevelopmentStepUp)), cancellationToken).ConfigureAwait(false);
            return new ExportDownloadAuthorizationResponse(issued.ExportDownloadAuthorizationId, issued.ExpiresOn);
        }
        catch (AuthorityClientException ex)
        {
            throw ExportErrorCodes.Map(ex);
        }
    }

    public async Task<ExportDownloadContent> DownloadAsync(RequestContext context, Guid exportJobId, Guid downloadAuthorizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var session = ExportJobLifecycle.RequireSession(context);
        var admittedAt = clock.GetTimestamp();
        var job = await LoadAsync(context, exportJobId, cancellationToken).ConfigureAwait(false);
        AuthorityExportDownloadAdmission admission;
        AuthorityExportCheckResult check;
        try
        {
            admission = await authority.ConsumeDownloadAuthorizationAsync(context.ToDelegatedUser(), job.AuthorityExportAuthorizationId!.Value, downloadAuthorizationId,
                new AuthorityConsumeExportDownloadRequest(context.OrganizationId, session), cancellationToken).ConfigureAwait(false);
            await DocumentStreamRechecks.RequireValidSessionAsync(sessions, context, cancellationToken).ConfigureAwait(false);
            check = await authority.CheckAsync(context.ToDelegatedUser(), job.AuthorityExportAuthorizationId.Value,
                new AuthorityExportCheckRequest(context.OrganizationId, session, AuthorityExportCheckPurposes.Download, downloadAuthorizationId), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            await AuditFailureAsync(context, exportJobId, ex.ErrorCode, cancellationToken).ConfigureAwait(false);
            throw ExportErrorCodes.Map(ex);
        }
        catch (DocumentStreamInterruptedException ex)
        {
            await AuditFailureAsync(context, exportJobId, ex.ReasonCode, cancellationToken).ConfigureAwait(false);
            throw new BusinessException(AuthorityExportErrorCodes.SessionInvalid, 401, "the session is no longer valid");
        }

        var now = clock.GetUtcNow();
        if (job.ExportJobState != ExportJobStates.Ready)
        {
            await AuditFailureAsync(context, exportJobId, "JOB_NOT_READY", cancellationToken).ConfigureAwait(false);
            throw job.ExportJobState == ExportJobStates.Expired ? new BusinessException(ExportErrorCodes.Expired, 410, "the export has expired")
                : job.ExportJobState is ExportJobStates.Invalidated or ExportJobStates.Cancelled ? new BusinessException(ExportErrorCodes.Invalidated, 409, "the export is no longer available")
                : new BusinessException(ExportErrorCodes.NotReady, 409, "the export is not ready");
        }

        if (now >= job.ExpiresOn || (check.ScopeExpiresOn is { } scopeExpiry && now >= scopeExpiry))
        {
            await AuditFailureAsync(context, exportJobId, ExportErrorCodes.Expired, cancellationToken).ConfigureAwait(false);
            throw new BusinessException(ExportErrorCodes.Expired, 410, "the export has expired");
        }

        Verified verified;
        try
        {
            if (admission.ExportJobId != job.ExportJobId || check.ExportJobId != job.ExportJobId || admission.Publication is null)
            {
                throw new ExportArtifactFormatException("DOWNLOAD_BINDING_MISMATCH");
            }

            verified = await AuthenticateAsync(context, job, admission.Publication, check, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ExportArtifactFormatException or ExportPartAuthenticationException or ExportSealVerificationException)
        {
            if (Reason(ex) == MissingPartReason && await EndedByLifecycleAsync(context, job.ExportJobId, cancellationToken).ConfigureAwait(false))
            {
                // DOC-MO1 review finding 1: the sweeper expired or purged the job after admission; not tamper evidence (no incident).
                await AuditFailureAsync(context, exportJobId, "ARTIFACT_PURGED", cancellationToken).ConfigureAwait(false);
                throw new BusinessException(ExportErrorCodes.Expired, 410, "the export has expired");
            }

            await TamperAsync(context, job, Reason(ex), cancellationToken).ConfigureAwait(false);
            throw new BusinessException(ExportErrorCodes.Invalidated, 409, "the export failed verification and is no longer available");
        }
        catch (IOException)
        {
            await AuditFailureAsync(context, exportJobId, "STORAGE_UNAVAILABLE", cancellationToken).ConfigureAwait(false);
            throw new BusinessException("STORAGE_UNAVAILABLE", 503, "the export artifact cannot be read right now; try again");
        }

        // Full re-verification of the manifest's records and document versions at their exported operations (DR-2, §3.9 step 3.6).
        var expectations = Expectations(verified.Manifest);
        IReadOnlyDictionary<Guid, string> failures;
        try
        {
            failures = await source.VerifyAsync(Reader(context, job), expectations, cancellationToken).ConfigureAwait(false);
        }
        catch (ExportRecordException ex) when (ex.Failure == ExportRecordFailures.Transient)
        {
            // C12 review finding 13: the download authorization is already consumed; a transient outage is a classified, retryable answer
            // (the user requests a new download authorization), never an unclassified 500.
            await AuditFailureAsync(context, exportJobId, "AUTHORITY_UNAVAILABLE", cancellationToken).ConfigureAwait(false);
            throw new BusinessException("AUTHORITY_UNAVAILABLE", 503, "the export could not be verified right now; request a new download and try again");
        }
        catch (ExportRecordException ex)
        {
            // An integrity failure raised by the verification itself (unreadable staged rows): the export is invalidated (incident recorded).
            await InvalidateAsync(context, job, ExportInvalidationReasons.ContentChanged, cancellationToken).ConfigureAwait(false);
            await AuditFailureAsync(context, exportJobId, ex.DetailCode, cancellationToken).ConfigureAwait(false);
            throw new BusinessException(ExportErrorCodes.Invalidated, 409, "a record of the export changed or is no longer available to you; the export was invalidated");
        }

        if (failures.Count > 0)
        {
            await InvalidateAsync(context, job, failures.Values.Contains(ExportRecordFailures.Integrity) ? ExportInvalidationReasons.ContentChanged : failures.Values.First(), cancellationToken).ConfigureAwait(false);
            await AuditFailureAsync(context, exportJobId, "REVERIFICATION_FAILED", cancellationToken).ConfigureAwait(false);
            throw new BusinessException(ExportErrorCodes.Invalidated, 409, "a record of the export changed or is no longer available to you; the export was invalidated");
        }

        // BL-DOCSEC-01 DS-1 (§5.5, §10.3): every exported document is re-evaluated by the Authority with the level and registration
        // revision recorded in the signed manifest; a change refuses the download (EXPORT_DOCUMENT_SECURITY_CHANGED) and invalidates the export.
        string? documentRefusal;
        try
        {
            documentRefusal = await DocumentSecurityRefusalAsync(Reader(context, job), job, verified.Manifest, cancellationToken).ConfigureAwait(false);
        }
        catch (ExportRecordException ex) when (ex.Failure == ExportRecordFailures.Transient)
        {
            await AuditFailureAsync(context, exportJobId, "AUTHORITY_UNAVAILABLE", cancellationToken).ConfigureAwait(false);
            throw new BusinessException("AUTHORITY_UNAVAILABLE", 503, "the export could not be verified right now; request a new download and try again");
        }
        catch (ExportRecordException ex)
        {
            await InvalidateAsync(context, job, ExportInvalidationReasons.AuthorizationChanged, cancellationToken).ConfigureAwait(false);
            await AuditFailureAsync(context, exportJobId, ex.DetailCode, cancellationToken).ConfigureAwait(false);
            throw new BusinessException(ExportErrorCodes.Invalidated, 409, "a record of the export changed or is no longer available to you; the export was invalidated");
        }

        if (documentRefusal is not null)
        {
            await InvalidateAsync(context, job, ExportInvalidationReasons.AuthorizationChanged, cancellationToken).ConfigureAwait(false);
            await AuditFailureAsync(context, exportJobId, documentRefusal, cancellationToken).ConfigureAwait(false);
            throw DocumentContentRelease.Refused(documentRefusal); // the export was invalidated above; nothing is delivered
        }

        await AuditRecorder.RecordAsync(store, context, clock, AuditCategories.Record, AuditActions.ExportDownloadStarted, "authorized export download admitted", null, "Success",
            new { exportJobId, downloadAuthorizationId, manifestSha256 = admission.Publication.ManifestSha256Hex }, cancellationToken).ConfigureAwait(false);

        var state = new RecheckState(admission.AuthorizationRevision, check.ScopeExpiresOn, expectations, verified.Manifest);
        var publishedOn = admission.Publication.PublishedOn;
        var stamp = (job.ReadyOn ?? publishedOn).UtcDateTime.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + "-" + admission.Publication.ManifestSha256Hex[..8];
        var csv = job.ExportFormatName == ExportFormats.Csv;
        var fileName = csv ? "export-" + stamp + ".lossy.csv" : "export-" + stamp + ".zip";
        var signature = ExportSignatureDocuments.Build(admission.Publication);
        var signatureBytes = ExportJson.Serialize(signature);
        long length;
        List<StoredZipEntry>? zipEntries = null;
        if (csv)
        {
            length = verified.CsvLength;
        }
        else
        {
            zipEntries = verified.Entries.Select(e => new StoredZipEntry(e.Name, e.ByteLength, e.Crc32)).ToList();
            var signatureCrc = Crc32Accumulator.Create();
            signatureCrc.Append(signatureBytes);
            zipEntries.Add(new StoredZipEntry(ExportEntryNames.ManifestSignature, signatureBytes.Length, signatureCrc.Value));
            length = StoredZipWriter.ComputeLength(zipEntries);
        }

        return new ExportDownloadContent(fileName, csv ? "text/csv; charset=utf-8" : "application/zip", length, async (output, ct) =>
        {
            var rechecked = new RecheckedDownloadStream(output, recheckCt => RecheckAsync(context, job, downloadAuthorizationId, session, state, recheckCt), streamOptions.RecheckInterval, clock, admittedAt);
            try
            {
                if (csv)
                {
                    await StreamCsvAsync(job, verified, rechecked, ct).ConfigureAwait(false);
                }
                else
                {
                    await StreamArchiveAsync(job, verified, zipEntries!, signatureBytes, publishedOn, rechecked, ct).ConfigureAwait(false);
                }

                await rechecked.FlushAsync(ct).ConfigureAwait(false);
            }
            catch (DocumentStreamInterruptedException interrupted)
            {
                await AuditFailureAsync(context, exportJobId, interrupted.ReasonCode, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            catch (Exception ex) when (ex is ExportArtifactFormatException or ExportPartAuthenticationException)
            {
                if (Reason(ex) == MissingPartReason && await EndedByLifecycleAsync(context, job.ExportJobId, CancellationToken.None).ConfigureAwait(false))
                {
                    // DOC-MO1 review finding 1: an expiry purge during the stream ends it without a tamper incident.
                    await AuditFailureAsync(context, exportJobId, "ARTIFACT_PURGED", CancellationToken.None).ConfigureAwait(false);
                    throw new DocumentStreamInterruptedException("ARTIFACT_EXPIRED", ex);
                }

                // Storage changed between the two passes (per-segment AEAD or entry digests): abort, invalidate, investigate (DR-19).
                await TamperAsync(context, job, Reason(ex), CancellationToken.None).ConfigureAwait(false);
                throw new DocumentStreamInterruptedException("ARTIFACT_TAMPERED", ex);
            }

            await AuditRecorder.RecordAsync(store, context, clock, AuditCategories.Record, AuditActions.ExportDownloaded, "export download stream completed by the server", null, "Success",
                new { exportJobId, downloadAuthorizationId }, CancellationToken.None).ConfigureAwait(false);
        });
    }

    /// <summary>
    /// The Authority-held statement and signature as <c>manifest.signature.json</c> (CSV: shown on PG-026 and downloaded beside the file).
    /// Without a download authorization the Authority's published-read check applies (C12 review finding 10): the requester, any live
    /// session, until the artifact expiry — not the generation binding or deadline.
    /// </summary>
    public async Task<ExportManifestSignatureDocument> ManifestSignatureAsync(RequestContext context, Guid exportJobId, Guid? downloadAuthorizationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var session = ExportJobLifecycle.RequireSession(context);
        var job = await RequireReadyAsync(context, exportJobId, cancellationToken).ConfigureAwait(false);
        AuthorityExportCheckResult check;
        try
        {
            check = await authority.CheckAsync(context.ToDelegatedUser(), job.AuthorityExportAuthorizationId!.Value,
                downloadAuthorizationId is { } id
                    ? new AuthorityExportCheckRequest(context.OrganizationId, session, AuthorityExportCheckPurposes.Download, id)
                    : new AuthorityExportCheckRequest(context.OrganizationId, session, AuthorityExportCheckPurposes.PublishedRead), cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException ex)
        {
            throw ExportErrorCodes.Map(ex);
        }

        return check.Publication is { } publication && check.ExportJobId == job.ExportJobId
            ? ExportSignatureDocuments.Build(publication)
            : throw new BusinessException(ExportErrorCodes.NotReady, 409, "the export is not published");
    }

    public async Task<ExportSigningKeysResponse> ListSealKeysAsync(CancellationToken cancellationToken)
    {
        try
        {
            var keys = await authority.GetSigningKeysAsync(cancellationToken).ConfigureAwait(false);
            return new ExportSigningKeysResponse(keys.Algorithm, keys.Domain, keys.SigningAvailable,
                keys.Keys.Select(k => new ExportSigningKeyResponse(k.KeyName, k.KeyVersion, k.SubjectPublicKeyInfoBase64, k.Sha256FingerprintHex, k.NotBefore, k.NotAfter, k.CurrentSigningKey)).ToList());
        }
        catch (AuthorityClientException ex)
        {
            throw ExportErrorCodes.Map(ex);
        }
    }

    // ---- Authentication pass ----

    private sealed record Verified(ExportManifestV1 Manifest, List<ExportEntryInventory> Entries, List<ExportJobPart> Parts, long CsvLength, IReadOnlyList<ExportManifestFieldV1> Fields);

    private async Task<Verified> AuthenticateAsync(RequestContext context, ExportJob job, AuthorityExportPublication publication, AuthorityExportCheckResult check, CancellationToken cancellationToken)
    {
        List<ExportJobPart> all;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            all = await scope.GetExportJobPartsAsync(job.ExportJobId, cancellationToken).ConfigureAwait(false);
        }

        // The parts are exactly the Authority's committed list: sequence, attempt and ciphertext digest (a substituted or uncommitted
        // attempt, an extra or a missing part is refused before any decryption).
        var parts = all.Where(p => p.PartCommittedOn is not null && p.PartPurgedOn is null).OrderBy(p => p.PartSequenceNumber).ToList();
        var bound = publication.Parts.OrderBy(p => p.PartSequence).ToList();
        if (parts.Count != bound.Count || parts.Zip(bound).Any(x => x.First.PartSequenceNumber != x.Second.PartSequence || x.First.PartAttemptId != x.Second.PartAttemptId || x.First.CiphertextSha256Hex != x.Second.CiphertextSha256Hex))
        {
            throw new ExportArtifactFormatException("PART_LIST_MISMATCH");
        }

        var partList = ExportArtifactReader.PartList(parts);
        if (ExportManifestSealV1.PartsDigest(partList) != publication.ArtifactPartsDigestHex)
        {
            throw new ExportArtifactFormatException("PARTS_DIGEST_MISMATCH");
        }

        // Signature: pinned keys, window, domain, then every statement claim against the request and the Authority-held publication.
        var statement = await ExportSealVerification.VerifyAsync(authority, options, publication, cancellationToken).ConfigureAwait(false);
        if (statement.OrganizationId != context.OrganizationId || statement.ExportJobId != job.ExportJobId || statement.ExportAuthorizationId != job.AuthorityExportAuthorizationId
            || statement.RequestedByUserId != context.LocalUserId || statement.ManifestSha256 != publication.ManifestSha256Hex || statement.ArtifactPartsDigest != publication.ArtifactPartsDigestHex
            || statement.RecordSetDigest != publication.RecordSetDigestHex || statement.RecordSetDigest != check.RecordSetDigestHex || statement.RecordSetDigest != job.RecordSetDigestHex
            || statement.Format != job.ExportFormatName || statement.Intent != job.ExportIntentName || statement.ContentSha256 != publication.ContentSha256Hex)
        {
            throw new ExportSealVerificationException("STATEMENT_CLAIM_MISMATCH");
        }

        byte[]? manifestBytes = null;
        MemoryStream? capture = null;
        var entries = await reader.ReadAsync(job.TenantId, job.ExportJobId, parts,
            (name, kind, _) =>
            {
                capture = kind == ExportPartKinds.Manifest && name == ExportEntryNames.Manifest ? new MemoryStream() : null;
                return Task.CompletedTask;
            },
            async (data, ct) =>
            {
                if (capture is not null)
                {
                    if (capture.Length + data.Length > ExportManifestJsonV1.MaximumManifestBytes)
                    {
                        throw new ExportArtifactFormatException("MANIFEST_TOO_LARGE");
                    }

                    await capture.WriteAsync(data, ct).ConfigureAwait(false);
                }
            },
            (entry, _) =>
            {
                if (capture is not null)
                {
                    manifestBytes = manifestBytes is null ? capture.ToArray() : throw new ExportArtifactFormatException("MANIFEST_DUPLICATED");
                    capture.Dispose();
                    capture = null;
                }

                return Task.CompletedTask;
            }, cancellationToken).ConfigureAwait(false);

        if (manifestBytes is null || Convert.ToHexStringLower(SHA256.HashData(manifestBytes)) != publication.ManifestSha256Hex)
        {
            throw new ExportArtifactFormatException("MANIFEST_DIGEST_MISMATCH");
        }

        ExportManifestV1 manifest;
        try
        {
            manifest = ExportManifestJsonV1.Parse(manifestBytes);
        }
        catch (EnterpriseForms.Integrity.IntegrityFormatException)
        {
            throw new ExportArtifactFormatException("MANIFEST_UNREADABLE");
        }

        if (manifest.ExportJobId != job.ExportJobId || manifest.OrganizationId != job.TenantId || manifest.ExportAuthorizationId != job.AuthorityExportAuthorizationId
            || manifest.RequestedByUserId != context.LocalUserId || manifest.Format != job.ExportFormatName || manifest.RecordSetDigest != publication.RecordSetDigestHex
            || ExportManifestSealV1.RecordSetDigest(manifest.Records.Select(r => new ExportRecordLineV1(r.FormRecordId, r.FormDefinitionId, r.CommittedOperationId))) != manifest.RecordSetDigest)
        {
            throw new ExportArtifactFormatException("MANIFEST_CLAIM_MISMATCH");
        }

        if (!ExportJobLifecycle.WithheldHintMatches(job, manifest.WithheldDocuments) || publication.WithheldDocumentCount != (manifest.WithheldDocuments?.Count ?? 0))
        {
            // BL-DOCSEC-01 DS-2a review m1: the job card's withheld hint (and the Authority's published count) equal the signed manifest's list,
            // so an edited business row can neither hide a withheld document nor make a partial export look complete.
            throw new ExportArtifactFormatException("MANIFEST_WITHHELD_HINT_MISMATCH");
        }

        // Every delivered entry hash equals the manifest; nothing undeclared is delivered (step indexes and the manifest itself excepted).
        var delivered = entries.Where(e => !e.Name.StartsWith(ExportEntryNames.IndexPrefix, StringComparison.Ordinal) && e.PartKind != ExportPartKinds.Manifest).ToList();
        long csvLength = 0;
        if (job.ExportFormatName == ExportFormats.Csv)
        {
            var renderer = new ExportCsvRenderer(manifest.Fields, manifest.ValueConventions.DateTimeTimeZone);
            var (sha, length) = await RenderCsvAsync(job, parts, renderer, manifest, null, cancellationToken).ConfigureAwait(false);
            if (manifest.Entries.Count != 1 || manifest.Entries[0].EntryName != ExportEntryNames.CsvEntry || manifest.Entries[0].Sha256 != sha || manifest.Entries[0].ByteLength != length
                || sha != publication.ContentSha256Hex || manifest.CsvContentSha256 != sha)
            {
                throw new ExportArtifactFormatException("CSV_DIGEST_MISMATCH");
            }

            csvLength = length;
        }
        else
        {
            var declared = manifest.Entries.ToDictionary(e => e.EntryName, StringComparer.Ordinal);
            if (declared.Count != delivered.Count || delivered.Any(e => !declared.TryGetValue(e.Name, out var d) || d.Sha256 != e.Sha256Hex || d.ByteLength != e.ByteLength))
            {
                throw new ExportArtifactFormatException("ENTRY_DIGEST_MISMATCH");
            }

            delivered.Add(entries.Single(e => e.PartKind == ExportPartKinds.Manifest));
        }

        return new Verified(manifest, delivered, parts, csvLength, manifest.Fields);
    }

    private async Task<(string Sha256, long Length)> RenderCsvAsync(ExportJob job, IReadOnlyList<ExportJobPart> parts, ExportCsvRenderer renderer, ExportManifestV1 manifest, Stream? output, CancellationToken cancellationToken)
    {
        var rows = await reader.ReadEntriesAsync(job.TenantId, job.ExportJobId, parts, p => p.PartContentKindName == ExportPartKinds.Entries, n => n.StartsWith("records/", StringComparison.Ordinal), options.MaximumArtifactBytes, cancellationToken).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var header = renderer.Header();
        hash.AppendData(header);
        long length = header.Length;
        if (output is not null)
        {
            await output.WriteAsync(header, cancellationToken).ConfigureAwait(false);
        }

        foreach (var record in manifest.Records)
        {
            var entry = ExportJson.Parse<ExportRecordEntryV1>(rows.GetValueOrDefault(ExportEntryNames.Record(record.FormRecordId)) ?? throw new ExportArtifactFormatException("RECORD_ENTRY_MISSING"));
            if (entry.FormRecordId != record.FormRecordId || entry.CommittedOperationId != record.CommittedOperationId)
            {
                throw new ExportArtifactFormatException("RECORD_ENTRY_MISMATCH");
            }

            var row = renderer.Row(entry);
            hash.AppendData(row);
            length += row.Length;
            if (output is not null)
            {
                await output.WriteAsync(row, cancellationToken).ConfigureAwait(false);
            }
        }

        return (Convert.ToHexStringLower(hash.GetHashAndReset()), length);
    }

    private async Task StreamCsvAsync(ExportJob job, Verified verified, Stream output, CancellationToken cancellationToken)
    {
        // The second pass renders again from freshly authenticated parts into a hashing tee; a different digest at the end means the
        // stored artifact changed between passes (the response is aborted, so the client sees the truncation).
        var tee = new DigestingStream(output);
        var (sha, _) = await RenderCsvAsync(job, verified.Parts, new ExportCsvRenderer(verified.Fields, verified.Manifest.ValueConventions.DateTimeTimeZone), verified.Manifest, tee, cancellationToken).ConfigureAwait(false);
        if (sha != verified.Manifest.CsvContentSha256 || tee.Digest() != sha)
        {
            throw new ExportArtifactFormatException("CSV_CHANGED_BETWEEN_PASSES");
        }
    }

    private async Task StreamArchiveAsync(ExportJob job, Verified verified, List<StoredZipEntry> zipEntries, byte[] signatureBytes, DateTimeOffset publishedOn, Stream output, CancellationToken cancellationToken)
    {
        var zip = new StoredZipWriter(output, publishedOn);
        var expected = zipEntries.ToDictionary(e => e.Name, StringComparer.Ordinal);
        var delivering = false;
        await reader.ReadAsync(job.TenantId, job.ExportJobId, verified.Parts,
            async (name, kind, ct) =>
            {
                delivering = !name.StartsWith(ExportEntryNames.IndexPrefix, StringComparison.Ordinal);
                if (delivering)
                {
                    await zip.BeginEntryAsync(expected.TryGetValue(name, out var entry) ? entry : throw new ExportArtifactFormatException("ENTRY_UNDECLARED"), ct).ConfigureAwait(false);
                }
            },
            async (data, ct) =>
            {
                if (delivering)
                {
                    await zip.WriteAsync(data, ct).ConfigureAwait(false);
                }
            },
            (entry, _) =>
            {
                if (delivering)
                {
                    if (verified.Entries.All(e => e.Name != entry.Name || e.Sha256Hex != entry.Sha256Hex))
                    {
                        throw new ExportArtifactFormatException("ENTRY_CHANGED_BETWEEN_PASSES");
                    }

                    zip.EndEntry();
                }

                return Task.CompletedTask;
            }, cancellationToken).ConfigureAwait(false);

        // manifest.signature.json: assembled now from the Authority-held statement and signature, outside the parts digest it describes.
        await zip.BeginEntryAsync(expected[ExportEntryNames.ManifestSignature], cancellationToken).ConfigureAwait(false);
        await zip.WriteAsync(signatureBytes, cancellationToken).ConfigureAwait(false);
        zip.EndEntry();
        await zip.FinishAsync(cancellationToken).ConfigureAwait(false);
    }

    // ---- Re-checks ----

    private sealed class RecheckState(long authorizationRevision, DateTimeOffset? scopeExpiresOn, IReadOnlyList<ExportRecordExpectation> expectations, ExportManifestV1 manifest)
    {
        /// <summary>The authenticated manifest (BL-DOCSEC-01 DS-1: its documents' recorded levels and registration revisions).</summary>
        public ExportManifestV1 Manifest { get; } = manifest;

        public long AuthorizationRevision { get; set; } = authorizationRevision;

        /// <summary>The earliest scope expiry seen (C12 review finding 8: every Authority Check may report an earlier one; it never moves later).</summary>
        public DateTimeOffset? ScopeExpiresOn { get; set; } = scopeExpiresOn;

        public IReadOnlyList<ExportRecordExpectation> Expectations { get; } = expectations;
    }

    /// <summary>
    /// One re-check (DR-8, DR-9): the session; the Authority Check (not revoked or cancelled, before <c>scopeExpiresOn</c> and the artifact
    /// expiry, <c>export_records</c>); the job still Ready and not expired; <c>scopeExpiresOn</c> itself (abort even without a revision change);
    /// and when the authorization revision moved, a full re-verification of the exported records before more bytes are released.
    /// </summary>
    private async Task RecheckAsync(RequestContext context, ExportJob admitted, Guid downloadAuthorizationId, string session, RecheckState state, CancellationToken cancellationToken)
    {
        try
        {
            var now = clock.GetUtcNow();
            if (state.ScopeExpiresOn is { } scopeExpiry && now >= scopeExpiry)
            {
                throw new DocumentStreamInterruptedException("SCOPE_EXPIRED");
            }

            await DocumentStreamRechecks.RequireValidSessionAsync(sessions, context, cancellationToken).ConfigureAwait(false);
            var check = await authority.CheckAsync(context.ToDelegatedUser(), admitted.AuthorityExportAuthorizationId!.Value,
                new AuthorityExportCheckRequest(context.OrganizationId, session, AuthorityExportCheckPurposes.Download, downloadAuthorizationId), cancellationToken).ConfigureAwait(false);
            if (check.ExportJobId != admitted.ExportJobId || check.RecordSetDigestHex != admitted.RecordSetDigestHex)
            {
                throw new DocumentStreamInterruptedException("AUTHORIZATION_CHANGED");
            }

            if (check.ScopeExpiresOn is { } reported && (state.ScopeExpiresOn is null || reported < state.ScopeExpiresOn))
            {
                state.ScopeExpiresOn = reported;
            }

            if (state.ScopeExpiresOn is { } shortened && now >= shortened)
            {
                throw new DocumentStreamInterruptedException("SCOPE_EXPIRED");
            }

            ExportJob? job;
            await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
            {
                job = await scope.FindExportJobAsync(context.OrganizationId, context.LocalUserId, admitted.ExportJobId, cancellationToken).ConfigureAwait(false);
            }

            if (job is null || job.ExportJobState != ExportJobStates.Ready || now >= job.ExpiresOn)
            {
                throw new DocumentStreamInterruptedException("JOB_NOT_READY");
            }

            if (check.AuthorizationRevision < state.AuthorizationRevision)
            {
                throw new DocumentStreamInterruptedException("AUTHORIZATION_REVISION_REGRESSED");
            }

            if (check.AuthorizationRevision > state.AuthorizationRevision)
            {
                var failures = await source.VerifyAsync(Reader(context, admitted), state.Expectations, cancellationToken).ConfigureAwait(false);
                if (failures.Count > 0)
                {
                    await InvalidateAsync(context, admitted, failures.Values.First() == ExportRecordFailures.Integrity ? ExportInvalidationReasons.ContentChanged : failures.Values.First(), CancellationToken.None).ConfigureAwait(false);
                    throw new DocumentStreamInterruptedException("REVERIFICATION_FAILED");
                }

                // BL-DOCSEC-01 DS-1: the documents' release decisions are repeated whenever the authorization revision moved.
                if (await DocumentSecurityRefusalAsync(Reader(context, admitted), admitted, state.Manifest, cancellationToken).ConfigureAwait(false) is { } refusal)
                {
                    await InvalidateAsync(context, admitted, ExportInvalidationReasons.AuthorizationChanged, CancellationToken.None).ConfigureAwait(false);
                    throw new DocumentStreamInterruptedException(refusal);
                }

                state.AuthorizationRevision = check.AuthorizationRevision;
            }
        }
        catch (Exception ex) when (DocumentStreamRechecks.Classify(ex, cancellationToken) is { } interrupted && !ReferenceEquals(interrupted, ex))
        {
            throw interrupted;
        }
    }

    /// <summary>
    /// BL-DOCSEC-01 DS-1 (§5.5): the Authority's <c>ExportDownload</c> decision for every document of the manifest, naming the level and
    /// registration revision recorded at generation. A manifest written before the feature records none; its documents were exported as
    /// pre-feature (Secured, registration revision 0) documents, which is what the Authority reports for them while they stay unchanged.
    /// Returns the first refusal code, or null when every document is still released. A failure to decide throws (fail closed).
    /// </summary>
    private async Task<string?> DocumentSecurityRefusalAsync(RequestContext context, ExportJob job, ExportManifestV1 manifest, CancellationToken cancellationToken)
    {
        foreach (var document in manifest.Documents)
        {
            var retained = manifest.Documents.Any(d => d.FileAttachmentId == document.FileAttachmentId && d.VersionNumber > document.VersionNumber);
            var decision = await source.AuthorizeDocumentReleaseAsync(context, new ExportDocumentReleaseRequest(document.FormRecordId, document.FileAttachmentId, document.VersionNumber, retained,
                DocumentContentReleasePurposes.ExportDownload, job.AuthorityExportAuthorizationId!.Value,
                document.DocumentSecurityLevel ?? DocumentSecurityLevels.Secured, document.RegistrationRevision ?? 0), cancellationToken).ConfigureAwait(false);
            if (!decision.Released)
            {
                return decision.RefusalReasonCode ?? DocumentSecurityErrorCodes.DecisionUnavailable;
            }
        }

        return null;
    }

    internal static IReadOnlyList<ExportRecordExpectation> Expectations(ExportManifestV1 manifest) =>
        manifest.Records.Select(r => ExportRecordExpectations.For(r.FormRecordId, r.CommittedOperationId, r.MerkleRoot is not null, r.Items.Select(i => (i.ItemKind, i.ItemId)).ToList(),
            r.Documents.Select(d => (d.FileAttachmentId, d.VersionNumber)))).ToList();

    // ---- Outcomes ----

    private async Task TamperAsync(RequestContext context, ExportJob job, string reason, CancellationToken cancellationToken)
    {
        await incidents.RecordAsync(SecurityIncidentObservation.For(context, SecurityIncidentTypes.ConfirmedIntegrityMismatch, null, ExportIncidentSources.Download, "EXPORT_" + reason), CancellationToken.None).ConfigureAwait(false);
        await InvalidateAsync(context, job, ExportInvalidationReasons.ArtifactTampered, cancellationToken).ConfigureAwait(false);
        await AuditFailureAsync(context, job.ExportJobId, reason, CancellationToken.None).ConfigureAwait(false);
    }

    private async Task InvalidateAsync(RequestContext context, ExportJob job, string reason, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        try
        {
            await authority.RevokeAsWorkloadAsync(new AuthorityRevokeExportRequest(context.OrganizationId, job.AuthorityExportAuthorizationId, null, "INVALIDATED"), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException or TaskCanceledException)
        {
            // Best effort (revoke-only); the business state below is final either way.
        }

        await using var scope = await store.BeginScopeAsync(CancellationToken.None).ConfigureAwait(false);
        var tracked = await scope.FindExportJobAsync(context.OrganizationId, context.LocalUserId, job.ExportJobId, CancellationToken.None).ConfigureAwait(false);
        if (tracked is null || !ExportJobStates.CanTransition(tracked.ExportJobState, ExportJobStates.Invalidated) || tracked.ExportJobState == ExportJobStates.Invalidated)
        {
            return;
        }

        var now = clock.GetUtcNow();
        tracked.InvalidationReasonCode = reason;
        ExportJobLifecycle.Move(tracked, ExportJobStates.Invalidated, now);
        AuditRecorder.Record(scope, context, clock, AuditCategories.Record, AuditActions.ExportInvalidated, "export invalidated", targetEntityType: "ExportJob", targetEntityId: job.ExportJobId,
            metadata: new { exportJobId = job.ExportJobId, reasonCode = reason });
        await NotificationWriter.RecordForExportAsync(scope, job.TenantId, tracked.RequestedByUserId, NotificationKinds.ExportInvalidated, job.ExportJobId, now, CancellationToken.None).ConfigureAwait(false);
        await scope.CommitAsync(CancellationToken.None).ConfigureAwait(false);
    }

    private Task AuditFailureAsync(RequestContext context, Guid exportJobId, string reason, CancellationToken cancellationToken) =>
        AuditRecorder.RecordAsync(store, context, clock, AuditCategories.Record, AuditActions.ExportDownloadFailed, "export download refused or stopped", null, "Denied",
            new { exportJobId, reasonCode = SecurityIncidentClassifier.SanitizeCode(reason) }, cancellationToken);

    /// <summary>DOC-MO1: <see cref="ArtifactFormat.ExportArtifactReader"/>'s reason for a committed part that storage confirms missing.</summary>
    private const string MissingPartReason = "PART_OBJECT_MISSING";

    /// <summary>
    /// DOC-MO1 review finding 1: a missing part is explained by the job's own lifecycle when, read again, the job is no longer
    /// <c>Ready</c>, its expiry has passed, or a part of it is marked purged. The sweeper commits the terminal state before it deletes a
    /// blob, so this check cannot miss a legitimate purge. Otherwise the missing part is tamper evidence.
    /// </summary>
    private async Task<bool> EndedByLifecycleAsync(RequestContext context, Guid exportJobId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var current = await scope.FindExportJobAsync(context.OrganizationId, context.LocalUserId, exportJobId, cancellationToken).ConfigureAwait(false);
        if (current is null || current.ExportJobState != ExportJobStates.Ready || clock.GetUtcNow() >= current.ExpiresOn)
        {
            return true;
        }

        var parts = await scope.GetExportJobPartsAsync(exportJobId, cancellationToken).ConfigureAwait(false);
        return parts.Any(p => p.PartCommittedOn is not null && p.PartPurgedOn is not null);
    }

    private static string Reason(Exception ex) => ex switch
    {
        ExportArtifactFormatException f => f.ReasonCode,
        ExportPartAuthenticationException a => a.ReasonCode,
        ExportSealVerificationException s => s.ReasonCode,
        _ => "ARTIFACT_INVALID",
    };

    /// <summary>Phase C17: a governance export's re-verification reads through its Authority authorization (the Authority decides what it confers).</summary>
    private static RequestContext Reader(RequestContext context, ExportJob job) =>
        job.IsGovernance ? context with { GovernanceExportAuthorizationId = job.AuthorityExportAuthorizationId } : context;

    private async Task<ExportJob> LoadAsync(RequestContext context, Guid exportJobId, CancellationToken cancellationToken)
    {
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var job = await scope.FindExportJobAsync(context.OrganizationId, context.LocalUserId, exportJobId, cancellationToken).ConfigureAwait(false);
        return job is null || job.AuthorityExportAuthorizationId is null ? throw ExportErrorCodes.JobNotFound() : job;
    }

    private async Task<ExportJob> RequireReadyAsync(RequestContext context, Guid exportJobId, CancellationToken cancellationToken)
    {
        var job = await LoadAsync(context, exportJobId, cancellationToken).ConfigureAwait(false);
        return job.ExportJobState switch
        {
            ExportJobStates.Ready when clock.GetUtcNow() < job.ExpiresOn => job,
            ExportJobStates.Ready or ExportJobStates.Expired => throw new BusinessException(ExportErrorCodes.Expired, 410, "the export has expired"),
            ExportJobStates.Invalidated or ExportJobStates.Cancelled => throw new BusinessException(ExportErrorCodes.Invalidated, 409, "the export is no longer available"),
            _ => throw new BusinessException(ExportErrorCodes.NotReady, 409, "the export is not ready"),
        };
    }

    /// <summary>A write-through sink that hashes every byte it forwards.</summary>
    private sealed class DigestingStream(Stream inner) : Stream
    {
        private readonly IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        public string Digest() => Convert.ToHexStringLower(hash.GetHashAndReset());

        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("synchronous I/O is not supported");

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            hash.AppendData(buffer.Span);
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                hash.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}

/// <summary>A signature, statement or pin that does not verify (refuses the download, invalidates the job, records an incident).</summary>
public sealed class ExportSealVerificationException(string reasonCode) : Exception("export manifest signature refused: " + reasonCode)
{
    public string ReasonCode { get; } = reasonCode;
}

/// <summary>
/// Business-side verification of the Authority's ES256 manifest signature (§3.8.1): pinned keys only — the Authority's configured pins and,
/// when configured, this host's own fingerprint allowlist (<see cref="ExportOptions.TrustedSealKeyFingerprints"/>) — inside the pin's
/// window for <c>publishedOn</c>; the canonical export statement domain; key name and version equal to the envelope's. Never a search-seal
/// signature (other domain, other pins).
/// </summary>
public static class ExportSealVerification
{
    public static async Task<ExportManifestStatementV1> VerifyAsync(IExportAuthorizationAuthority authority, ExportOptions options, AuthorityExportPublication publication, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(authority);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(publication);
        AuthorityExportSigningKeys keys;
        try
        {
            keys = await authority.GetSigningKeysAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (AuthorityClientException)
        {
            throw new ExportSealVerificationException("PINS_UNAVAILABLE");
        }

        return Verify(keys, options.TrustedSealKeyFingerprints, publication);
    }

    public static ExportManifestStatementV1 Verify(AuthorityExportSigningKeys keys, IReadOnlyCollection<string> trustedFingerprints, AuthorityExportPublication publication)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(trustedFingerprints);
        ArgumentNullException.ThrowIfNull(publication);
        byte[] statementBytes;
        byte[] signature;
        try
        {
            statementBytes = Convert.FromBase64String(publication.StatementBase64);
            signature = Convert.FromBase64String(publication.SignatureBase64);
        }
        catch (FormatException)
        {
            throw new ExportSealVerificationException("SIGNATURE_ENCODING_INVALID");
        }

        ExportManifestStatementV1 statement;
        try
        {
            statement = ExportManifestSealV1.Parse(statementBytes);
        }
        catch (EnterpriseForms.Integrity.IntegrityFormatException)
        {
            throw new ExportSealVerificationException("STATEMENT_NOT_CANONICAL");
        }

        if (publication.Algorithm != ExportManifestSealV1.Algorithm || keys.Domain != ExportManifestSealV1.Domain || statement.SigningKeyName != publication.SigningKeyName || statement.SigningKeyVersion != publication.SigningKeyVersion
            || statement.PublishedOn != publication.PublishedOn.ToUniversalTime())
        {
            throw new ExportSealVerificationException("ENVELOPE_MISMATCH");
        }

        var pin = keys.Keys.FirstOrDefault(k => k.KeyName == statement.SigningKeyName && k.KeyVersion == statement.SigningKeyVersion) ?? throw new ExportSealVerificationException("KEY_NOT_PINNED");
        byte[] spki;
        try
        {
            spki = Convert.FromBase64String(pin.SubjectPublicKeyInfoBase64);
        }
        catch (FormatException)
        {
            throw new ExportSealVerificationException("KEY_NOT_PINNED");
        }

        var fingerprint = Convert.ToHexStringLower(SHA256.HashData(spki));
        if (fingerprint != pin.Sha256FingerprintHex || (trustedFingerprints.Count > 0 && !trustedFingerprints.Contains(fingerprint, StringComparer.Ordinal)))
        {
            throw new ExportSealVerificationException("KEY_NOT_TRUSTED");
        }

        if ((pin.NotBefore is { } from && statement.PublishedOn < from) || (pin.NotAfter is { } to && statement.PublishedOn >= to))
        {
            throw new ExportSealVerificationException("KEY_OUTSIDE_WINDOW");
        }

        using var key = SearchSealSignatureV1.ImportPinnedPublicKey(spki);
        if (!SearchSealSignatureV1.Verify(key, statementBytes, signature))
        {
            throw new ExportSealVerificationException("SIGNATURE_INVALID");
        }

        return statement;
    }
}

/// <summary><c>manifest.signature.json</c> from the Authority-held statement and signature (only the statement bytes are signed).</summary>
public static class ExportSignatureDocuments
{
    public static ExportManifestSignatureDocument Build(AuthorityExportPublication publication)
    {
        ArgumentNullException.ThrowIfNull(publication);
        var statement = ExportManifestSealV1.Parse(Convert.FromBase64String(publication.StatementBase64));
        return new ExportManifestSignatureDocument(publication.StatementBase64,
            new ExportManifestStatementCopy(ExportManifestSealV1.Domain, statement.OrganizationId, statement.ExportJobId, statement.ExportAuthorizationId, statement.RequestedByUserId, statement.RecordSetDigest,
                statement.ManifestSha256, statement.ContentSha256, statement.ArtifactPartsDigest, statement.Intent, statement.Format, statement.PublishedOn),
            false, ExportManifestSealV1.Algorithm, statement.SigningKeyName, statement.SigningKeyVersion, publication.SignatureBase64);
    }
}
