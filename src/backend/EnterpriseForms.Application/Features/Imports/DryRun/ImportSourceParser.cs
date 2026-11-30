using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Application.Features.Imports.Sources;
using EnterpriseForms.Application.Features.Imports.Staging;
using EnterpriseForms.Domain.Features.Documents;
using EnterpriseForms.Domain.Features.Imports;

namespace EnterpriseForms.Application.Features.Imports.DryRun;

/// <summary>
/// Phase C13 WP2 (WP-0 §3.3 "Scanning", §3.10, §3.11): reads the committed source parts (each verified and decrypted in memory) and parses them
/// with the hardened reader of the job's format. At the dry run the source is scanned first: CSV and JSON whole (they are capped below the
/// scanner's limit), an archive per JSON and manifest entry before it is parsed (documents are scanned by the document pipeline). A scanner
/// that is unavailable throws <see cref="ScannerUnavailableException"/> (the job pauses as ScanPending); a source that does not scan clean is
/// refused. The archive's signature is verified against the Authority's export key pins and this host's fingerprint allowlist.
/// </summary>
public sealed class ImportSourceParser(ImportSourceStore sources, IFileMalwareScanner scanner, IExportAuthorizationAuthority exports, ImportOptions options)
{
    public async Task<ImportParsedSource> ParseAsync(ImportJob job, IReadOnlyList<ImportJobPart> parts, bool scan, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(parts);
        var committed = parts.Where(p => p.PartContentKindName == ImportPartKinds.SourcePart && p.PartCommittedOn is not null && p.PartPurgedOn is null).OrderBy(p => p.PartSequenceNumber).ToList();
        var bytes = sources.Open(job, committed);
        var limits = options.Limits();
        switch (job.ImportSourceFormat)
        {
            case ImportSourceFormats.Csv:
            case ImportSourceFormats.Json:
                {
                    if (bytes.Length > options.MaximumTextSourceBytes)
                    {
                        throw new ImportSourceException(ImportSourceErrorCodes.LimitExceeded, "the source exceeds the maximum size of its format");
                    }

                    await using var content = await bytes.OpenAsync(0, bytes.Length, cancellationToken).ConfigureAwait(false);
                    if (scan)
                    {
                        await ScanAsync(content, content.Length, cancellationToken).ConfigureAwait(false);
                        content.Position = 0;
                    }

                    return job.ImportSourceFormat == ImportSourceFormats.Csv ? CsvImportReader.Read(content, limits) : JsonImportReader.Read(content, limits);
                }

            case ImportSourceFormats.JsonArchive:
                {
                    AuthorityExportSigningKeys keys;
                    try
                    {
                        keys = await exports.GetSigningKeysAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch (AuthorityClientException)
                    {
                        throw new ImportSourceException(ImportSourceErrorCodes.ArchiveSignatureInvalid, "the export key pins are not available");
                    }

                    var expectations = new ImportArchiveExpectations(job.TenantId, job.RequestedByUserId, options.RequireArchiveRequesterBinding, keys, options.TrustedSealKeyFingerprints);
                    // The dry run (scan) also verifies every document entry's bytes against the signed manifest (AI review M4); a step re-parses without
                    // re-hashing gigabytes, and checks each document's bytes again before it reaches the document pipeline.
                    return await ArchiveImportReader.ReadAsync(bytes, expectations, limits, scan ? ScanEntryAsync : static (_, _) => Task.CompletedTask, cancellationToken, verifyDocumentBytes: scan).ConfigureAwait(false);
                }

            default:
                throw new ImportSourceException(ImportSourceErrorCodes.FormatUnsupported, "the source format is not identified");
        }
    }

    private async Task ScanEntryAsync(ReadOnlyMemory<byte> entry, CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream(entry.ToArray(), writable: false);
        await ScanAsync(stream, entry.Length, cancellationToken).ConfigureAwait(false);
    }

    private async Task ScanAsync(Stream content, long length, CancellationToken cancellationToken)
    {
        var result = await scanner.ScanAsync(content, length, cancellationToken).ConfigureAwait(false);
        if (result.Verdict == ScanVerdicts.Infected)
        {
            throw new ImportSourceException(ImportSourceErrorCodes.SourceRejected, "the source did not scan clean");
        }

        if (result.Verdict != ScanVerdicts.Clean)
        {
            throw new ScannerUnavailableException("the scanner did not return a clean verdict");
        }
    }
}
