using AuthorizationAuthority.Domain.Features.Organizations;
using AuthorizationAuthority.Domain.Features.PlatformOperators;
using Npgsql;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// BL-DOCSEC-01 DS-2a (C-255) on a disposable PostgreSQL 18 with the real Authority migrations and runtime grants (started by
/// <c>scripts/dev/sec-bl-01-wp4-pg-azurite-gate.ps1</c>): the offboarding destruction-authorization columns are shaped by their check
/// constraints and guarded by <c>trg_offboarding_case_disposition_evidence_update</c> and <c>trg_offboarding_approval_acknowledgement_update</c>.
/// The updates run as the Authority runtime role, so the refusals come from the constraints and triggers, not from missing grants. A case
/// inserted without the new columns (as an existing row reads after the migration) has no inventory, generation 0 and statement schema 1 on
/// its approvals. Synthetic data only; Development/Testing evidence.
/// </summary>
public sealed partial class JournalVerificationPostgresIntegrationTests
{
    private static async Task<string> OffboardingRefusalAsync(string sql, Guid org, Guid row)
    {
        var refused = await Assert.ThrowsAsync<PostgresException>(() => DocSecRuntimeSqlAsync(sql, org, row));
        return refused.SqlState + " " + refused.ConstraintName + " " + refused.MessageText;
    }

    /// <summary>A Revoked case (holds evaluated, access revoked) without any C-255 evidence, and a platform operator.</summary>
    private static async Task<(Guid Org, Guid Case, Guid Operator)> OffboardingCaseAsync()
    {
        var org = await DocSecOrganizationAsync();
        var caseId = Guid.CreateVersion7();
        var platformOperator = Guid.CreateVersion7();
        var owner = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        await using var context = AdminContext();
        var binding = new IdentityBinding
        {
            IdentityBindingId = Guid.CreateVersion7(), OrganizationId = org, AuthorityUserId = owner, IdentityIssuerUri = "https://issuer.test", IdentitySubjectIdentifier = owner.ToString("D"),
            IdentityBindingEnabled = true, IdentityCreatedOn = now,
        };
        context.Add(binding);
        context.Add(new PlatformOperator
        {
            PlatformOperatorId = platformOperator, OperatorIssuerUri = "https://operators.test", OperatorSubjectIdentifier = platformOperator.ToString("D"), OperatorDisplayName = "Synthetic operator",
            SyntheticApprovalKeyIdentifier = "synthetic-" + platformOperator.ToString("N"), SyntheticApprovalPublicKey = new byte[32], OperatorProvisionedOn = now, OperatorStatusChangedOn = now,
            OperatorStatusReasonText = "Synthetic DS-2a operator",
        });
        await context.SaveChangesAsync(Ct);
        context.Add(new OrganizationOffboardingCase
        {
            OrganizationOffboardingCaseId = caseId, OrganizationId = org, OffboardingStateName = OffboardingStates.Revoked, RequestedByAuthorityUserId = owner, RequestedByIdentityBindingId = binding.IdentityBindingId,
            OffboardingReasonText = "The organization is closing its account", RequestIdempotencyKey = "ds2a-" + caseId.ToString("N"), RequestDigestSha256 = new byte[32],
            ReceiptRecipientUserIdsJson = $"[\"{owner:D}\"]", OffboardingRequestedOn = now.AddHours(-5), OffboardingVerifiedOn = now.AddHours(-5), OffboardingApprovedOn = now.AddHours(-5),
            OffboardingFrozenOn = now.AddHours(-4), OffboardingExportedOn = now.AddHours(-3), ExportJobId = Guid.CreateVersion7(), ExportAuthorizationId = Guid.CreateVersion7(), ExportManifestSha256 = new byte[32],
            HoldsEvaluatedOn = now.AddHours(-2), LegalHoldDeterminationName = LegalHoldDeterminations.NoHoldsKnown, LegalHoldReferenceText = "LEGAL-2026-55",
            LegalHoldSnapshotDigestHex = new string('d', 64), LegalHoldSnapshotCount = 0, AccessRevokedOn = now.AddHours(-1),
        });
        await context.SaveChangesAsync(Ct);
        return (org, caseId, platformOperator);
    }

