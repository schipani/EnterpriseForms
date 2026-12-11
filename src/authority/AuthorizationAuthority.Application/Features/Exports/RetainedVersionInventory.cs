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

    /// <summary>The Authority's own history is inconsistent (a gap in the accepted commits 1 … R, a foreign row, disposal of a current or unknown version).</summary>
    public const string Invalid = "RETAINED_VERSION_INVENTORY_INVALID";

    /// <summary>The record's accepted history is longer than the configured bound.</summary>
    public const string BoundExceeded = ExportErrorCodes.RetainedVersionInventoryBoundExceeded;

    /// <summary>The publication's aggregate commit or leaf budget is exhausted (review M3).</summary>
    public const string BudgetExceeded = ExportErrorCodes.RetainedVersionInventoryBudgetExceeded;

    /// <summary>The exported revision is no longer the accepted one at the inventory read (a content commit raced the export).</summary>
    public const string ContentChanged = "CONTENT_CHANGED";

    /// <summary>
    /// A listed version's head disposition (<c>RemovedFromHead</c> or none) differs from the Authority's: a version of an attachment no
    /// longer on the exported head must be classified as removed from head, and only such a version (review M1).
    /// </summary>
    public const string HeadDispositionMismatch = "DOCUMENT_HEAD_DISPOSITION_MISMATCH";
}

/// <summary>
/// One expected retained version and the latest accepted commit (at or below the exported revision) that carries it.
/// <paramref name="RemovedFromHead"/>: the attachment is no longer on the exported head (soft-deleted or unlinked; review M1).
/// </summary>
public sealed record RetainedAttachmentVersion(Guid FileAttachmentId, int VersionNumber, Guid SourceCommittedOperationId, long SourceContentRevision, bool RemovedFromHead = false);

/// <summary>A version the Authority recorded as disposed by an approved retention purge.</summary>
public sealed record DisposedAttachmentVersionFact(Guid FileAttachmentId, int VersionNumber, DateTimeOffset ContentDisposedOn);

/// <summary>
/// The expected document versions of one record at its exported revision: the current version of each in-scope attachment, every
/// retained version (accepted on an attachment leaf of an earlier commit, not disposed) and, where completeness is promised, every
/// non-disposed accepted version of an attachment no longer on the head (<see cref="RemovedAttachments"/>); and the recorded disposals.
/// </summary>
public sealed record RetainedVersionInventoryResult(
    string? Failure,
    IReadOnlyDictionary<Guid, int> CurrentVersions,
    IReadOnlyList<RetainedAttachmentVersion> Retained,
    IReadOnlyList<DisposedAttachmentVersionFact> Disposed,
    IReadOnlySet<Guid> RemovedAttachments)
{
    public static RetainedVersionInventoryResult Failed(string failure) => new(failure, new Dictionary<Guid, int>(), [], [], new HashSet<Guid>());

    /// <summary>No attachment in scope: nothing to inventory.</summary>
    public static RetainedVersionInventoryResult Empty { get; } = new(null, new Dictionary<Guid, int>(), [], [], new HashSet<Guid>());

    public bool IsRetained(Guid fileAttachmentId, int versionNumber) => Retained.Any(r => r.FileAttachmentId == fileAttachmentId && r.VersionNumber == versionNumber);

    public DisposedAttachmentVersionFact? DisposalOf(Guid fileAttachmentId, int versionNumber) =>
        Disposed.FirstOrDefault(d => d.FileAttachmentId == fileAttachmentId && d.VersionNumber == versionNumber);

    /// <summary>The versions one attachment must carry: its current version (when on the head) and its retained or removed-from-head versions.</summary>
    public HashSet<int> ExpectedVersions(Guid fileAttachmentId)
    {
        var versions = Retained.Where(r => r.FileAttachmentId == fileAttachmentId).Select(r => r.VersionNumber).ToHashSet();
        if (CurrentVersions.TryGetValue(fileAttachmentId, out var current))
        {
            versions.Add(current);
        }

        return versions;
    }
}

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (review M3): the aggregate work budget of one publication's (or one inventory-route call's) retained-version
/// inventory: accepted commits covered (the sum of the records' exported revisions) and attachment leaves read. Exhaustion fails closed
/// with <see cref="RetainedVersionReasons.BudgetExceeded"/>; nothing is truncated.
/// </summary>
public sealed class RetainedVersionBudget(long commits, long leaves)
{
    public long RemainingCommits { get; private set; } = commits;

