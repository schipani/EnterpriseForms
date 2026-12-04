using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Features.Organizations.Retention.Ports;

namespace EnterpriseForms.Application.Features.OrganizationOffboarding;

/// <summary>One pass of the offboarding disposition: cases disposed, cases still resumable, and failures by exception type (no identifiers, no data).</summary>
public sealed record OffboardingDispositionPass(int Pending, int Reported, int Resumable, IReadOnlyList<string> FailureKinds);

/// <summary>
/// C17 offboarding disposition (OD-AI-17, OD-AI-9): runs in the Worker under the retention worker's own Authority credential (the only one
/// that may dispose; the queue and the report use it too). For every case whose
/// disposition two platform operators authorized, it calls the retention purge engine at organization scope with the case id as the
/// idempotent disposition operation (the engine observes the legal holds current at execution, never disposes immutable security evidence
/// and resumes a partial run), then reports the count-only result to the Authority, which moves the case to Disposed or Retained once.
/// Each case is isolated: a failure leaves it pending for the next pass. Nothing here decides authorization.
/// </summary>
public sealed class OffboardingDispositionRunner(IOffboardingDispositionAuthority? authority = null, IRetentionDispositionService? disposition = null)
{
    public async Task<OffboardingDispositionPass> RunOnceAsync(CancellationToken cancellationToken)
    {
        if (disposition is null || authority is null)
        {
            // The retention purge engine or the retention worker credential is not composed in this deployment: nothing is disposed and
            // nothing is reported (fail closed).
            return new OffboardingDispositionPass(0, 0, 0, ["RetentionDispositionServiceUnavailable"]);
        }

        var pending = await authority.GetPendingOffboardingDispositionsAsync(new OffboardingDispositionPendingLookup(10), cancellationToken).ConfigureAwait(false);
        int reported = 0, resumable = 0;
        var failures = new List<string>();
        foreach (var item in pending.Items)
        {
            try
            {
                var result = await disposition.DisposeAsync(new RetentionDispositionRequest(item.OrganizationId, item.CaseId, RetentionDispositionBases.OrganizationOffboarding,
                    RetentionDispositionScopes.Organization, null, null, null, null) { RetainedExportJobId = item.RetainedExportJobId }, cancellationToken).ConfigureAwait(false);
                if (result.DispositionOperationId != item.CaseId)
                {
                    throw new InvalidOperationException("the disposition answered for another operation");
                }

                var categories = result.Categories.Select(c => new OffboardingDispositionCategoryCounts(c.CategoryName, c.DeletedCount, c.RetainedByLegalHoldCount, c.RetainedByImmutableAuditPolicyCount,
                    c.ExceptionRequiresManualReviewCount)).ToList();
                if (!result.IsComplete)
                {
                    resumable++; // the engine resumes by operation id on the next pass; nothing is reported until it is complete
                    continue;
                }

                var outcome = await authority.ReportOffboardingDispositionAsync(item.CaseId, new OffboardingDispositionReportCommand(item.OrganizationId, true, categories), cancellationToken).ConfigureAwait(false);
                if (outcome.Recorded)
                {
                    reported++;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is AuthorityClientException or InvalidOperationException or HttpRequestException)
            {
                failures.Add(ex.GetType().Name);
            }
        }

        return new OffboardingDispositionPass(pending.Items.Count, reported, resumable, failures);
    }
}
