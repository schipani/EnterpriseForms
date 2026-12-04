using System.Text.Json;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Organizations.Retention;

namespace EnterpriseForms.Application.Features.Organizations.Retention;

/// <summary>Outcome of one worker step (diagnostics; counts only).</summary>
public sealed record RetentionWorkerStep(bool RanAny, bool Completed, string? FailureCode);

/// <summary>
/// Phase C16 (OD-AI-9): the retention worker step. Leases the oldest queued (or abandoned) approved run, calls the engine once (bounded), and
/// completes the run when nothing remains; otherwise the lease is released for the next step (resumable: recorded items are never repeated).
/// A missing purge credential, an authorization that is not Approved, or a run older than its attempt bound fails the run closed with a code
/// (nothing more is deleted). Transient Authority and storage outages leave the run for a later attempt.
/// </summary>
public sealed class RetentionWorkerService(IRetentionStore store, IRetentionDispositionService engine, TimeProvider clock, RetentionOptions options)
{
    public const int MaximumAttempts = 1000;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<RetentionWorkerStep> StepAsync(string leaseOwner, CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var run = await store.TryLeaseNextRunAsync(leaseOwner, now, now.AddSeconds(Math.Max(30, options.RunLeaseSeconds)), cancellationToken).ConfigureAwait(false);
        if (run is null)
        {
            return new RetentionWorkerStep(false, false, null);
        }

        string? failure = null;
        RetentionDispositionResult? result = null;
        try
        {
            result = await engine.DisposeAsync(new RetentionDispositionRequest(run.TenantId, run.DispositionOperationId, run.DispositionBasisName, run.RunScopeName, run.FormDefinitionId, run.FormRecordId, null, null),
                cancellationToken).ConfigureAwait(false);
        }
        catch (RetentionPurgeCredentialUnavailableException)
        {
            failure = "RETENTION_PURGE_CREDENTIAL_UNAVAILABLE";
        }
        catch (InvalidOperationException)
        {
            failure = "RETENTION_PURGE_NOT_APPROVED";
        }
        catch (AuthorityClientException ex) when (!ex.Retryable)
        {
            failure = ex.ErrorCode;
        }
        catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException or IOException && !cancellationToken.IsCancellationRequested)
        {
            // Transient: the lease expires and a later step resumes the run.
            if (run.RunAttemptCount < MaximumAttempts)
            {
                return new RetentionWorkerStep(true, false, "TRANSIENT");
            }

            failure = "RETENTION_PURGE_ATTEMPTS_EXHAUSTED";
        }

        var finished = clock.GetUtcNow();
        var change = new RetentionChangeSet();
        if (failure is not null)
        {
            run.RunStatusName = RetentionPurgeRunStates.Failed;
            run.LastErrorCode = failure;
            run.RunCompletedOn = finished;
        }
        else if (result!.IsComplete)
        {
            run.RunStatusName = RetentionPurgeRunStates.Completed;
            run.RunCompletedOn = finished;
            run.LastErrorCode = null;
            var totals = result.Categories.Where(c => c.CategoryName != RetentionCategories.ImmutableSecurityEvidence).ToList();
            change.Added.Add(new AuditEvent
            {
                AuditEventId = Guid.CreateVersion7(),
                TenantId = run.TenantId,
                EventOccurredOn = finished,
                EventCategory = AuditCategories.Security,
                EventAction = AuditActions.RetentionPurgeCompleted,
                EventOutcome = "Success",
                ActorUserId = null,
                ActorType = "Service",
                FormDefinitionId = run.FormDefinitionId,
                TargetEntityType = "RetentionPurgeRun",
                TargetEntityId = run.RetentionPurgeRunId,
                CorrelationIdentifier = Guid.CreateVersion7(),
                EventDescription = "Purge completed",
                EventMetadataJson = JsonSerializer.Serialize(new
                {
                    retentionPurgeRunId = run.RetentionPurgeRunId,
                    deletedCount = totals.Sum(c => c.DeletedCount),
                    retainedByLegalHoldCount = totals.Sum(c => c.RetainedByLegalHoldCount),
                    manualReviewCount = totals.Sum(c => c.ExceptionRequiresManualReviewCount),
                }, Json),
                EventSchemaVersion = 1,
            });
        }

        // Release the lease in every case (an incomplete run is resumed by the next step).
        run.RunLeaseOwnerText = null;
        run.RunLeaseExpiresOn = null;
        change.Updated.Add(run);
        await store.SaveAsync(change, cancellationToken).ConfigureAwait(false);
        return new RetentionWorkerStep(true, run.RunStatusName == RetentionPurgeRunStates.Completed, failure);
    }
}