    public long RemainingLeaves { get; private set; } = leaves;

    public long CommitsCovered { get; private set; }

    public long LeavesRead { get; private set; }

    public static RetainedVersionBudget From(ExportAuthorizationOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new RetainedVersionBudget(options.MaximumRetainedVersionCommitsPerPublication, options.MaximumRetainedVersionLeavesPerPublication);
    }

    internal bool TakeCommits(long count)
    {
        if (count > RemainingCommits)
        {
            return false;
        }

        RemainingCommits -= count;
        CommitsCovered += count;
        return true;
    }

    internal bool TakeLeaves(long count)
    {
        if (count > RemainingLeaves)
        {
            return false;
        }

        RemainingLeaves -= count;
        LeavesRead += count;
        return true;
    }
}

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (owner decision C-255, item 3): the retained-version inventories of a governance publication's records,
/// computed in their own scope <em>before</em> the organization lock is taken (no lock is held while the history is read). Each entry is
/// bound to the head it was computed for (record, committed operation, revision, attachment set); the per-record count of accepted
/// attachment-version dispositions is read first, so any disposal accepted after that read is detected by the locked re-validation.
/// Content commits and manifest leaves at or below the exported revision are append-only and immutable, so they need no re-read.
/// </summary>
internal sealed class PrecomputedInventories(RetainedVersionBudget budget, IReadOnlyDictionary<Guid, int> dispositionCounts)
{
    private readonly Dictionary<Guid, (Guid Operation, long Revision, Dictionary<Guid, int?> Current, RetainedVersionInventoryResult Result)> entries = [];

    /// <summary>The publication's shared work budget (precomputed records consumed it in manifest order; any record computed later continues it).</summary>
    public RetainedVersionBudget Budget { get; } = budget;

    public IReadOnlyCollection<Guid> RecordIds => entries.Keys;

    public void Add(Guid formRecordId, Guid operation, long revision, Dictionary<Guid, int?> current, RetainedVersionInventoryResult result) =>
        entries[formRecordId] = (operation, revision, current, result);

    /// <summary>The precomputed inventory when it was computed for exactly this head operation, revision and attachment set; otherwise null (computed under the lock).</summary>
    public RetainedVersionInventoryResult? TryTake(Guid formRecordId, Guid operation, long revision, IReadOnlyDictionary<Guid, int?> current) =>
        entries.TryGetValue(formRecordId, out var entry) && entry.Operation == operation && entry.Revision == revision
            && entry.Current.Count == current.Count && entry.Current.All(c => current.TryGetValue(c.Key, out var version) && version == c.Value)
            ? entry.Result : null;

    /// <summary>True when any record's count of accepted attachment-version dispositions differs from the one read before its inventory was computed.</summary>
    public bool DispositionsChanged(IReadOnlyDictionary<Guid, int> countsNow) =>
        entries.Keys.Any(id => countsNow.GetValueOrDefault(id) != dispositionCounts.GetValueOrDefault(id));
}
/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (C-255, format <c>C17_MIGRATION_PACKAGE_FORMAT.md</c> §4.2, §4.3): the retained-version inventory, computed
/// from Authority state only (accepted manifest commits and their attachment leaves, accepted retention dispositions; never BusinessDb).
/// Review M3: one indexed query per record reads only the attachment leaves of the record's commits at or below the exported revision R
/// (<see cref="IAuthorityScope.GetAttachmentLeavesUpToRevisionAsync"/>), bounded by the per-record history bound and the publication's
/// <see cref="RetainedVersionBudget"/>; memory O(attachment leaves) of one record. Round-2 minor 1: before it, one index-only aggregate
/// (<see cref="IAuthorityScope.GetManifestRevisionSummaryAsync"/>) proves the accepted commits 1 … R contiguous (count R, lowest 1, highest R). Review M1: where completeness is promised, every
/// attachment with a non-disposed accepted version at or below R is inventoried, including attachments no longer on the head.
/// </summary>
public static class RetainedVersionInventory
{
    /// <param name="currentAttachments">The in-scope attachments of the exported head: attachment id → its current leaf's version (null for a legacy leaf).</param>
    /// <param name="strict">
    /// True where completeness is promised (governance): a relevant leaf without a version number fails with
    /// <see cref="RetainedVersionReasons.EvidenceMissing"/>, attachments no longer on the head are inventoried, the head's attachment
    /// leaves must equal <paramref name="currentAttachments"/>, and a disposal of a version the history never carried is invalid. False
    /// for an ordinary export (retained versions optional): legacy leaves confirm nothing and are ignored; only head attachments count.
    /// </param>
    public static async Task<RetainedVersionInventoryResult> ComputeAsync(IAuthorityScope scope, Guid organizationId, Guid formRecordId, Guid committedOperationId, long contentRevision,
        IReadOnlyDictionary<Guid, int?> currentAttachments, bool strict, int maximumCommits, RetainedVersionBudget budget, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(currentAttachments);
        ArgumentNullException.ThrowIfNull(budget);
        if (contentRevision < 1)
        {
            return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.Invalid);
        }