    [Fact]
    public async Task DS2aOffboardingDispositionEvidenceIsShapedAndGuardedByTheDatabase()
    {
        Require();
        var (org, caseId, platformOperator) = await OffboardingCaseAsync();
        const string Update = "UPDATE authority.organization_offboarding_cases SET case_row_revision = case_row_revision + 1, ";
        const string ByCase = " WHERE organization_offboarding_case_id = @row";
        await using (var connection = new NpgsqlConnection(Admin))
        {
            // An existing row reads as before C-255: no inventory, no evidence, generation 0.
            await connection.OpenAsync(Ct);
            await using var read = new NpgsqlCommand(
                "SELECT exclusion_inventory_json IS NULL AND disposition_evidence_sha256 IS NULL AND disposition_evidence_generation = 0 AND disposition_evidence_invalidated_generation IS NULL "
                + "FROM authority.organization_offboarding_cases WHERE organization_offboarding_case_id = @row", connection);
            read.Parameters.AddWithValue("row", caseId);
            Assert.True((bool)(await read.ExecuteScalarAsync(Ct))!);
        }

        // The verification preview is not changed after the freeze.
        Assert.Contains("after the freeze", await OffboardingRefusalAsync(Update + "verification_inventory_json = '{}', verification_inventory_sha256 = decode(repeat('01', 32), 'hex'), verification_inventory_computed_on = now()" + ByCase, org, caseId), StringComparison.Ordinal);

        // Shapes: the inventory columns together; the evidence columns together; a generation never without evidence.
        Assert.Contains("ck_offboarding_exclusion_inventory", await OffboardingRefusalAsync(Update + "exclusion_inventory_json = '{}'" + ByCase, org, caseId), StringComparison.Ordinal);
        Assert.Contains("ck_offboarding_disposition_evidence", await OffboardingRefusalAsync(Update + "disposition_evidence_generation = 1" + ByCase, org, caseId), StringComparison.Ordinal);

        // The pre-change authorization is invalidated at generation 0 (DISPOSITION_EVIDENCE_MISSING); an unknown code is refused.
        Assert.Contains("ck_offboarding_disposition_invalidation", await OffboardingRefusalAsync(Update + "disposition_evidence_invalidated_generation = 0, disposition_evidence_invalidated_on = now(), disposition_evidence_invalidation_code = 'ANYTHING'" + ByCase, org, caseId), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Update + "disposition_evidence_invalidated_generation = 0, disposition_evidence_invalidated_on = now(), disposition_evidence_invalidation_code = 'DISPOSITION_EVIDENCE_MISSING'" + ByCase, org, caseId));
        Assert.Contains("names the current disposition evidence generation", await OffboardingRefusalAsync(Update + "disposition_evidence_invalidation_code = 'DISPOSITION_EVIDENCE_MISMATCH'" + ByCase, org, caseId), StringComparison.Ordinal);

