using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC17OffboardingDispositionVerification : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "disposition_verification_json",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "legal_hold_snapshot_count",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "legal_hold_snapshot_digest_hex",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_offboarding_hold_snapshot",
                schema: "authority",
                table: "organization_offboarding_cases",
                sql: "(legal_hold_snapshot_digest_hex IS NULL OR legal_hold_snapshot_digest_hex ~ '^[0-9a-f]{64}$') AND (legal_hold_snapshot_count IS NULL OR legal_hold_snapshot_count >= 0)");

            // C17-M5: the hold snapshot columns are written once (at EvaluateHolds); C17-M3: the verification is recorded with the accepted
            // report and never changed after it. Holds are never released while the organization is fenced.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION authority.guard_organization_offboarding_case_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.organization_offboarding_case_id IS DISTINCT FROM OLD.organization_offboarding_case_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.requested_by_authority_user_id IS DISTINCT FROM OLD.requested_by_authority_user_id
                       OR NEW.requested_by_identity_binding_id IS DISTINCT FROM OLD.requested_by_identity_binding_id
                       OR NEW.offboarding_reason_text IS DISTINCT FROM OLD.offboarding_reason_text
                       OR NEW.request_idempotency_key IS DISTINCT FROM OLD.request_idempotency_key
                       OR NEW.request_digest_sha256 IS DISTINCT FROM OLD.request_digest_sha256
                       OR NEW.offboarding_requested_on IS DISTINCT FROM OLD.offboarding_requested_on
                       OR (NEW.receipt_recipient_user_ids_json IS DISTINCT FROM OLD.receipt_recipient_user_ids_json
                           AND NOT (OLD.access_revoked_on IS NULL AND NEW.access_revoked_on IS NOT NULL)) THEN
                        RAISE EXCEPTION 'C17: an offboarding case keeps its identity and request' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.offboarding_state_name IN ('Completed','Withdrawn','Cancelled') THEN
                        RAISE EXCEPTION 'C17: a closed offboarding case is final' USING ERRCODE = 'check_violation';
                    END IF;
                    IF (OLD.offboarding_verified_on IS NOT NULL AND NEW.offboarding_verified_on IS DISTINCT FROM OLD.offboarding_verified_on)
                       OR (OLD.offboarding_approved_on IS NOT NULL AND NEW.offboarding_approved_on IS DISTINCT FROM OLD.offboarding_approved_on)
                       OR (OLD.offboarding_frozen_on IS NOT NULL AND NEW.offboarding_frozen_on IS DISTINCT FROM OLD.offboarding_frozen_on)
                       OR (OLD.offboarding_exported_on IS NOT NULL AND NEW.offboarding_exported_on IS DISTINCT FROM OLD.offboarding_exported_on)
                       OR (OLD.holds_evaluated_on IS NOT NULL AND NEW.holds_evaluated_on IS DISTINCT FROM OLD.holds_evaluated_on)
                       OR (OLD.access_revoked_on IS NOT NULL AND NEW.access_revoked_on IS DISTINCT FROM OLD.access_revoked_on)
                       OR (OLD.revocation_security_command_id IS NOT NULL AND NEW.revocation_security_command_id IS DISTINCT FROM OLD.revocation_security_command_id)
                       OR (OLD.disposition_authorized_on IS NOT NULL AND NEW.disposition_authorized_on IS DISTINCT FROM OLD.disposition_authorized_on)
                       OR (OLD.disposition_report_json IS NOT NULL AND NEW.disposition_report_json IS DISTINCT FROM OLD.disposition_report_json)
                       OR (OLD.receipt_sha256 IS NOT NULL AND NEW.receipt_sha256 IS DISTINCT FROM OLD.receipt_sha256)
                       OR (OLD.legal_hold_snapshot_digest_hex IS NOT NULL AND NEW.legal_hold_snapshot_digest_hex IS DISTINCT FROM OLD.legal_hold_snapshot_digest_hex)
                       OR (OLD.legal_hold_snapshot_count IS NOT NULL AND NEW.legal_hold_snapshot_count IS DISTINCT FROM OLD.legal_hold_snapshot_count)
                       OR (OLD.disposition_report_json IS NOT NULL AND NEW.disposition_verification_json IS DISTINCT FROM OLD.disposition_verification_json) THEN
                        RAISE EXCEPTION 'C17: offboarding stages are written once and never reopened' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.offboarding_state_name IS DISTINCT FROM OLD.offboarding_state_name AND NOT (
                           (OLD.offboarding_state_name, NEW.offboarding_state_name) IN (('Requested','Verified'), ('Verified','Approved'), ('Approved','Frozen'), ('Frozen','Exported'),
                               ('Exported','HoldsEvaluated'), ('HoldsEvaluated','Revoked'), ('Revoked','Disposed'), ('Revoked','Retained'), ('Disposed','Completed'), ('Retained','Completed'))
                        OR (NEW.offboarding_state_name IN ('Paused','Failed') AND OLD.offboarding_state_name NOT IN ('Failed'))
                        OR (OLD.offboarding_state_name IN ('Paused','Failed') AND NEW.offboarding_state_name = OLD.interrupted_state_name)
                        OR (NEW.offboarding_state_name = 'Withdrawn' AND OLD.offboarding_frozen_on IS NULL)
                        OR (NEW.offboarding_state_name = 'Cancelled' AND OLD.access_revoked_on IS NULL)) THEN
                        RAISE EXCEPTION 'C17: offboarding state transition % -> % is not allowed', OLD.offboarding_state_name, NEW.offboarding_state_name USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.holds_evaluated_on IS NOT NULL AND OLD.holds_evaluated_on IS NULL AND NEW.legal_hold_snapshot_digest_hex IS NULL THEN
                        RAISE EXCEPTION 'C17: holds are evaluated against an Authority hold snapshot' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.disposition_report_json IS NOT NULL AND OLD.disposition_report_json IS NULL AND NEW.disposition_verification_json IS NULL THEN
                        RAISE EXCEPTION 'C17: a disposition report is accepted only with the Authority verification' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.case_row_revision <= OLD.case_row_revision THEN
                        RAISE EXCEPTION 'C17: an offboarding case change advances its row revision' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;

                -- C17-M5: while an offboarding case holds the organization's write fence no legal hold is released (the case bound its hold
                -- snapshot at EvaluateHolds). Placing a hold stays possible; the changed snapshot then fails the disposition closed.
                CREATE FUNCTION authority.guard_retention_legal_hold_release_fence() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF OLD.hold_status_name = 'Active' AND NEW.hold_status_name = 'Released' AND EXISTS (
                           SELECT 1 FROM authority.organization_authorization_states s
                           WHERE s.organization_id = NEW.organization_id AND s.organization_write_fence_enabled) THEN
                        RAISE EXCEPTION 'C17: no legal hold is released while the organization is being offboarded' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                REVOKE ALL ON FUNCTION authority.guard_retention_legal_hold_release_fence() FROM PUBLIC;
                CREATE TRIGGER trg_retention_legal_hold_release_fence
                    BEFORE UPDATE ON authority.retention_legal_holds
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_retention_legal_hold_release_fence();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS trg_retention_legal_hold_release_fence ON authority.retention_legal_holds;
                DROP FUNCTION IF EXISTS authority.guard_retention_legal_hold_release_fence();
                CREATE OR REPLACE FUNCTION authority.guard_organization_offboarding_case_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.organization_offboarding_case_id IS DISTINCT FROM OLD.organization_offboarding_case_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.requested_by_authority_user_id IS DISTINCT FROM OLD.requested_by_authority_user_id
                       OR NEW.requested_by_identity_binding_id IS DISTINCT FROM OLD.requested_by_identity_binding_id
                       OR NEW.offboarding_reason_text IS DISTINCT FROM OLD.offboarding_reason_text
                       OR NEW.request_idempotency_key IS DISTINCT FROM OLD.request_idempotency_key
                       OR NEW.request_digest_sha256 IS DISTINCT FROM OLD.request_digest_sha256
                       OR NEW.offboarding_requested_on IS DISTINCT FROM OLD.offboarding_requested_on
                       OR (NEW.receipt_recipient_user_ids_json IS DISTINCT FROM OLD.receipt_recipient_user_ids_json
                           AND NOT (OLD.access_revoked_on IS NULL AND NEW.access_revoked_on IS NOT NULL)) THEN
                        RAISE EXCEPTION 'C17: an offboarding case keeps its identity and request' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.offboarding_state_name IN ('Completed','Withdrawn','Cancelled') THEN
                        RAISE EXCEPTION 'C17: a closed offboarding case is final' USING ERRCODE = 'check_violation';
                    END IF;
                    IF (OLD.offboarding_verified_on IS NOT NULL AND NEW.offboarding_verified_on IS DISTINCT FROM OLD.offboarding_verified_on)
                       OR (OLD.offboarding_approved_on IS NOT NULL AND NEW.offboarding_approved_on IS DISTINCT FROM OLD.offboarding_approved_on)
                       OR (OLD.offboarding_frozen_on IS NOT NULL AND NEW.offboarding_frozen_on IS DISTINCT FROM OLD.offboarding_frozen_on)
                       OR (OLD.offboarding_exported_on IS NOT NULL AND NEW.offboarding_exported_on IS DISTINCT FROM OLD.offboarding_exported_on)
                       OR (OLD.holds_evaluated_on IS NOT NULL AND NEW.holds_evaluated_on IS DISTINCT FROM OLD.holds_evaluated_on)
                       OR (OLD.access_revoked_on IS NOT NULL AND NEW.access_revoked_on IS DISTINCT FROM OLD.access_revoked_on)
                       OR (OLD.revocation_security_command_id IS NOT NULL AND NEW.revocation_security_command_id IS DISTINCT FROM OLD.revocation_security_command_id)
                       OR (OLD.disposition_authorized_on IS NOT NULL AND NEW.disposition_authorized_on IS DISTINCT FROM OLD.disposition_authorized_on)
                       OR (OLD.disposition_report_json IS NOT NULL AND NEW.disposition_report_json IS DISTINCT FROM OLD.disposition_report_json)
                       OR (OLD.receipt_sha256 IS NOT NULL AND NEW.receipt_sha256 IS DISTINCT FROM OLD.receipt_sha256) THEN
                        RAISE EXCEPTION 'C17: offboarding stages are written once and never reopened' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.offboarding_state_name IS DISTINCT FROM OLD.offboarding_state_name AND NOT (
                           (OLD.offboarding_state_name, NEW.offboarding_state_name) IN (('Requested','Verified'), ('Verified','Approved'), ('Approved','Frozen'), ('Frozen','Exported'),
                               ('Exported','HoldsEvaluated'), ('HoldsEvaluated','Revoked'), ('Revoked','Disposed'), ('Revoked','Retained'), ('Disposed','Completed'), ('Retained','Completed'))
                        OR (NEW.offboarding_state_name IN ('Paused','Failed') AND OLD.offboarding_state_name NOT IN ('Failed'))
                        OR (OLD.offboarding_state_name IN ('Paused','Failed') AND NEW.offboarding_state_name = OLD.interrupted_state_name)
                        OR (NEW.offboarding_state_name = 'Withdrawn' AND OLD.offboarding_frozen_on IS NULL)
                        OR (NEW.offboarding_state_name = 'Cancelled' AND OLD.access_revoked_on IS NULL)) THEN
                        RAISE EXCEPTION 'C17: offboarding state transition % -> % is not allowed', OLD.offboarding_state_name, NEW.offboarding_state_name USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.case_row_revision <= OLD.case_row_revision THEN
                        RAISE EXCEPTION 'C17: an offboarding case change advances its row revision' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_offboarding_hold_snapshot",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "disposition_verification_json",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "legal_hold_snapshot_count",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "legal_hold_snapshot_digest_hex",
                schema: "authority",
                table: "organization_offboarding_cases");
        }
    }
}
