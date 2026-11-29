using EnterpriseForms.Application.Common;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Domain.Features.Exports;

namespace EnterpriseForms.Application.Features.Exports.Generation;

/// <summary>
/// C12 review finding 6: the lease of one advance step and the job revision the step works from.
/// <list type="bullet">
/// <item><see cref="HeartbeatAsync"/> renews the lease (only while this step still holds it, unexpired) once a third of its duration has
/// passed; it runs between records, while a document streams and before every part upload, so a long step never outlives its lease. A
/// failed renewal aborts the step (409, nothing of it is committed; the sweeper deletes its uploaded attempts).</item>
/// <item><see cref="Require"/> guards every commit of the step: the job must still be leased to this step and still be at the revision the
/// step last committed (or started from). After a commit, <see cref="Committed"/> records the new revision.</item>
/// </list>
/// Two steps therefore never both commit: the one that lost its lease (or saw another commit) refuses, so a final step never produces a
/// second manifest that the Authority would treat as a publication conflict.
/// </summary>
public sealed class ExportStepLease(IBusinessStore store, TimeProvider clock, Guid exportJobId, string owner, TimeSpan duration, long revision)
{
    private long renewedAt = clock.GetTimestamp();

    public string Owner => owner;

    public long ExpectedRevision { get; private set; } = revision;

    public async Task HeartbeatAsync(CancellationToken cancellationToken)
    {
        if (clock.GetElapsedTime(renewedAt) < duration / 3)
        {
            return;
        }

        var now = clock.GetUtcNow();
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        if (!await scope.RenewExportJobLeaseAsync(exportJobId, owner, now, now + duration, cancellationToken).ConfigureAwait(false))
        {
            throw Lost();
        }

        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        renewedAt = clock.GetTimestamp();
    }

    /// <summary>Refuses a commit unless the tracked job is still leased to this step, unexpired, at the expected revision.</summary>
    public void Require(ExportJob? current)
    {
        if (current is null || current.JobLeaseOwnerText != owner || current.JobLeaseExpiresOn is not { } until || until <= clock.GetUtcNow() || current.JobRevisionNumber != ExpectedRevision)
        {
            throw Lost();
        }
    }

    public void Committed(ExportJob job)
    {
        ArgumentNullException.ThrowIfNull(job);
        ExpectedRevision = job.JobRevisionNumber;
    }

    private static BusinessException Lost() => new(ExportErrorCodes.StepConflict, 409, "this step of the export lost its lease or the export changed meanwhile; nothing of the step was kept");
}
