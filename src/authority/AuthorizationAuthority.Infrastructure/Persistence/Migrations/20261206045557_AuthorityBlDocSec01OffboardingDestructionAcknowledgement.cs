using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityBlDocSec01OffboardingDestructionAcknowledgement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "uq_offboarding_approval_operator_stage",
                schema: "authority",
                table: "organization_offboarding_approvals");

            migrationBuilder.AddColumn<bool>(
                name: "destruction_acknowledgement_required",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "disposition_evidence_bound_on",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "disposition_evidence_generation",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "disposition_evidence_invalidated_generation",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "disposition_evidence_invalidated_on",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "disposition_evidence_invalidation_code",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "character varying(80)",
                maxLength: 80,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "disposition_evidence_sha256",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "exclusion_inventory_bound_on",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "exclusion_inventory_json",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "exclusion_inventory_sha256",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "verification_inventory_computed_on",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "verification_inventory_json",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "verification_inventory_sha256",
                schema: "authority",
                table: "organization_offboarding_cases",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "acknowledged_exclusion_inventory_sha256",
                schema: "authority",
                table: "organization_offboarding_approvals",
                type: "bytea",
                nullable: true);

            // BL-DOCSEC-01 DS-2a (C-255): existing approvals are statement schema 1 (given before C-255); nothing is rewritten. A schema-1
            // approval never counts again: the service invalidates open ones and never accepts a consumed one as a disposition authorization.
            migrationBuilder.AddColumn<int>(
                name: "approval_statement_schema_version",
                schema: "authority",
                table: "organization_offboarding_approvals",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<byte[]>(
                name: "bound_disposition_evidence_sha256",
                schema: "authority",
                table: "organization_offboarding_approvals",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "destruction_acknowledged",
                schema: "authority",
                table: "organization_offboarding_approvals",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "ck_offboarding_disposition_evidence",
                schema: "authority",
                table: "organization_offboarding_cases",
                sql: "disposition_evidence_generation >= 0 AND (disposition_evidence_sha256 IS NULL) = (disposition_evidence_generation = 0) AND (disposition_evidence_sha256 IS NULL) = (disposition_evidence_bound_on IS NULL) AND (disposition_evidence_sha256 IS NULL OR (octet_length(disposition_evidence_sha256) = 32 AND exclusion_inventory_sha256 IS NOT NULL AND disposition_authorized_on IS NOT NULL))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_offboarding_disposition_invalidation",
                schema: "authority",
                table: "organization_offboarding_cases",
                sql: "(disposition_evidence_invalidated_generation IS NULL) = (disposition_evidence_invalidated_on IS NULL) AND (disposition_evidence_invalidated_generation IS NULL) = (disposition_evidence_invalidation_code IS NULL) AND (disposition_evidence_invalidated_generation IS NULL OR disposition_evidence_invalidated_generation BETWEEN 0 AND disposition_evidence_generation) AND (disposition_evidence_invalidation_code IS NULL OR disposition_evidence_invalidation_code IN ('LEGAL_HOLDS_REEVALUATED','DISPOSITION_EVIDENCE_MISSING','DISPOSITION_EVIDENCE_MISMATCH'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_offboarding_exclusion_inventory",
                schema: "authority",
                table: "organization_offboarding_cases",
                sql: "(exclusion_inventory_json IS NULL) = (exclusion_inventory_sha256 IS NULL) AND (exclusion_inventory_json IS NULL) = (destruction_acknowledgement_required IS NULL) AND (exclusion_inventory_json IS NULL) = (exclusion_inventory_bound_on IS NULL) AND (exclusion_inventory_sha256 IS NULL OR octet_length(exclusion_inventory_sha256) = 32)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_offboarding_verification_inventory",
                schema: "authority",
                table: "organization_offboarding_cases",
                sql: "(verification_inventory_json IS NULL) = (verification_inventory_sha256 IS NULL) AND (verification_inventory_json IS NULL) = (verification_inventory_computed_on IS NULL) AND (verification_inventory_sha256 IS NULL OR octet_length(verification_inventory_sha256) = 32)");

            migrationBuilder.CreateIndex(
                name: "uq_offboarding_approval_operator_stage",
                schema: "authority",
                table: "organization_offboarding_approvals",
                columns: new[] { "organization_offboarding_case_id", "offboarding_stage_name", "platform_operator_id" },
                unique: true,
                filter: "approval_state_name = 'Valid' OR (approval_state_name = 'Consumed' AND offboarding_stage_name NOT IN ('ReevaluateHolds','AuthorizeDisposition'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_offboarding_approval_acknowledgement",
                schema: "authority",
                table: "organization_offboarding_approvals",
                sql: "destruction_acknowledged = (acknowledged_exclusion_inventory_sha256 IS NOT NULL) AND (acknowledged_exclusion_inventory_sha256 IS NULL OR octet_length(acknowledged_exclusion_inventory_sha256) = 32) AND (bound_disposition_evidence_sha256 IS NULL OR octet_length(bound_disposition_evidence_sha256) = 32) AND ((NOT destruction_acknowledged AND bound_disposition_evidence_sha256 IS NULL) OR (offboarding_stage_name = 'AuthorizeDisposition' AND approval_statement_schema_version = 2)) AND (destruction_acknowledged IS FALSE OR bound_disposition_evidence_sha256 IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_offboarding_approval_schema",
                schema: "authority",
                table: "organization_offboarding_approvals",
                sql: "approval_statement_schema_version IN (1, 2)");

            // BL-DOCSEC-01 DS-2a (C-255): the verification preview changes only before the freeze; the binding exclusion inventory is write-once;
            // the disposition evidence advances one generation at a time, only from no evidence or an invalidated generation, and only before the
            // disposition report; an invalidation names the current generation and is never withdrawn. Approvals' acknowledgement and evidence
            // binding are immutable. Existing cases keep their rows unchanged (no evidence: the Authority treats their authorization as
            // requiring a fresh, acknowledged AuthorizeDisposition).
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_offboarding_case_disposition_evidence_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF (NEW.verification_inventory_json IS DISTINCT FROM OLD.verification_inventory_json
                        OR NEW.verification_inventory_sha256 IS DISTINCT FROM OLD.verification_inventory_sha256
                        OR NEW.verification_inventory_computed_on IS DISTINCT FROM OLD.verification_inventory_computed_on)
                       AND OLD.offboarding_frozen_on IS NOT NULL THEN
                        RAISE EXCEPTION 'DS-2a: the verification inventory preview is not changed after the freeze' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.exclusion_inventory_sha256 IS NOT NULL
                       AND (NEW.exclusion_inventory_json IS DISTINCT FROM OLD.exclusion_inventory_json
                            OR NEW.exclusion_inventory_sha256 IS DISTINCT FROM OLD.exclusion_inventory_sha256
                            OR NEW.destruction_acknowledgement_required IS DISTINCT FROM OLD.destruction_acknowledgement_required
                            OR NEW.exclusion_inventory_bound_on IS DISTINCT FROM OLD.exclusion_inventory_bound_on) THEN
                        RAISE EXCEPTION 'DS-2a: the binding exclusion inventory is write-once' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.disposition_evidence_generation < OLD.disposition_evidence_generation THEN
                        RAISE EXCEPTION 'DS-2a: the disposition evidence generation never goes back' USING ERRCODE = 'check_violation';
                    ELSIF NEW.disposition_evidence_generation > OLD.disposition_evidence_generation THEN
                        IF NEW.disposition_evidence_generation <> OLD.disposition_evidence_generation + 1
                           OR NOT (OLD.disposition_evidence_sha256 IS NULL OR OLD.disposition_evidence_invalidated_generation = OLD.disposition_evidence_generation)
                           OR NEW.disposition_report_json IS NOT NULL THEN
                            RAISE EXCEPTION 'DS-2a: disposition evidence is bound one generation at a time, after an invalidation and before the report' USING ERRCODE = 'check_violation';
                        END IF;
                    ELSIF NEW.disposition_evidence_sha256 IS DISTINCT FROM OLD.disposition_evidence_sha256
                          OR NEW.disposition_evidence_bound_on IS DISTINCT FROM OLD.disposition_evidence_bound_on THEN
                        RAISE EXCEPTION 'DS-2a: bound disposition evidence is immutable' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.disposition_evidence_invalidated_generation IS DISTINCT FROM OLD.disposition_evidence_invalidated_generation
                       OR NEW.disposition_evidence_invalidated_on IS DISTINCT FROM OLD.disposition_evidence_invalidated_on
                       OR NEW.disposition_evidence_invalidation_code IS DISTINCT FROM OLD.disposition_evidence_invalidation_code THEN
                        IF NEW.disposition_evidence_invalidated_generation IS NULL
                           OR NEW.disposition_evidence_invalidated_generation <> NEW.disposition_evidence_generation
                           OR NEW.disposition_evidence_generation <> OLD.disposition_evidence_generation
                           OR (OLD.disposition_evidence_invalidated_generation IS NOT NULL AND NEW.disposition_evidence_invalidated_generation <= OLD.disposition_evidence_invalidated_generation)
                           OR NEW.disposition_report_json IS NOT NULL THEN
                            RAISE EXCEPTION 'DS-2a: an invalidation names the current disposition evidence generation, once, before the report' USING ERRCODE = 'check_violation';
                        END IF;
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_offboarding_case_disposition_evidence_update
                    BEFORE UPDATE ON authority.organization_offboarding_cases
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_offboarding_case_disposition_evidence_update();
                REVOKE ALL ON FUNCTION authority.guard_offboarding_case_disposition_evidence_update() FROM PUBLIC;

                CREATE FUNCTION authority.guard_offboarding_approval_acknowledgement_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.approval_statement_schema_version IS DISTINCT FROM OLD.approval_statement_schema_version
                       OR NEW.destruction_acknowledged IS DISTINCT FROM OLD.destruction_acknowledged
                       OR NEW.acknowledged_exclusion_inventory_sha256 IS DISTINCT FROM OLD.acknowledged_exclusion_inventory_sha256
                       OR NEW.bound_disposition_evidence_sha256 IS DISTINCT FROM OLD.bound_disposition_evidence_sha256 THEN
                        RAISE EXCEPTION 'DS-2a: an offboarding approval''s statement schema, acknowledgement and bound evidence are immutable' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_offboarding_approval_acknowledgement_update
                    BEFORE UPDATE ON authority.organization_offboarding_approvals
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_offboarding_approval_acknowledgement_update();
                REVOKE ALL ON FUNCTION authority.guard_offboarding_approval_acknowledgement_update() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER trg_offboarding_approval_acknowledgement_update ON authority.organization_offboarding_approvals;
                DROP FUNCTION authority.guard_offboarding_approval_acknowledgement_update();
                DROP TRIGGER trg_offboarding_case_disposition_evidence_update ON authority.organization_offboarding_cases;
                DROP FUNCTION authority.guard_offboarding_case_disposition_evidence_update();
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_offboarding_disposition_evidence",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropCheckConstraint(
                name: "ck_offboarding_disposition_invalidation",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropCheckConstraint(
                name: "ck_offboarding_exclusion_inventory",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropCheckConstraint(
                name: "ck_offboarding_verification_inventory",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropIndex(
                name: "uq_offboarding_approval_operator_stage",
                schema: "authority",
                table: "organization_offboarding_approvals");

            migrationBuilder.DropCheckConstraint(
                name: "ck_offboarding_approval_acknowledgement",
                schema: "authority",
                table: "organization_offboarding_approvals");

            migrationBuilder.DropCheckConstraint(
                name: "ck_offboarding_approval_schema",
                schema: "authority",
                table: "organization_offboarding_approvals");

            migrationBuilder.DropColumn(
                name: "destruction_acknowledgement_required",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "disposition_evidence_bound_on",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "disposition_evidence_generation",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "disposition_evidence_invalidated_generation",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "disposition_evidence_invalidated_on",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "disposition_evidence_invalidation_code",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "disposition_evidence_sha256",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "exclusion_inventory_bound_on",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "exclusion_inventory_json",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "exclusion_inventory_sha256",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "verification_inventory_computed_on",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "verification_inventory_json",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "verification_inventory_sha256",
                schema: "authority",
                table: "organization_offboarding_cases");

            migrationBuilder.DropColumn(
                name: "acknowledged_exclusion_inventory_sha256",
                schema: "authority",
                table: "organization_offboarding_approvals");

            migrationBuilder.DropColumn(
                name: "approval_statement_schema_version",
                schema: "authority",
                table: "organization_offboarding_approvals");

            migrationBuilder.DropColumn(
                name: "bound_disposition_evidence_sha256",
                schema: "authority",
                table: "organization_offboarding_approvals");

            migrationBuilder.DropColumn(
                name: "destruction_acknowledged",
                schema: "authority",
                table: "organization_offboarding_approvals");

            migrationBuilder.CreateIndex(
                name: "uq_offboarding_approval_operator_stage",
                schema: "authority",
                table: "organization_offboarding_approvals",
                columns: new[] { "organization_offboarding_case_id", "offboarding_stage_name", "platform_operator_id" },
                unique: true,
                filter: "approval_state_name = 'Valid' OR (approval_state_name = 'Consumed' AND offboarding_stage_name <> 'ReevaluateHolds')");
        }
    }
}
