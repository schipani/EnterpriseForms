using System.Text.Json;
using EnterpriseForms.Application.Common.Authority;
using EnterpriseForms.Application.Common.Persistence;
using EnterpriseForms.Application.Features.Audit;
using EnterpriseForms.Application.Features.Imports.Ports;
using EnterpriseForms.Domain.Features.Audit;
using EnterpriseForms.Domain.Features.Imports;

namespace EnterpriseForms.Application.Features.Imports.Sweeping;

/// <summary>What one abandonment sweep did (counts only).</summary>
public sealed record RegistrationAbandonmentSweepResult(int NominatedRecords, int AbandonedRecords, int NotEligibleRecords, int AuthorityFailures, int CleanedUpRecords)
{
    public bool AnyActivity => NominatedRecords + CleanedUpRecords + AuthorityFailures > 0;
}

/// <summary>
/// Phase C16 (OD-AI-10; DR-C7-1; C13 WP-0 §3.6 "Registered but uncommitted"): the Worker's use of the Authority's single
/// <c>AbandonRecordRegistration</c> transition for orphan import registrations and stale interactive registrations without accepted content.
/// <list type="bullet">
/// <item>It nominates record ids from BusinessDb hints (creation attempts whose record has no projected accepted content, and import rows
/// whose evidence-derived outcome is RegisteredNotCommitted, older than <see cref="ImportOptions.RegistrationAbandonmentAgeHours"/>). The
/// hints decide nothing: the Authority abandons a record only from its own facts (revision 0, age, no children or shares, the import
/// authorization ended) and answers per record.</item>
/// <item>Each answer is kept in <c>record_registration_abandonment_checks</c> so an id is not nominated every sweep: a refusal is nominated
/// again after <see cref="ImportOptions.RegistrationAbandonmentRecheckHours"/>; an abandonment is final.</item>
/// <item>Only for a record the Authority answered abandoned, the business frees its child-list slot (its active parent link is marked
/// Removed; nothing is deleted) and records <c>RECORD_REGISTRATION_ABANDONED</c> (service actor; the command and the reason code only).</item>
/// </list>
/// An Authority outage leaves everything to the next sweep. It makes no user decision and reads no record content.
/// </summary>
public sealed class RegistrationAbandonmentSweeper(IBusinessStore store, IImportOperatorAuthority authority, TimeProvider clock, ImportOptions options)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<RegistrationAbandonmentSweepResult> SweepAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        List<(Guid TenantId, Guid FormRecordId)> candidates;
        await using (var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            candidates = await scope.GetRegistrationAbandonmentCandidatesAsync(now.AddHours(-options.RegistrationAbandonmentAgeHours), now.AddHours(-options.RegistrationAbandonmentRecheckHours),
                options.RegistrationAbandonmentBatchSize, cancellationToken).ConfigureAwait(false);
        }

        int abandoned = 0, refused = 0, failures = 0;
        foreach (var tenant in candidates.GroupBy(c => c.TenantId))
        {
            AuthorityAbandonRecordRegistrationsResult answer;
            try
            {
                answer = await authority.AbandonRecordRegistrationsAsync(new AuthorityAbandonRecordRegistrationsRequest(tenant.Key, [.. tenant.Select(c => c.FormRecordId)]), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException or TimeoutException)
            {
                failures++; // retried by the next sweep (nothing recorded)
                continue;
            }

            var nominated = tenant.Select(c => c.FormRecordId).ToHashSet();
            await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
            foreach (var item in answer.Items.Where(i => nominated.Contains(i.FormRecordId)))
            {
                var terminal = RecordRegistrationAbandonmentCheck.IsTerminal(item.OutcomeName);
                abandoned += terminal ? 1 : 0;
                refused += terminal ? 0 : 1;
                var check = await scope.FindRegistrationAbandonmentCheckAsync(tenant.Key, item.FormRecordId, cancellationToken).ConfigureAwait(false);
                if (check is null)
                {
                    scope.AddRegistrationAbandonmentCheck(new RecordRegistrationAbandonmentCheck
                    {
                        RecordRegistrationAbandonmentCheckId = Guid.CreateVersion7(), TenantId = tenant.Key, FormRecordId = item.FormRecordId, AbandonmentOutcomeName = Outcome(item.OutcomeName),
                        AbandonmentReasonCode = Code(item.ReasonCode), AbandonmentSecurityCommandId = item.SecurityCommandId, AbandonmentCheckedOn = now, AbandonmentCheckCount = 1,
                    });
                }
                else if (!RecordRegistrationAbandonmentCheck.IsTerminal(check.AbandonmentOutcomeName))
                {
                    check.AbandonmentOutcomeName = Outcome(item.OutcomeName);
                    check.AbandonmentReasonCode = Code(item.ReasonCode);
                    check.AbandonmentSecurityCommandId = item.SecurityCommandId;
                    check.AbandonmentCheckedOn = now;
                    check.AbandonmentCheckCount++;
                }
            }

            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        var cleaned = await CleanUpAsync(cancellationToken).ConfigureAwait(false);
        return new RegistrationAbandonmentSweepResult(candidates.Count, abandoned, refused, failures, cleaned);
    }

    /// <summary>
    /// The business cleanup of records the Authority answered abandoned (also after a crash between the answer and the cleanup): the active
    /// parent link is marked Removed (its list slot is free; the row is kept) and the audit event is recorded, once.
    /// <para>
    /// C16-AIR-12: a business check row marked abandoned is only a hint. Before any cleanup the record is nominated to the Authority again,
    /// and the business acts only on the Authority's own terminal answer with its command id (an already abandoned registration answers
    /// AlreadyAbandoned). A planted row the Authority does not confirm is closed without touching any link and without an abandonment audit
    /// event, so it can neither remove a live child link nor claim an abandonment the Authority never made.
    /// </para>
    /// </summary>
    private async Task<int> CleanUpAsync(CancellationToken cancellationToken)
    {
        List<(Guid TenantId, Guid FormRecordId)> hinted;
        await using (var read = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false))
        {
            hinted = (await read.GetPendingAbandonmentCleanupsAsync(options.RegistrationAbandonmentBatchSize, cancellationToken).ConfigureAwait(false)).Select(c => (c.TenantId, c.FormRecordId)).ToList();
        }

        if (hinted.Count == 0)
        {
            return 0;
        }

        var confirmed = new Dictionary<(Guid TenantId, Guid FormRecordId), AuthorityAbandonedRecordRegistration>();
        foreach (var tenant in hinted.GroupBy(c => c.TenantId))
        {
            try
            {
                var answer = await authority.AbandonRecordRegistrationsAsync(new AuthorityAbandonRecordRegistrationsRequest(tenant.Key, [.. tenant.Select(c => c.FormRecordId)]), cancellationToken).ConfigureAwait(false);
                var nominated = tenant.Select(c => c.FormRecordId).ToHashSet();
                foreach (var item in answer.Items.Where(i => nominated.Contains(i.FormRecordId)))
                {
                    confirmed[(tenant.Key, item.FormRecordId)] = item;
                }
            }
            catch (Exception ex) when (ex is AuthorityClientException or HttpRequestException or TimeoutException)
            {
                // Unconfirmed now: the cleanup waits for the next sweep (nothing is done on the business hint alone).
            }
        }

        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var pending = await scope.GetPendingAbandonmentCleanupsAsync(options.RegistrationAbandonmentBatchSize, cancellationToken).ConfigureAwait(false);
        var now = clock.GetUtcNow();
        var cleaned = 0;
        var changed = false;
        foreach (var check in pending)
        {
            if (!confirmed.TryGetValue((check.TenantId, check.FormRecordId), out var answer))
            {
                continue; // no Authority answer for it in this sweep
            }

            changed = true;
            check.BusinessCleanupCompletedOn = now;
            if (!RecordRegistrationAbandonmentCheck.IsTerminal(answer.OutcomeName) || answer.SecurityCommandId is null)
            {
                continue; // the Authority does not confirm the abandonment: no link change, no abandonment audit
            }

            var link = await scope.FindActiveChildLinkAsync(check.FormRecordId, cancellationToken).ConfigureAwait(false);
            if (link is not null && link.TenantId == check.TenantId)
            {
                link.LinkLifecycleState = "Removed";
                link.LinkRemovedOn = now;
                link.LinkRemovedByUserId = null;
            }

            scope.AddAuditEvent(new AuditEvent
            {
                AuditEventId = Guid.CreateVersion7(),
                TenantId = check.TenantId,
                EventOccurredOn = now,
                EventCategory = AuditCategories.Record,
                EventAction = AuditActions.RecordRegistrationAbandoned,
                EventOutcome = "Success",
                ActorType = "Service",
                FormRecordId = check.FormRecordId,
                TargetEntityType = "form_record",
                TargetEntityId = check.FormRecordId,
                CorrelationIdentifier = Guid.CreateVersion7(),
                EventDescription = "the Authority abandoned a record registration that never received accepted content",
                // The command and reason come from the Authority's confirming answer, never from the business check row.
                EventMetadataJson = JsonSerializer.Serialize(new { commandId = answer.SecurityCommandId, reasonCode = Code(answer.ReasonCode), childLinkRemoved = link is not null && link.TenantId == check.TenantId }, Json),
                EventSchemaVersion = 1,
            });
            cleaned++;
        }

        if (changed)
        {
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        return cleaned;
    }

    /// <summary>The Authority's outcome name when it is one of the three known values (else NotEligible: never treated as abandoned).</summary>
    private static string Outcome(string outcome) => outcome is AuthorityRecordRegistrationAbandonmentOutcomes.Abandoned or AuthorityRecordRegistrationAbandonmentOutcomes.AlreadyAbandoned
        ? outcome
        : AuthorityRecordRegistrationAbandonmentOutcomes.NotEligible;

    private static string Code(string? code) => code is { Length: > 0 and <= 64 } c && c.All(ch => ch is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_') ? c : "UNKNOWN";
}
