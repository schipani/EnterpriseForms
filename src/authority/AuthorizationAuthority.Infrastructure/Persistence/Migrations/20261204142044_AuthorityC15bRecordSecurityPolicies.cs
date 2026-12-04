using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC15bRecordSecurityPolicies : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "record_challenge_recovery_requests",
                schema: "authority",
                columns: table => new
                {
                    record_challenge_recovery_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recovery_request_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    recovery_requested_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    recovery_request_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    recovery_status_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    recovery_decided_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    recovery_completion_deadline = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    recovery_completed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    recovery_request_idempotency_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    recovery_request_digest = table.Column<byte[]>(type: "bytea", nullable: true),
                    last_decision_idempotency_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    last_decision_request_digest = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_record_challenge_recovery_requests", x => x.record_challenge_recovery_request_id);
                    table.CheckConstraint("ck_record_challenge_recovery_decision", "(recovery_status_name IN ('Requested', 'Withdrawn', 'Expired') OR (decided_by_user_id IS NOT NULL AND recovery_decided_on IS NOT NULL)) AND (decided_by_user_id IS NULL OR decided_by_user_id <> requested_by_user_id) AND (recovery_status_name NOT IN ('Approved', 'Completed') OR recovery_completion_deadline IS NOT NULL) AND (recovery_completion_deadline IS NULL OR recovery_status_name IN ('Approved', 'Completed', 'Expired', 'Withdrawn')) AND ((recovery_status_name = 'Completed') = (recovery_completed_on IS NOT NULL))");
                    table.CheckConstraint("ck_record_challenge_recovery_idempotency", "(recovery_request_idempotency_key IS NULL) = (recovery_request_digest IS NULL) AND (last_decision_idempotency_key IS NULL) = (last_decision_request_digest IS NULL) AND (recovery_request_digest IS NULL OR octet_length(recovery_request_digest) = 32) AND (last_decision_request_digest IS NULL OR octet_length(last_decision_request_digest) = 32)");
                    table.CheckConstraint("ck_record_challenge_recovery_reason", "char_length(recovery_request_reason) BETWEEN 10 AND 500");
                    table.CheckConstraint("ck_record_challenge_recovery_status", "recovery_status_name IN ('Requested', 'Approved', 'Rejected', 'Withdrawn', 'Expired', 'Completed')");
                    table.CheckConstraint("ck_record_challenge_recovery_times", "recovery_request_expires_on > recovery_requested_on");
                    table.ForeignKey(
                        name: "fk_record_challenge_recovery_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "record_security_policies",
                schema: "authority",
                columns: table => new
                {
                    record_security_policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_scope_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    form_definition_id = table.Column<Guid>(type: "uuid", nullable: true),
                    challenge_requirement_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    discovery_mode_name = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    policy_revision = table.Column<long>(type: "bigint", nullable: false),
                    policy_created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    policy_created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    policy_modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    policy_modified_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_policy_idempotency_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    last_policy_request_digest = table.Column<byte[]>(type: "bytea", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_record_security_policies", x => x.record_security_policy_id);
                    table.CheckConstraint("ck_record_security_policy_idempotency", "(last_policy_idempotency_key IS NULL) = (last_policy_request_digest IS NULL) AND (last_policy_request_digest IS NULL OR octet_length(last_policy_request_digest) = 32)");
                    table.CheckConstraint("ck_record_security_policy_scope", "(policy_scope_name = 'Organization' AND form_definition_id IS NULL) OR (policy_scope_name = 'Form' AND form_definition_id IS NOT NULL)");
                    table.CheckConstraint("ck_record_security_policy_values", "challenge_requirement_name IN ('Optional', 'Required') AND discovery_mode_name IN ('AuthorizedListing', 'Concealed') AND policy_revision >= 1");
                    table.ForeignKey(
                        name: "fk_record_security_policy_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_record_challenge_recovery_record",
                schema: "authority",
                table: "record_challenge_recovery_requests",
                columns: new[] { "organization_id", "form_record_id", "recovery_requested_on" });

            migrationBuilder.CreateIndex(
                name: "ix_record_challenge_recovery_status",
                schema: "authority",
                table: "record_challenge_recovery_requests",
                columns: new[] { "organization_id", "recovery_status_name", "recovery_requested_on" });

            migrationBuilder.CreateIndex(
                name: "uq_record_challenge_recovery_open",
                schema: "authority",
                table: "record_challenge_recovery_requests",
                columns: new[] { "organization_id", "form_record_id" },
                unique: true,
                filter: "recovery_status_name IN ('Requested', 'Approved')");

            migrationBuilder.CreateIndex(
                name: "uq_record_security_policy_scope",
                schema: "authority",
                table: "record_security_policies",
                columns: new[] { "organization_id", "policy_scope_name", "form_definition_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            // Phase C15 outstanding: defence in depth for the Authority-held policies and recovery requests. A policy keeps its identity and
            // scope and its revision only grows; a recovery request keeps its identity, requester, reason and times, and moves only along
            // Requested -> Approved/Rejected/Withdrawn/Expired, Approved -> Completed/Withdrawn/Expired (every other status is final).
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_record_security_policy_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.record_security_policy_id IS DISTINCT FROM OLD.record_security_policy_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.policy_scope_name IS DISTINCT FROM OLD.policy_scope_name
                       OR NEW.form_definition_id IS DISTINCT FROM OLD.form_definition_id
                       OR NEW.policy_created_on IS DISTINCT FROM OLD.policy_created_on
                       OR NEW.policy_created_by_user_id IS DISTINCT FROM OLD.policy_created_by_user_id THEN
                        RAISE EXCEPTION 'C15: a record security policy keeps its identity and scope' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.policy_revision <= OLD.policy_revision THEN
                        RAISE EXCEPTION 'C15: a record security policy change advances its revision' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_record_security_policy_update
                    BEFORE UPDATE ON authority.record_security_policies
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_record_security_policy_update();

                CREATE FUNCTION authority.guard_record_challenge_recovery_request_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.record_challenge_recovery_request_id IS DISTINCT FROM OLD.record_challenge_recovery_request_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.form_record_id IS DISTINCT FROM OLD.form_record_id
                       OR NEW.requested_by_user_id IS DISTINCT FROM OLD.requested_by_user_id
                       OR NEW.recovery_request_reason IS DISTINCT FROM OLD.recovery_request_reason
                       OR NEW.recovery_requested_on IS DISTINCT FROM OLD.recovery_requested_on
                       OR NEW.recovery_request_expires_on IS DISTINCT FROM OLD.recovery_request_expires_on
                       OR NEW.recovery_request_idempotency_key IS DISTINCT FROM OLD.recovery_request_idempotency_key
                       OR NEW.recovery_request_digest IS DISTINCT FROM OLD.recovery_request_digest THEN
                        RAISE EXCEPTION 'C15: a recovery request keeps its identity, requester, reason and times' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.recovery_status_name IS DISTINCT FROM OLD.recovery_status_name AND NOT (
                           (OLD.recovery_status_name = 'Requested' AND NEW.recovery_status_name IN ('Approved', 'Rejected', 'Withdrawn', 'Expired'))
                        OR (OLD.recovery_status_name = 'Approved' AND NEW.recovery_status_name IN ('Completed', 'Withdrawn', 'Expired'))) THEN
                        RAISE EXCEPTION 'C15: invalid recovery request transition' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.decided_by_user_id IS NOT NULL AND (NEW.decided_by_user_id IS DISTINCT FROM OLD.decided_by_user_id
                       OR NEW.recovery_decided_on IS DISTINCT FROM OLD.recovery_decided_on
                       OR NEW.recovery_completion_deadline IS DISTINCT FROM OLD.recovery_completion_deadline) THEN
                        RAISE EXCEPTION 'C15: a recovery decision is final' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_record_challenge_recovery_request_update
                    BEFORE UPDATE ON authority.record_challenge_recovery_requests
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_record_challenge_recovery_request_update();
                REVOKE ALL ON FUNCTION authority.guard_record_security_policy_update() FROM PUBLIC;
                REVOKE ALL ON FUNCTION authority.guard_record_challenge_recovery_request_update() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "record_challenge_recovery_requests",
                schema: "authority");

            migrationBuilder.DropTable(
                name: "record_security_policies",
                schema: "authority");

            migrationBuilder.Sql("""
                DROP FUNCTION IF EXISTS authority.guard_record_security_policy_update();
                DROP FUNCTION IF EXISTS authority.guard_record_challenge_recovery_request_update();
                """);
        }
    }
}