        if (contentRevision > maximumCommits)
        {
            return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.BoundExceeded);
        }

        if (!budget.TakeCommits(contentRevision))
        {
            return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.BudgetExceeded);
        }

        // Round-2 minor 1: the accepted history 1 … R is contiguous (one aggregate over the unique (organization, record, revision) index):
        // a missing accepted commit would silently remove its leaves from the inventory, so it fails closed before anything is counted.
        var summary = await scope.GetManifestRevisionSummaryAsync(organizationId, formRecordId, contentRevision, cancellationToken).ConfigureAwait(false);
        if (summary.CommitCount != contentRevision || summary.MinimumRevision != 1 || summary.MaximumRevision != contentRevision)
        {
            return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.Invalid);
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

        // One indexed query (review M3); one row more than the remaining budget detects exhaustion without truncating silently.
        var limit = (int)Math.Min(budget.RemainingLeaves + 1, int.MaxValue);
        var rows = await scope.GetAttachmentLeavesUpToRevisionAsync(organizationId, formRecordId, contentRevision, limit, cancellationToken).ConfigureAwait(false);
        if (!budget.TakeLeaves(rows.Count))
        {
            return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.BudgetExceeded);
        }

        // (attachment, version) -> the latest earlier commit carrying it; the head's own attachment leaves (strict: must equal the head).
        var seen = new Dictionary<(Guid FileAttachmentId, int VersionNumber), (Guid Operation, long Revision)>();
        var headRows = new Dictionary<Guid, int?>();
        foreach (var row in rows)
        {
            if (row.OrganizationId != organizationId || row.FormRecordId != formRecordId || row.CommittedContentRevision < 1 || row.CommittedContentRevision > contentRevision)
            {
                // A foreign commit or a revision outside 1..R: the Authority's own history does not hold (never counted).
                return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.Invalid);
            }

            if (row.CommittedContentRevision == contentRevision)
            {
                if (row.CommittedOperationId != committedOperationId)
                {
                    return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.ContentChanged);
                }

                if (!headRows.TryAdd(row.FileAttachmentId, row.AttachmentVersionNumber))
                {
                    return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.Invalid);
                }

                continue;
            }

            var onHead = currentAttachments.ContainsKey(row.FileAttachmentId);
            if (!onHead && !strict)
            {
                continue;
            }

            if (row.AttachmentVersionNumber is not { } version)
            {
                if (strict)
                {
                    return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.EvidenceMissing);
                }

                continue;
            }

            if (version < 1 || (current.TryGetValue(row.FileAttachmentId, out var currentVersion) && version > currentVersion))
            {
                // Versions only grow: an earlier commit cannot carry a version newer than the head's.
                return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.Invalid);
            }

            seen[(row.FileAttachmentId, version)] = (row.CommittedOperationId, row.CommittedContentRevision);
        }

        if (strict && (headRows.Count != current.Count || headRows.Any(h => !current.TryGetValue(h.Key, out var version) || h.Value != version)))
        {
            // The head's attachment leaves read now differ from the head the caller verified: inconsistent Authority state.
            return RetainedVersionInventoryResult.Failed(RetainedVersionReasons.Invalid);
        }

        var removed = strict ? seen.Keys.Select(k => k.FileAttachmentId).Where(a => !currentAttachments.ContainsKey(a)).ToHashSet() : [];
        var disposed = new List<DisposedAttachmentVersionFact>();
        foreach (var disposition in await scope.Retention.GetDispositionsAsync(organizationId, formRecordId, cancellationToken).ConfigureAwait(false))
        {
            if (disposition.OrganizationId != organizationId || disposition.FormRecordId != formRecordId
                || disposition.DispositionKindName != RecordContentDispositionKinds.AttachmentVersionDisposed
                || disposition.DisposedFileAttachmentId is not { } attachment || disposition.DisposedAttachmentVersionNumber is not { } version
                || !(currentAttachments.ContainsKey(attachment) || removed.Contains(attachment)))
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

        var disposedKeys = disposed.Select(d => (d.FileAttachmentId, d.VersionNumber)).ToHashSet();
        var retained = seen
            .Where(s => !disposedKeys.Contains(s.Key)
                && ((current.TryGetValue(s.Key.FileAttachmentId, out var currentVersion) && s.Key.VersionNumber < currentVersion) || removed.Contains(s.Key.FileAttachmentId)))
            .Select(s => new RetainedAttachmentVersion(s.Key.FileAttachmentId, s.Key.VersionNumber, s.Value.Operation, s.Value.Revision, removed.Contains(s.Key.FileAttachmentId)))
            .OrderBy(r => r.FileAttachmentId).ThenBy(r => r.VersionNumber).ToList();
        return new RetainedVersionInventoryResult(null, current, retained, disposed, removed);
    }
}

