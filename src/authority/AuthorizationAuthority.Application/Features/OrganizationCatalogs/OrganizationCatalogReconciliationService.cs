using AuthorizationAuthority.Application.Common;
using AuthorizationAuthority.Application.Common.Ports;
using AuthorizationAuthority.Application.Features.Journal;
using AuthorizationAuthority.Application.Features.OperatorPlane;
using AuthorizationAuthority.Contracts.V1;
using AuthorizationAuthority.Domain.Features.OrganizationCatalogs;
using AuthorizationAuthority.Domain.Features.Organizations;
using EnterpriseForms.Integrity.Catalogs;

namespace AuthorizationAuthority.Application.Features.OrganizationCatalogs;

/// <summary>
/// Phase C14b (design §3.7, m13, AC-C14b-02 "reconciliation from the journal restores service"): the exit from RecoveryBlocked. An
/// operator-plane operation (operator credential only; the business workload and organization members have no route to it), on the
/// DR-C7-3 dual-control pattern of <see cref="SecurityAdministratorProvisioningService"/>:
/// <list type="bullet">
/// <item>Dry run: the exact head, its committed revision and digest, and the statement both approvers sign. Nothing changes.</item>
/// <item>Execution: two ES256 approvals of that statement from distinct registered approvers (<see cref="OperatorApprovalVerifier"/>;
/// unavailable outside Development/Testing until the privileged identity model exists — fail closed).</item>
/// <item>The Authority re-registers the head from its OWN stored committed body (the replayable body journalled when it was committed),
/// after recomputing its organization-catalog/v1 digest and requiring it to equal the head's committed digest. Business data is never
/// read. The result is a new Committed revision of a RECONCILIATION command (same body, same digest); the business rebuilds its rows
/// from that body, verifies them and finalizes it — or blocks it again when they still do not verify.</item>
/// <item>Single use and idempotent: the operation id is the command id; the same statement again returns the recorded outcome. Audited on
/// the organization audit stream (operator workload, approvers, assurance, statement digest, body) and alerted; refusals too.</item>
/// </list>
/// </summary>
public sealed class OrganizationCatalogReconciliationService(IAuthorityStore store, OperatorApprovalVerifier verifier, ISecurityAlertSink alerts, TimeProvider clock)
{
    public const string ReconciledEvent = "OrganizationCatalogHeadReconciled";
    public const string RefusedEvent = "OrganizationCatalogReconciliationRefused";
    private const int StatementVersion = 1;

    public async Task<OrganizationCatalogReconciliationResponse> ReconcileAsync(Guid organizationId, OrganizationCatalogReconciliationRequest request, string operatorName, Guid correlationId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Validate(organizationId, request, operatorName);
        await using var scope = await store.BeginScopeAsync(cancellationToken).ConfigureAwait(false);
        var state = (request.DryRun
                        ? await scope.ReadOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false)
                        : await scope.LockOrganizationAsync(organizationId, cancellationToken).ConfigureAwait(false))
                    ?? throw new AuthorityException(AuthorityErrorCodes.NotFound, 404, false, "organization is not registered with the Authority");