        // The binding inventory is bound once.
        const string Bind = "exclusion_inventory_json = '{\"inventory_kind\":\"Binding\"}', exclusion_inventory_sha256 = decode(repeat('02', 32), 'hex'), destruction_acknowledgement_required = TRUE, exclusion_inventory_bound_on = now()";
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Update + Bind + ByCase, org, caseId));
        Assert.Contains("write-once", await OffboardingRefusalAsync(Update + "exclusion_inventory_sha256 = decode(repeat('03', 32), 'hex')" + ByCase, org, caseId), StringComparison.Ordinal);
        Assert.Contains("write-once", await OffboardingRefusalAsync(Update + "destruction_acknowledgement_required = FALSE" + ByCase, org, caseId), StringComparison.Ordinal);

        // Generations advance one at a time, only after an invalidation; bound evidence is immutable.
        const string Evidence1 = "disposition_evidence_sha256 = decode(repeat('04', 32), 'hex'), disposition_evidence_bound_on = now(), disposition_authorized_on = now()";
        Assert.Contains("one generation at a time", await OffboardingRefusalAsync(Update + Evidence1 + ", disposition_evidence_generation = 2" + ByCase, org, caseId), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Update + Evidence1 + ", disposition_evidence_generation = 1" + ByCase, org, caseId));
        Assert.Contains("immutable", await OffboardingRefusalAsync(Update + "disposition_evidence_sha256 = decode(repeat('05', 32), 'hex')" + ByCase, org, caseId), StringComparison.Ordinal);
        Assert.Contains("one generation at a time", await OffboardingRefusalAsync(Update + "disposition_evidence_sha256 = decode(repeat('05', 32), 'hex'), disposition_evidence_generation = 2" + ByCase, org, caseId), StringComparison.Ordinal);
        Assert.Contains("never goes back", await OffboardingRefusalAsync(Update + "disposition_evidence_generation = 0" + ByCase, org, caseId), StringComparison.Ordinal);

        // An invalidation names the current generation and is never withdrawn; the next generation follows it.
        Assert.Contains("names the current disposition evidence generation", await OffboardingRefusalAsync(Update + "disposition_evidence_invalidated_generation = NULL, disposition_evidence_invalidated_on = NULL, disposition_evidence_invalidation_code = NULL" + ByCase, org, caseId), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Update + "disposition_evidence_invalidated_generation = 1, disposition_evidence_invalidated_on = now(), disposition_evidence_invalidation_code = 'LEGAL_HOLDS_REEVALUATED'" + ByCase, org, caseId));
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Update + "disposition_evidence_sha256 = decode(repeat('06', 32), 'hex'), disposition_evidence_bound_on = now(), disposition_evidence_generation = 2" + ByCase, org, caseId));

        // Approvals: an acknowledgement belongs to a current-schema AuthorizeDisposition approval bound to evidence, and never changes.
        var approval = Guid.CreateVersion7();
        string Insert(Guid id, string stage, int schema, bool acknowledged, bool bound) =>
            "INSERT INTO authority.organization_offboarding_approvals (organization_offboarding_approval_id, organization_offboarding_case_id, offboarding_stage_name, platform_operator_id, "
            + "approval_statement_sha256, approval_justification_text, approval_evidence_kind_name, approval_evidence_sha256, approval_evidence_identifier, approval_recorded_on, approval_state_name, "
            + "approval_statement_schema_version, destruction_acknowledged, acknowledged_exclusion_inventory_sha256, bound_disposition_evidence_sha256) VALUES ("
            + $"'{id:D}', @row, '{stage}', '{platformOperator:D}', decode(repeat('07', 32), 'hex'), 'Synthetic DS-2a approval for the gate', 'SyntheticDevelopmentJws', "
            + $"sha256(convert_to('{id:N}', 'UTF8')), '{id:N}', now(), 'Valid', {schema}, {(acknowledged ? "TRUE" : "FALSE")}, "
            + $"{(acknowledged ? "decode(repeat('02', 32), 'hex')" : "NULL")}, {(bound ? "decode(repeat('06', 32), 'hex')" : "NULL")})";
        Assert.Contains("ck_offboarding_approval_acknowledgement", await OffboardingRefusalAsync(Insert(Guid.CreateVersion7(), "AuthorizeDisposition", 1, true, true), org, caseId), StringComparison.Ordinal);
        Assert.Contains("ck_offboarding_approval_acknowledgement", await OffboardingRefusalAsync(Insert(Guid.CreateVersion7(), "Export", 2, true, true), org, caseId), StringComparison.Ordinal);
        Assert.Contains("ck_offboarding_approval_acknowledgement", await OffboardingRefusalAsync(Insert(Guid.CreateVersion7(), "AuthorizeDisposition", 2, true, false), org, caseId), StringComparison.Ordinal);
        Assert.Contains("ck_offboarding_approval_schema", await OffboardingRefusalAsync(Insert(Guid.CreateVersion7(), "AuthorizeDisposition", 3, false, false), org, caseId), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Insert(approval, "AuthorizeDisposition", 2, true, true), org, caseId));
        const string Approval = "UPDATE authority.organization_offboarding_approvals SET ";
        const string ByApproval = " WHERE organization_offboarding_approval_id = @row";
        Assert.Contains("immutable", await OffboardingRefusalAsync(Approval + "acknowledged_exclusion_inventory_sha256 = decode(repeat('08', 32), 'hex')" + ByApproval, org, approval), StringComparison.Ordinal);
        Assert.Contains("immutable", await OffboardingRefusalAsync(Approval + "bound_disposition_evidence_sha256 = decode(repeat('09', 32), 'hex')" + ByApproval, org, approval), StringComparison.Ordinal);
        Assert.Contains("immutable", await OffboardingRefusalAsync(Approval + "approval_statement_schema_version = 1" + ByApproval, org, approval), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Approval + "approval_state_name = 'Consumed'" + ByApproval, org, approval));

        // A second consumed AuthorizeDisposition approval of the same operator (a later generation) is allowed by the unique index.
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Insert(Guid.CreateVersion7(), "AuthorizeDisposition", 2, true, true), org, caseId));

        // The guard functions are not executable by PUBLIC and do not run with their owner's rights.
        await using (var connection = new NpgsqlConnection(Admin))
        {
            await connection.OpenAsync(Ct);
            await using var functions = new NpgsqlCommand(
                "SELECT count(*) FILTER (WHERE has_function_privilege('public', p.oid, 'EXECUTE') OR p.prosecdef), count(*) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace "
                + "WHERE n.nspname = 'authority' AND p.proname IN ('guard_offboarding_case_disposition_evidence_update', 'guard_offboarding_approval_acknowledgement_update', 'guard_offboarding_case_export_binding_update')", connection);
            await using var reader = await functions.ExecuteReaderAsync(Ct);
            Assert.True(await reader.ReadAsync(Ct));
            Assert.Equal((0L, 3L), (reader.GetInt64(0), reader.GetInt64(1)));
        }

        // The runtime role still cannot delete either row.
        Assert.StartsWith("42501", await OffboardingRefusalAsync("DELETE FROM authority.organization_offboarding_approvals WHERE organization_offboarding_approval_id = @row", org, approval), StringComparison.Ordinal);
        Assert.StartsWith("42501", await OffboardingRefusalAsync("DELETE FROM authority.organization_offboarding_cases" + ByCase, org, caseId), StringComparison.Ordinal);
    }
    [Fact]
    public async Task DS2aOffboardingExportBindingIsWriteOnceFromTheRuntimeRole()
    {
        Require();
        const string Update = "UPDATE authority.organization_offboarding_cases SET case_row_revision = case_row_revision + 1, ";
        const string ByCase = " WHERE organization_offboarding_case_id = @row";
        var (org, caseId, _) = await OffboardingCaseAsync(); // bound at Export: all three columns set
        foreach (var change in new[]
        {
            "export_job_id = '" + Guid.CreateVersion7().ToString("D") + "'",
            "export_authorization_id = '" + Guid.CreateVersion7().ToString("D") + "'",
            "export_manifest_sha256 = decode(repeat('0a', 32), 'hex')",
            "export_job_id = NULL", "export_authorization_id = NULL", "export_manifest_sha256 = NULL",
        })
            Assert.Contains("write-once", await OffboardingRefusalAsync(Update + change + ByCase, org, caseId), StringComparison.Ordinal);
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Update + "export_job_id = export_job_id" + ByCase, org, caseId)); // an unchanged value is not a change

        // The normal Export binding (NULL -> value, with the exported-on stamp) still works, and so does Cancel of an unexported case.
        var org2 = await DocSecOrganizationAsync();
        var bindable = Guid.CreateVersion7();
        var owner = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        await using (var context = AdminContext())
        {
            var binding = new IdentityBinding
            {
                IdentityBindingId = Guid.CreateVersion7(), OrganizationId = org2, AuthorityUserId = owner, IdentityIssuerUri = "https://issuer.test", IdentitySubjectIdentifier = owner.ToString("D"),
                IdentityBindingEnabled = true, IdentityCreatedOn = now,
            };
            context.Add(binding);
            context.Add(new OrganizationOffboardingCase
            {
                OrganizationOffboardingCaseId = bindable, OrganizationId = org2, OffboardingStateName = OffboardingStates.Frozen, RequestedByAuthorityUserId = owner, RequestedByIdentityBindingId = binding.IdentityBindingId,
                OffboardingReasonText = "The organization is closing its account", RequestIdempotencyKey = "ds2a-" + bindable.ToString("N"), RequestDigestSha256 = new byte[32],
                ReceiptRecipientUserIdsJson = $"[\"{owner:D}\"]", OffboardingRequestedOn = now.AddHours(-5), OffboardingVerifiedOn = now.AddHours(-5), OffboardingApprovedOn = now.AddHours(-5), OffboardingFrozenOn = now.AddHours(-4),
            });
            await context.SaveChangesAsync(Ct);
        }
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Update + "offboarding_state_name = 'Exported', offboarding_exported_on = now(), export_job_id = '" + Guid.CreateVersion7().ToString("D") + "', export_authorization_id = '" + Guid.CreateVersion7().ToString("D")
            + "', export_manifest_sha256 = decode(repeat('0b', 32), 'hex')" + ByCase, org2, bindable));
        Assert.Contains("write-once", await OffboardingRefusalAsync(Update + "export_manifest_sha256 = NULL" + ByCase, org2, bindable));

        // Cancel of the exported case leaves its binding untouched and is allowed.
        Assert.Equal(1, await DocSecRuntimeSqlAsync(Update + "offboarding_state_name = 'Cancelled', case_closed_on = now(), case_closure_reason_name = 'CancelledByOperator'" + ByCase, org2, bindable));
    }
}
