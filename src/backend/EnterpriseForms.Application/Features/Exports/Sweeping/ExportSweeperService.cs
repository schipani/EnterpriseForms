using System.Text.Json;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Documents.Ports;
using EnterpriseForms.Application.Features.Exports.Ports;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Exports;

namespace EnterpriseForms.Application.Features.Exports.Sweeping;

/// <summary>Counts of one sweep (diagnostics and tests; never identifiers).</summary>
public sealed record ExportSweepResult(int JobsExpired, int SubmissionsFailed, int PartsPurged, int PurgeFailures);

/// <summary>
/// Phase C12 WP3 (WP-0 §3.7, §3.9; DR-10, DR-11): the export sweeper, run by the Worker as a service identity. It is row-driven only (storage
/// has no list operation): Ready jobs past <c>expiresOn</c> and open jobs past their generation deadline become Expired and their Authority
/// authorization is revoked (workload revoke-only); a submission that never reached the Authority within an hour is failed; and every part
/// of a purgeable job, and every uncommitted attempt older than the sweep age, has its blob deleted and its wrapped data key erased (so a
/// soft-deleted blob version or replica stays undecryptable). Job metadata rows stay (retention is Phase C16).
/// </summary>
public sealed class ExportSweeperService(IBusinessStore store, IExportAuthorizationAuthority authority, IFileStorageProvider storage, TimeProvider clock, ExportOptions options)
{
    private const int BatchSize = 100;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<ExportSweepResult> SweepAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var expired = 0;
        var submissions = 0;
        List<ExportJob> due;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            due = await scope.GetExportJobsDueForSweepAsync(now, now.AddMinutes(-options.UncommittedAttemptSweepMinutes), BatchSize, cancellationToken).ConfigureAwait(false);
            foreach (var job in due)
            {
                if (job.ExportJobState == ExportJobStates.Admitted && job.AuthorityExportAuthorizationId is null)
                {
                    job.LastErrorCode = ExportErrorCodes.SubmissionIncomplete;
                    ExportJobLifecycle.Move(job, ExportJobStates.Failed, now);
                    submissions++;
                }
                else
                {
                    ExportJobLifecycle.Move(job, ExportJobStates.Expired, now);
                    scope.AddAuditEvent(ServiceEvent(job, AuditActions.ExportExpired, "export expired; its authorization is revoked and its parts are purged",
                        new { exportJobId = job.ExportJobId, reasonCode = job.ReadyOn is null ? "GENERATION_DEADLINE_PASSED" : "READY_LIFETIME_ENDED" }, now));
                    expired++;
                }
            }

            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var job in due)
        {
            try
            {
                await authority.RevokeAsWorkloadAsync(new AuthorityRevokeExportRequest(job.TenantId, null, job.ExportJobId, "EXPIRED"), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                // Revoke-only and best effort (an Authority that never authorized the job answers 404); the Authority's own deadline and
                // artifact expiry bound the authorization regardless.
            }
        }

        var purged = 0;
        var purgeFailures = 0;
        List<ExportJobPart> parts;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            parts = await scope.GetExportPartsDueForPurgeAsync(now, now.AddMinutes(-options.UncommittedAttemptSweepMinutes), ExportErrorCodes.Retryable, BatchSize * 2, cancellationToken).ConfigureAwait(false);
        }

        foreach (var part in parts)
        {
            try
            {
                await storage.DeleteAsync(StorageArea.Exports, part.StorageObjectKey, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException)
            {
                purgeFailures++;
                continue; // retried by the next sweep; the key is erased only once the blob is gone or provably absent
            }

            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            var tracked = (await scope.GetExportJobPartsAsync(part.ExportJobId, cancellationToken).ConfigureAwait(false)).SingleOrDefault(p => p.ExportJobPartId == part.ExportJobPartId);
            if (tracked is not null && tracked.PartPurgedOn is null)
            {
                tracked.WrappedDataKeyBytes = null;
                tracked.PartPurgedOn = clock.GetUtcNow();
                await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
                purged++;
            }
        }

        return new ExportSweepResult(expired, submissions, purged, purgeFailures);
    }

    private static AuditEvent ServiceEvent(ExportJob job, string action, string description, object metadata, DateTimeOffset now) => new()
    {
        AuditEventId = Guid.CreateVersion7(),
        TenantId = job.TenantId,
        EventOccurredOn = now,
        EventCategory = AuditCategories.Record,
        EventAction = action,
        EventOutcome = "Success",
        ActorUserId = null,
        ActorType = "Service",
        TargetEntityType = "ExportJob",
        TargetEntityId = job.ExportJobId,
        CorrelationIdentifier = Guid.CreateVersion7(),
        EventDescription = description,
        EventMetadataJson = JsonSerializer.Serialize(metadata, Json),
        EventSchemaVersion = 1,
    };
}
