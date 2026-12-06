using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.Content;
using AuthorizationAuthority.Domain.Features.Retention;
using EnterpriseForms.Integrity;

namespace AuthorizationAuthority.Application.Features.Exports;

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (C-255): the manifest rejection reasons of the retained-version completeness check. Reasons only (never values);
/// they travel in the 422 <c>EXPORT_MANIFEST_REJECTED</c> detail and the journal, and the business shows only the export code.
/// </summary>
public static class RetainedVersionReasons
{
    /// <summary>An expected retained version is neither included nor withheld (also a version wrongly left out as if it were disposed).</summary>
    public const string Missing = "RETAINED_VERSION_MISSING";

    /// <summary>A document version is listed more than once (included twice, or withheld twice).</summary>
    public const string Duplicate = "DOCUMENT_VERSION_DUPLICATE";

    /// <summary>A listed version is not an accepted version of the attachment at or below the exported revision.</summary>
    public const string Unexpected = "RETAINED_VERSION_UNEXPECTED";

    /// <summary>An attachment lists as many versions as expected but with other numbers.</summary>
    public const string Renumbered = "RETAINED_VERSION_RENUMBERED";

    /// <summary>The same document version is both included and withheld.</summary>
    public const string IncludedAndWithheld = "DOCUMENT_VERSION_INCLUDED_AND_WITHHELD";

    /// <summary>A listed version was disposed by an approved retention purge before the export was authorized.</summary>
    public const string Disposed = "RETAINED_VERSION_DISPOSED";

    /// <summary>A listed version was disposed after the export was authorized (a race between generation and publication): stale.</summary>
    public const string Stale = "RETAINED_VERSION_INVENTORY_STALE";

    /// <summary>A relevant attachment leaf has no version number (accepted before C10 WP8): completeness cannot be proven.</summary>
    public const string EvidenceMissing = ExportErrorCodes.RetainedVersionEvidenceMissing;

    /// <summary>The Authority's own history is inconsistent (gap, duplicate revision, foreign commit, disposal of a current or unknown version).</summary>
    public const string Invalid = "RETAINED_VERSION_INVENTORY_INVALID";

    /// <summary>The record's accepted history is longer than the configured bound.</summary>
    public const string BoundExceeded = ExportErrorCodes.RetainedVersionInventoryBoundExceeded;

    /// <summary>The exported revision is no longer the accepted one at the inventory read (a content commit raced the export).</summary>
    public const string ContentChanged = "CONTENT_CHANGED";
}

/// <summary>One expected retained version and the latest accepted commit (at or below the exported revision) that carries it.</summary>
public sealed record RetainedAttachmentVersion(Guid FileAttachmentId, int VersionNumber, Guid SourceCommittedOperationId, long SourceContentRevision);

/// <summary>A version the Authority recorded as disposed by an approved retention purge.</summary>
public sealed record DisposedAttachmentVersionFact(Guid FileAttachmentId, int VersionNumber, DateTimeOffset ContentDisposedOn);

/// <summary>
/// The expected document versions of one record at its exported revision: the current version of each in-scope attachment plus every
/// retained version (accepted on an attachment leaf of an earlier commit, not disposed), and the recorded disposals of those attachments.
/// </summary>
public sealed record RetainedVersionInventoryResult(
    string? Failure,
    IReadOnlyDictionary<Guid, int> CurrentVersions,
    IReadOnlyList<RetainedAttachmentVersion> Retained,
    IReadOnlyList<DisposedAttachmentVersionFact> Disposed)
{
    public static RetainedVersionInventoryResult Failed(string failure) => new(failure, new Dictionary<Guid, int>(), [], []);

    /// <summary>No attachment in scope: nothing to inventory.</summary>
    public static RetainedVersionInventoryResult Empty { get; } = new(null, new Dictionary<Guid, int>(), [], []);

    public bool IsRetained(Guid fileAttachmentId, int versionNumber) => Retained.Any(r => r.FileAttachmentId == fileAttachmentId && r.VersionNumber == versionNumber);

    public DisposedAttachmentVersionFact? DisposalOf(Guid fileAttachmentId, int versionNumber) =>
        Disposed.FirstOrDefault(d => d.FileAttachmentId == fileAttachmentId && d.VersionNumber == versionNumber);
}

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (C-255, format <c>C17_MIGRATION_PACKAGE_FORMAT.md</c> §4.3): the retained-version inventory, computed from
/// Authority state only (accepted manifest commits and leaves, accepted retention dispositions; never BusinessDb). Pages through the
/// record's accepted commits in revision order (<see cref="PageSize"/> per page) up to the exported revision, requires a contiguous
/// history 1..R whose revision R is the exported operation, and reads each earlier commit's leaves one commit at a time: O(R) commit
/// reads and O(sum of leaves) work per record, memory O(attachments × versions) of one record. Fails closed beyond the configured bound.
/// </summary>
public static class RetainedVersionInventory
{
    public const int PageSize = 500;