        var existing = await scope.OrganizationCatalogs.FindCommandAsync(request.OperationId, cancellationToken).ConfigureAwait(false);
        var head = (await scope.OrganizationCatalogs.GetHeadsAsync(state.OrganizationId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(h => h.CatalogTypeKey == request.CatalogTypeKey);
        if (existing is not null)
        {
            if (existing.OrganizationId != state.OrganizationId || existing.CommandKindName != OrganizationCatalogCommandKinds.Reconciliation)
            {
                throw new AuthorityException(AuthorityErrorCodes.IdempotencyConflict, 409, false, "the operation id is already used");
            }

            var recorded = await scope.OrganizationCatalogs.FindRevisionAsync(existing.OrganizationCatalogCommandId, request.CatalogTypeKey, cancellationToken).ConfigureAwait(false)
                           ?? throw new AuthorityException(AuthorityErrorCodes.IdempotencyConflict, 409, false, "the operation id was used for another head");
            var recordedStatement = new OrganizationCatalogReconciliationStatement(StatementVersion, request.OperationId, OrganizationCatalogReconciliationKinds.HeadReconciliation, state.OrganizationId, request.CatalogTypeKey,
                recorded.HeadRevision - 1, Convert.ToHexStringLower(recorded.PolicyDigest), await ReconciledFromAsync(scope, state.OrganizationId, request.CatalogTypeKey, recorded.HeadRevision - 1, cancellationToken).ConfigureAwait(false),
                request.Justification.Trim(), request.IncidentReference.Trim());
            var (recordedJson, recordedSha) = Seal(recordedStatement);
            if (!CanonicalJson.Digest(recordedJson).AsSpan().SequenceEqual(existing.CommandRequestDigest))
            {
                throw new AuthorityException(AuthorityErrorCodes.IdempotencyConflict, 409, false, "the operation id was already used for a different reconciliation");
            }

            return Response(request, state.OrganizationId, head, recordedStatement.HeadRevision, recordedStatement.CommittedPolicyDigestHex, recordedJson, recordedSha, true, null, recorded.HeadRevision, replayed: true, correlationId);
        }

        // The head and the Authority's own committed body (never business data).
        AuthorityException? refusal = null;
        OrganizationCatalogHeadRevision? committedBody = null;
        if (head is null)
        {
            refusal = new AuthorityException(OrganizationCatalogErrorCodes.HeadMissing, 409, false, "the organization has no head for this key");
        }
        else if (head.HeadStateName != OrganizationCatalogHeadStates.RecoveryBlocked)
        {
            refusal = new AuthorityException(OrganizationCatalogErrorCodes.HeadNotBlocked, 409, false, "only a RecoveryBlocked head is reconciled");
        }
        else
        {
            committedBody = await scope.OrganizationCatalogs.FindRevisionAsync(head.CommittedCatalogCommandId, head.CatalogTypeKey, cancellationToken).ConfigureAwait(false);
            if (committedBody is null || committedBody.HeadRevision != head.HeadRevision || !committedBody.PolicyDigest.AsSpan().SequenceEqual(head.CommittedPolicyDigest)
                || !OrganizationCatalogBodies.Digest(state.OrganizationId, OrganizationCatalogBodies.Parse(committedBody.PolicyBodyJson)).AsSpan().SequenceEqual(head.CommittedPolicyDigest))
            {
                refusal = new AuthorityException(OrganizationCatalogErrorCodes.JournalBodyMismatch, 409, false, "the Authority's committed body does not reproduce the head's committed digest");
                alerts.Raise(new SecurityAlert("OrganizationCatalogJournalBodyMismatch", "Critical", state.OrganizationId, request.OperationId, null, "catalogue head reconciliation refused: the stored committed body does not reproduce the head", correlationId));
            }
        }

        var statement = new OrganizationCatalogReconciliationStatement(StatementVersion, request.OperationId, OrganizationCatalogReconciliationKinds.HeadReconciliation, state.OrganizationId, request.CatalogTypeKey,
            head?.HeadRevision ?? 0, head is null ? string.Empty : Convert.ToHexStringLower(head.CommittedPolicyDigest), head?.CommittedCatalogCommandId ?? Guid.Empty, request.Justification.Trim(), request.IncidentReference.Trim());
        var (statementJson, statementSha256) = Seal(statement);
        if (request.DryRun)
        {
            return Response(request, state.OrganizationId, head, statement.HeadRevision, statement.CommittedPolicyDigestHex, statementJson, statementSha256, refusal is null, refusal?.ErrorCode, null, replayed: false, correlationId);
        }

        IReadOnlyList<VerifiedOperatorApproval> approvals;
        try
        {
            approvals = verifier.VerifyOrganizationOperation(request.Approvals, request.OperationId, OrganizationCatalogReconciliationKinds.HeadReconciliation, state.OrganizationId, statementSha256, clock.GetUtcNow());
            if (refusal is not null)
            {
                throw refusal;
            }
        }
        catch (AuthorityException ex)
        {
            AuditJournal.Append(scope, state, RefusedEvent, new
            {
                operation_id = request.OperationId,
                catalog_type_key = request.CatalogTypeKey,
                operator_workload = operatorName,
                rejection_reason = ex.ErrorCode,
                statement_sha256 = statementSha256,
                correlation_id = correlationId,
            }, clock);
            await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
            alerts.Raise(new SecurityAlert("OrganizationCatalogReconciliationRefused", "Warning", state.OrganizationId, request.OperationId, null, "catalogue head reconciliation refused: " + ex.ErrorCode, correlationId));
            throw;
        }

        var now = clock.GetUtcNow();
        var reconciledRevision = head!.HeadRevision + 1;
        var command = new OrganizationCatalogCommand
        {
            OrganizationCatalogCommandId = request.OperationId,
            OrganizationId = state.OrganizationId,
            CommandKindName = OrganizationCatalogCommandKinds.Reconciliation,
            CommandRequestDigest = CanonicalJson.Digest(statementJson),
            CommandStateName = OrganizationCatalogCommandStates.Committed,
            ValidatedHeadRevisionsJson = CanonicalJson.Serialize(new[] { new CatalogPolicyFenceEntry(head.CatalogTypeKey, head.HeadRevision) }),
            CommandReasonText = statement.Justification.Length <= 500 ? statement.Justification : statement.Justification[..500],
            CorrelationIdentifier = correlationId,
            CommandPreparedOn = now,
            CommandExpiresOn = now.Add(OrganizationCatalogService.PreparedLifetime),
            CommandCommittedOn = now,
        };
        scope.OrganizationCatalogs.AddCommand(command);
        scope.OrganizationCatalogs.AddRevision(new OrganizationCatalogHeadRevision
        {
            OrganizationCatalogHeadRevisionId = Guid.CreateVersion7(),
            OrganizationId = state.OrganizationId,
            CatalogTypeKey = head.CatalogTypeKey,
            HeadRevision = reconciledRevision,
            OrganizationCatalogCommandId = command.OrganizationCatalogCommandId,
            PolicyDigest = committedBody!.PolicyDigest,
            PolicyBodyJson = committedBody.PolicyBodyJson,
            DigestSchemeName = OrganizationCatalogDigestV1.SchemeName,
            RevisionCreatedOn = now,
        });
        var blockedCommandId = head.CommittedCatalogCommandId;
        head.PreviousPolicyDigest = head.CommittedPolicyDigest;
        head.HeadRevision = reconciledRevision;
        head.CommittedCatalogCommandId = command.OrganizationCatalogCommandId;
        head.PendingCatalogCommandId = command.OrganizationCatalogCommandId;
        head.HeadProvenanceName = OrganizationCatalogHeadProvenances.Command;
        head.HeadStateName = OrganizationCatalogHeadStates.Committed;
        head.HeadModifiedOn = now;
        AuditJournal.Append(scope, state, ReconciledEvent, new
        {
            operation_id = request.OperationId,
            organization_catalog_command_id = command.OrganizationCatalogCommandId,
            catalog_type_key = head.CatalogTypeKey,
            blocked_head_revision = statement.HeadRevision,
            reconciled_head_revision = reconciledRevision,
            reconciled_from_command_id = blockedCommandId,
            committed_policy_digest = statement.CommittedPolicyDigestHex,
            committed_body = OrganizationCatalogBodies.Normalize(OrganizationCatalogBodies.Parse(committedBody.PolicyBodyJson)),
            operator_workload = operatorName,
            approvers = approvals.Select(a => new { approver_id = a.ApproverId, approval_sha256 = a.ApprovalSha256 }),
            approval_assurance = verifier.Assurance,
            statement_sha256 = statementSha256,
            incident_reference = statement.IncidentReference,
            correlation_id = correlationId,
        }, clock);
        await scope.CommitAsync(cancellationToken).ConfigureAwait(false);
        alerts.Raise(new SecurityAlert("OrganizationCatalogHeadReconciled", "Critical", state.OrganizationId, request.OperationId, null, "a RecoveryBlocked catalogue head was re-registered from the Authority's committed body", correlationId));
        return Response(request, state.OrganizationId, head, statement.HeadRevision, statement.CommittedPolicyDigestHex, statementJson, statementSha256, true, null, reconciledRevision, replayed: false, correlationId);
    }

    /// <summary>
    /// For a replay: the command whose committed body was re-registered — the one command that reached Committed at the revision before
    /// the reconciled one (Prepared and Abandoned candidates of that number were never in force).
    /// </summary>
    private static async Task<Guid> ReconciledFromAsync(IAuthorityScope scope, Guid organizationId, string catalogTypeKey, long revision, CancellationToken cancellationToken)
    {
        foreach (var candidate in await scope.OrganizationCatalogs.GetRevisionsAsync(organizationId, catalogTypeKey, revision, cancellationToken).ConfigureAwait(false))
        {
            if (await scope.OrganizationCatalogs.FindCommandAsync(candidate.OrganizationCatalogCommandId, cancellationToken).ConfigureAwait(false) is { CommandStateName: not (OrganizationCatalogCommandStates.Prepared or OrganizationCatalogCommandStates.Abandoned) })
            {
                return candidate.OrganizationCatalogCommandId;
            }
        }

        return Guid.Empty;
    }

    private static (string Json, string Sha256) Seal(OrganizationCatalogReconciliationStatement statement)
    {
        var json = CanonicalJson.Serialize(statement);
        return (json, Convert.ToHexStringLower(CanonicalJson.Digest(json)));
    }

    private OrganizationCatalogReconciliationResponse Response(OrganizationCatalogReconciliationRequest request, Guid organizationId, OrganizationCatalogHead? head, long headRevision, string? digest, string json, string sha,
        bool eligible, string? refusal, long? reconciledRevision, bool replayed, Guid correlationId) =>
        new(request.DryRun, eligible, refusal, request.OperationId, OrganizationCatalogReconciliationKinds.HeadReconciliation, organizationId, request.CatalogTypeKey, head?.HeadStateName ?? OrganizationCatalogHeadStates.Missing, headRevision,
            digest, json, sha, verifier.Assurance, verifier.AssuranceMode, reconciledRevision, replayed, correlationId);

    private static void Validate(Guid organizationId, OrganizationCatalogReconciliationRequest request, string operatorName)
    {
        if (string.IsNullOrWhiteSpace(operatorName))
        {
            throw AuthorityException.Forbidden("the operator workload is not identified");
        }

        if (request.OperationId == Guid.Empty || request.ConfirmOrganizationId != organizationId || !OrganizationCatalogTypeKeys.IsKnown(request.CatalogTypeKey))
        {
            throw AuthorityException.Invalid("operation_id, confirm_organization_id (equal to the path) and a known catalog_type_key are required");
        }

        var justification = request.Justification?.Trim() ?? string.Empty;
        var incident = request.IncidentReference?.Trim() ?? string.Empty;
        if (justification.Length is < 10 or > 1000 || justification.Any(char.IsControl) || incident.Length is < 3 or > 100 || incident.Any(char.IsControl))
        {
            throw AuthorityException.Invalid("a justification of 10 to 1000 characters and an incident reference of 3 to 100 characters are required");
        }
    }
}
