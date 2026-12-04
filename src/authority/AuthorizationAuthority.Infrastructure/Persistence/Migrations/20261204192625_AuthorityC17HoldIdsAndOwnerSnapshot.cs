using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC17HoldIdsAndOwnerSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "legal_hold_snapshot_hold_ids_json",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_record_owners_json",
                schema: "authority",
                table: "import_identity_mapping_approvals",
                type: "jsonb",
                nullable: false,
                defaultValue: "{}");

            // C17 re-review 2 N-4: a target approval lies between the request and the database clock (a little skew allowed) as well as
            // before the expiry, so the runtime cannot backdate one after expiry. N-1: the bound hold ids change only with a re-evaluation.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION authority.guard_data_governance_grant_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'C17: a data-governance grant is never deleted' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.data_governance_grant_id IS DISTINCT FROM OLD.data_governance_grant_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.export_intent_name IS DISTINCT FROM OLD.export_intent_name
                       OR NEW.grant_scope_kind_name IS DISTINCT FROM OLD.grant_scope_kind_name
                       OR NEW.scope_form_definition_id IS DISTINCT FROM OLD.scope_form_definition_id
                       OR NEW.target_organization_id IS DISTINCT FROM OLD.target_organization_id
                       OR NEW.record_history_included IS DISTINCT FROM OLD.record_history_included
                       OR NEW.grant_request_reason IS DISTINCT FROM OLD.grant_request_reason
                       OR NEW.requested_by_user_id IS DISTINCT FROM OLD.requested_by_user_id
                       OR NEW.grant_requested_on IS DISTINCT FROM OLD.grant_requested_on
                       OR NEW.grant_expires_on IS DISTINCT FROM OLD.grant_expires_on THEN
                        RAISE EXCEPTION 'C17: a data-governance grant keeps its identity, scope and expiry' USING ERRCODE = 'check_violation';
                    END IF;
                    IF (OLD.approved_by_user_id IS NOT NULL AND NEW.approved_by_user_id IS DISTINCT FROM OLD.approved_by_user_id)
                       OR (OLD.grant_decided_on IS NOT NULL AND NEW.grant_decided_on IS DISTINCT FROM OLD.grant_decided_on)
                       OR (OLD.target_approved_by_user_id IS NOT NULL AND NEW.target_approved_by_user_id IS DISTINCT FROM OLD.target_approved_by_user_id)
                       OR (OLD.target_approved_on IS NOT NULL AND NEW.target_approved_on IS DISTINCT FROM OLD.target_approved_on)
                       OR (OLD.executed_export_authorization_id IS NOT NULL AND NEW.executed_export_authorization_id IS DISTINCT FROM OLD.executed_export_authorization_id)
                       OR (OLD.executed_export_job_id IS NOT NULL AND NEW.executed_export_job_id IS DISTINCT FROM OLD.executed_export_job_id)
                       OR (OLD.grant_executed_on IS NOT NULL AND NEW.grant_executed_on IS DISTINCT FROM OLD.grant_executed_on)
                       OR (OLD.grant_revoked_on IS NOT NULL AND NEW.grant_revoked_on IS DISTINCT FROM OLD.grant_revoked_on)
                       OR (OLD.grant_revoked_by_user_id IS NOT NULL AND NEW.grant_revoked_by_user_id IS DISTINCT FROM OLD.grant_revoked_by_user_id)
                       OR (OLD.grant_revocation_reason_code IS NOT NULL AND NEW.grant_revocation_reason_code IS DISTINCT FROM OLD.grant_revocation_reason_code) THEN
                        RAISE EXCEPTION 'C17: decision, target approval, execution and revocation of a grant are written once' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.grant_status_name IS DISTINCT FROM OLD.grant_status_name AND (OLD.grant_status_name, NEW.grant_status_name) NOT IN (
                           ('Requested','Approved'), ('Requested','Rejected'), ('Requested','Withdrawn'),
                           ('Approved','Executed'), ('Approved','Withdrawn'), ('Approved','Revoked'), ('Executed','Revoked')) THEN
                        RAISE EXCEPTION 'C17: data-governance grant transition % -> % is not allowed', OLD.grant_status_name, NEW.grant_status_name USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.target_approved_by_user_id IS NULL AND NEW.target_approved_by_user_id IS NOT NULL
                       AND (OLD.grant_status_name NOT IN ('Requested','Approved') OR NEW.target_approved_on IS NULL OR NEW.target_approved_on >= OLD.grant_expires_on
                            OR NEW.target_approved_on < OLD.grant_requested_on OR NEW.target_approved_on > statement_timestamp() + interval '5 minutes') THEN
                        RAISE EXCEPTION 'C17: a target approval is given only to an open, unexpired grant' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.grant_revision <= OLD.grant_revision THEN
                        RAISE EXCEPTION 'C17: a grant change advances its revision' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;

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
                       OR (OLD.legal_hold_snapshot_digest_hex IS NOT NULL AND NEW.legal_hold_snapshot_digest_hex IS DISTINCT FROM OLD.legal_hold_snapshot_digest_hex
                           AND NEW.legal_holds_reevaluated_on IS NOT DISTINCT FROM OLD.legal_holds_reevaluated_on)
                       OR (OLD.legal_hold_snapshot_count IS NOT NULL AND NEW.legal_hold_snapshot_count IS DISTINCT FROM OLD.legal_hold_snapshot_count
                           AND NEW.legal_holds_reevaluated_on IS NOT DISTINCT FROM OLD.legal_holds_reevaluated_on)
                       OR (OLD.legal_holds_reevaluated_on IS NOT NULL AND (NEW.legal_holds_reevaluated_on IS NULL OR NEW.legal_holds_reevaluated_on < OLD.legal_holds_reevaluated_on))
                       OR (OLD.legal_hold_snapshot_hold_ids_json IS NOT NULL AND NEW.legal_hold_snapshot_hold_ids_json IS DISTINCT FROM OLD.legal_hold_snapshot_hold_ids_json
                           AND NEW.legal_holds_reevaluated_on IS NOT DISTINCT FROM OLD.legal_holds_reevaluated_on)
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
                    IF NEW.legal_holds_reevaluated_on IS DISTINCT FROM OLD.legal_holds_reevaluated_on
                       AND (OLD.disposition_report_json IS NOT NULL OR OLD.offboarding_state_name NOT IN ('HoldsEvaluated','Revoked')
                            OR NEW.offboarding_state_name IS DISTINCT FROM OLD.offboarding_state_name) THEN
                        RAISE EXCEPTION 'C17: holds are re-evaluated only at HoldsEvaluated or Revoked, before the disposition report' USING ERRCODE = 'check_violation';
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
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION authority.guard_data_governance_grant_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        RAISE EXCEPTION 'C17: a data-governance grant is never deleted' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.data_governance_grant_id IS DISTINCT FROM OLD.data_governance_grant_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.export_intent_name IS DISTINCT FROM OLD.export_intent_name
                       OR NEW.grant_scope_kind_name IS DISTINCT FROM OLD.grant_scope_kind_name
                       OR NEW.scope_form_definition_id IS DISTINCT FROM OLD.scope_form_definition_id
                       OR NEW.target_organization_id IS DISTINCT FROM OLD.target_organization_id
                       OR NEW.record_history_included IS DISTINCT FROM OLD.record_history_included
                       OR NEW.grant_request_reason IS DISTINCT FROM OLD.grant_request_reason
                       OR NEW.requested_by_user_id IS DISTINCT FROM OLD.requested_by_user_id
                       OR NEW.grant_requested_on IS DISTINCT FROM OLD.grant_requested_on
                       OR NEW.grant_expires_on IS DISTINCT FROM OLD.grant_expires_on THEN
                        RAISE EXCEPTION 'C17: a data-governance grant keeps its identity, scope and expiry' USING ERRCODE = 'check_violation';
                    END IF;
                    IF (OLD.approved_by_user_id IS NOT NULL AND NEW.approved_by_user_id IS DISTINCT FROM OLD.approved_by_user_id)
                       OR (OLD.grant_decided_on IS NOT NULL AND NEW.grant_decided_on IS DISTINCT FROM OLD.grant_decided_on)
                       OR (OLD.target_approved_by_user_id IS NOT NULL AND NEW.target_approved_by_user_id IS DISTINCT FROM OLD.target_approved_by_user_id)
                       OR (OLD.target_approved_on IS NOT NULL AND NEW.target_approved_on IS DISTINCT FROM OLD.target_approved_on)
                       OR (OLD.executed_export_authorization_id IS NOT NULL AND NEW.executed_export_authorization_id IS DISTINCT FROM OLD.executed_export_authorization_id)
                       OR (OLD.executed_export_job_id IS NOT NULL AND NEW.executed_export_job_id IS DISTINCT FROM OLD.executed_export_job_id)
                       OR (OLD.grant_executed_on IS NOT NULL AND NEW.grant_executed_on IS DISTINCT FROM OLD.grant_executed_on)
                       OR (OLD.grant_revoked_on IS NOT NULL AND NEW.grant_revoked_on IS DISTINCT FROM OLD.grant_revoked_on)
                       OR (OLD.grant_revoked_by_user_id IS NOT NULL AND NEW.grant_revoked_by_user_id IS DISTINCT FROM OLD.grant_revoked_by_user_id)
                       OR (OLD.grant_revocation_reason_code IS NOT NULL AND NEW.grant_revocation_reason_code IS DISTINCT FROM OLD.grant_revocation_reason_code) THEN
                        RAISE EXCEPTION 'C17: decision, target approval, execution and revocation of a grant are written once' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.grant_status_name IS DISTINCT FROM OLD.grant_status_name AND (OLD.grant_status_name, NEW.grant_status_name) NOT IN (
                           ('Requested','Approved'), ('Requested','Rejected'), ('Requested','Withdrawn'),
                           ('Approved','Executed'), ('Approved','Withdrawn'), ('Approved','Revoked'), ('Executed','Revoked')) THEN
                        RAISE EXCEPTION 'C17: data-governance grant transition % -> % is not allowed', OLD.grant_status_name, NEW.grant_status_name USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.target_approved_by_user_id IS NULL AND NEW.target_approved_by_user_id IS NOT NULL
                       AND (OLD.grant_status_name NOT IN ('Requested','Approved') OR NEW.target_approved_on IS NULL OR NEW.target_approved_on >= OLD.grant_expires_on) THEN
                        RAISE EXCEPTION 'C17: a target approval is given only to an open, unexpired grant' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.grant_revision <= OLD.grant_revision THEN
                        RAISE EXCEPTION 'C17: a grant change advances its revision' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;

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
                       OR (OLD.legal_hold_snapshot_digest_hex IS NOT NULL AND NEW.legal_hold_snapshot_digest_hex IS DISTINCT FROM OLD.legal_hold_snapshot_digest_hex
                           AND NEW.legal_holds_reevaluated_on IS NOT DISTINCT FROM OLD.legal_holds_reevaluated_on)
                       OR (OLD.legal_hold_snapshot_count IS NOT NULL AND NEW.legal_hold_snapshot_count IS DISTINCT FROM OLD.legal_hold_snapshot_count
                           AND NEW.legal_holds_reevaluated_on IS NOT DISTINCT FROM OLD.legal_holds_reevaluated_on)
                       OR (OLD.legal_holds_reevaluated_on IS NOT NULL AND (NEW.legal_holds_reevaluated_on IS NULL OR NEW.legal_holds_reevaluated_on < OLD.legal_holds_reevaluated_on))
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
                    IF NEW.legal_holds_reevaluated_on IS DISTINCT FROM OLD.legal_holds_reevaluated_on
                       AND (OLD.disposition_report_json IS NOT NULL OR OLD.offboarding_state_name NOT IN ('HoldsEvaluated','Revoked')
                            OR NEW.offboarding_state_name IS DISTINCT FROM OLD.offboarding_state_name) THEN
                        RAISE EXCEPTION 'C17: holds are re-evaluated only at HoldsEvaluated or Revoked, before the disposition report' USING ERRCODE = 'check_violation';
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
                """);

            migrationBuilder.DropColumn(
                name: "legal_hold_snapshot_hold_ids_json",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "source_record_owners_json",
                schema: "authority",
                table: "import_identity_mapping_approvals");
        }
    }
}