    /// <param name="currentAttachments">The in-scope attachments of the exported head: attachment id → its current leaf's version (null for a legacy leaf).</param>
    /// <param name="strict">
    /// True where completeness is promised (governance): a relevant leaf without a version number fails with
    /// <see cref="RetainedVersionReasons.EvidenceMissing"/>, and a disposal of a version the history never carried is invalid. False for an
    /// ordinary export (retained versions optional): legacy leaves confirm nothing and are ignored.
    /// </param>
    public static async Task<RetainedVersionInventoryResult> ComputeAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, Guid committedOperationId, long contentRevision,
        IReadOnlyDictionary<Guid, int?> currentAttachments, bool strict, int maximumCommits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(currentAttachments);
        if (contentRevision < 1)
        {
            return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.Invalid);
        }

        if (contentRevision > maximumCommits)
        {
            return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.BoundExceeded);
        }

        var current = new Dictionary<Guid, int>();
        foreach (var (attachment, version) in currentAttachments)
        {
            if (version is not { } known)
            {
                if (strict)
                {
                    return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.EvidenceMissing);
                }

                continue;
            }

            current[attachment] = known;
        }

        // (attachment, version) -> the latest earlier commit carrying it.
        var seen = new Dictionary<(Guid FileAttachmentId, int VersionNumber), (Guid Operation, long Revision)>();
        var expectedRevision = 1L;
        var after = 0L;
        var reachedHead = false;
        while (!reachedHead)
        {
            var page = await scope.GetManifestCommitsAsync(organizationId, formRecordId, after, PageSize, cancellationToken).ConfigureAwait(false);
            if (page.Count == 0)
            {
                break;
            }

            foreach (var commit in page)
            {
                if (commit.OrganizationId != organizationId || commit.FormRecordId != formRecordId || commit.CommittedContentRevision != expectedRevision)
                {
                    // A foreign commit, a gap or a duplicate revision: the Authority's own history does not hold (never counted).
                    return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.Invalid);
                }

                if (commit.CommittedContentRevision == contentRevision)
                {
                    if (commit.CommittedOperationId != committedOperationId)
                    {
                        return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.ContentChanged);
                    }

                    reachedHead = true;
                    break;
                }

                foreach (var leaf in await scope.GetManifestLeavesAsync(commit.RecordManifestCommitId, cancellationToken).ConfigureAwait(false))
                {
                    if (leaf.ManifestItemKindCode != (byte)ManifestItemKind.Attachment || !currentAttachments.ContainsKey(leaf.ManifestItemId))
                    {
                        continue;
                    }

                    if (leaf.AttachmentVersionNumber is not { } version)
                    {
                        if (strict)
                        {
                            return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.EvidenceMissing);
                        }

                        continue;
                    }

                    if (current.TryGetValue(leaf.ManifestItemId, out var currentVersion) && version > currentVersion)
                    {
                        // Versions only grow: an earlier commit cannot carry a version newer than the head's.
                        return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.Invalid);
                    }

                    seen[(leaf.ManifestItemId, version)] = (commit.CommittedOperationId, commit.CommittedContentRevision);
                }

                expectedRevision++;
            }

            after = page[^1].CommittedContentRevision;
        }

        if (!reachedHead)
        {
            return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.Invalid);
        }

        var disposed = new List<DisposedAttachmentVersionFact>();
        foreach (var disposition in await scope.Retention.GetDispositionsAsync(organizationId, formRecordId, cancellationToken).ConfigureAwait(false))
        {
            if (disposition.OrganizationId != organizationId || disposition.FormRecordId != formRecordId
                || disposition.DispositionKindName != RecordContentDispositionKinds.AttachmentVersionDisposed
                || disposition.DisposedFileAttachmentId is not { } attachment || disposition.DisposedAttachmentVersionNumber is not { } version
                || !currentAttachments.ContainsKey(attachment))
            {
                continue;
            }

            if ((current.TryGetValue(attachment, out var currentVersion) && version >= currentVersion) || (strict && !seen.ContainsKey((attachment, version))))
            {
                // A disposal of the current version (or a newer one), or of a version the history never carried: inconsistent state.
                return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.Invalid);
            }

            disposed.Add(new DisposedAttachmentVersionFact(attachment, version, disposition.ContentDisposedOn));
        }

        var retained = seen
            .Where(s => current.TryGetValue(s.Key.FileAttachmentId, out var currentVersion) && s.Key.VersionNumber < currentVersion
                && !disposed.Any(d => d.FileAttachmentId == s.Key.FileAttachmentId && d.VersionNumber == s.Key.VersionNumber))
            .Select(s => new RetainedAttachmentVersion(s.Key.FileAttachmentId, s.Key.VersionNumber, s.Value.Operation, s.Value.Revision))
            .OrderBy(r => r.FileAttachmentId).ThenBy(r => r.VersionNumber).ToList();
        return new RetainedVersionInventoryResult(null, current, retained, disposed);
    }
}

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (C-255, format <c>export-manifest-seal-format.md</c> §"Published document inventory"): the canonical encoding
/// of a publication's document versions and its SHA-256 (<c>published_document_inventory_sha256</c>). UTF-8 lines joined by LF, no
/// trailing LF: the domain line <c>EnterpriseForms/ExportDocumentInventory/v1</c>, then one line per version
/// <c>formRecordId:fileAttachmentId:versionNumber:disposition:level:registrationRevision</c> (lower-case hyphenated UUIDs, invariant
/// decimal integers, disposition <c>Included</c> or <c>Withheld</c>), sorted by record id, then attachment id (ordinal on the lower-case
/// text), then version number (numeric).
/// </summary>
public static class ExportDocumentInventoryV1
{
    public const string Domain = "EnterpriseForms/ExportDocumentInventory/v1";