/// <summary>
/// BL-DOCSEC-01 DS-2a WP-D (C-255, format <c>export-manifest-seal-format.md</c> §"Published document inventory"): the canonical encoding
/// of a publication's document versions and its SHA-256 (<c>published_document_inventory_sha256</c>). UTF-8 lines joined by LF, no
/// trailing LF: the domain line <c>EnterpriseForms/ExportDocumentInventory/v1</c>, then one line per version
/// <c>formRecordId:fileAttachmentId:versionNumber:disposition:level:registrationRevision:headDisposition</c> (lower-case hyphenated
/// UUIDs, invariant decimal integers, disposition <c>Included</c> or <c>Withheld</c>, head disposition <c>Current</c> (the attachment's
/// version on the exported head), <c>Retained</c> (an earlier version of an attachment on the head) or <c>RemovedFromHead</c> (a version
/// of an attachment no longer on the head; review M1)), sorted by record id, then attachment id (ordinal on the lower-case text), then
/// version number (numeric). The format is still v1: it was not published before the review fix.
/// </summary>
public static class ExportDocumentInventoryV1
{
    public const string Domain = "EnterpriseForms/ExportDocumentInventory/v1";

    public const string Included = "Included";

    public const string Withheld = "Withheld";

    /// <summary>Head disposition: the attachment's version on the exported head.</summary>
    public const string Current = "Current";

    /// <summary>Head disposition: an earlier version of an attachment on the exported head.</summary>
    public const string Retained = "Retained";

    /// <summary>Head disposition: a version of an attachment no longer on the exported head (soft-deleted or unlinked).</summary>
    public const string RemovedFromHead = "RemovedFromHead";

    public sealed record Line(Guid FormRecordId, Guid FileAttachmentId, int VersionNumber, string Disposition, string DocumentSecurityLevel, long RegistrationRevision, string HeadDisposition);

    public static string HeadDispositionOf(bool retained, bool removedFromHead) => removedFromHead ? RemovedFromHead : retained ? Retained : Current;

    public static string Canonical(IEnumerable<Line> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var ordered = lines
            .Select(l => (Record: l.FormRecordId.ToString("D"), Attachment: l.FileAttachmentId.ToString("D"), Line: l))
            .OrderBy(l => l.Record, StringComparer.Ordinal).ThenBy(l => l.Attachment, StringComparer.Ordinal).ThenBy(l => l.Line.VersionNumber)
            .Select(l =>
            {
                if (l.Line.VersionNumber < 1 || l.Line.RegistrationRevision < 0 || l.Line.Disposition is not (Included or Withheld)
                    || l.Line.HeadDisposition is not (Current or Retained or RemovedFromHead) || string.IsNullOrEmpty(l.Line.DocumentSecurityLevel)
                    || l.Line.DocumentSecurityLevel.Contains(':', StringComparison.Ordinal) || l.Line.DocumentSecurityLevel.Contains('\n', StringComparison.Ordinal))
                {
                    throw new IntegrityFormatException(IntegrityFormatErrorCode.TypeMismatch, "export document inventory: invalid line");
                }

                return string.Join(':', l.Record, l.Attachment, l.Line.VersionNumber.ToString(System.Globalization.CultureInfo.InvariantCulture), l.Line.Disposition,
                    l.Line.DocumentSecurityLevel, l.Line.RegistrationRevision.ToString(System.Globalization.CultureInfo.InvariantCulture), l.Line.HeadDisposition);
            });
        return string.Join('\n', ordered.Prepend(Domain));
    }

    public static byte[] Digest(IEnumerable<Line> lines) => System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Canonical(lines)));
}