    public const string Included = "Included";

    public const string Withheld = "Withheld";

    public sealed record Line(Guid FormRecordId, Guid FileAttachmentId, int VersionNumber, string Disposition, string DocumentSecurityLevel, long RegistrationRevision, bool Retained);

    public static string Canonical(IEnumerable<Line> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var ordered = lines
            .Select(l => (Record: l.FormRecordId.ToString("D"), Attachment: l.FileAttachmentId.ToString("D"), Line: l))
            .OrderBy(l => l.Record, StringComparer.Ordinal).ThenBy(l => l.Attachment, StringComparer.Ordinal).ThenBy(l => l.Line.VersionNumber)
            .Select(l =>
            {
                if (l.Line.VersionNumber < 1 || l.Line.RegistrationRevision < 0 || l.Line.Disposition is not (Included or Withheld) || string.IsNullOrEmpty(l.Line.DocumentSecurityLevel)
                    || l.Line.DocumentSecurityLevel.Contains(':', StringComparison.Ordinal) || l.Line.DocumentSecurityLevel.Contains('\n', StringComparison.Ordinal))
                {
                    throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export document inventory: invalid line");
                }

                return string.Join(':', l.Record, l.Attachment, l.Line.VersionNumber.ToString(System.Globalization.CultureInfo.InvariantCulture), l.Line.Disposition,
                    l.Line.DocumentSecurityLevel, l.Line.RegistrationRevision.ToString(System.Globalization.CultureInfo.InvariantCulture));
            });
        return string.Join('\n', ordered.Prepend(Domain));
    }

    public static byte[] Digest(IEnumerable<Line> lines) => System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Canonical(lines)));
}
