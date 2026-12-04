using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC17DataGovernanceGrants : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_export_authorization_intent",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_export_authorization_records",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_export_authorization_scope_kind",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.AddColumn<Guid>(
                name: "data_governance_grant_id",
                schema: "authority",
                table: "export_authorizations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "excluded_challenged_record_count",
                schema: "authority",
                table: "export_authorizations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "record_history_included",
                schema: "authority",
                table: "export_authorizations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "data_governance_grants",
                schema: "authority",
                columns: table => new
                {
                    data_governance_grant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    export_intent_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    grant_scope_kind_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    scope_form_definition_id = table.Column<Guid>(type: "uuid", nullable: true),
                    target_organization_id = table.Column<Guid>(type: "uuid", nullable: true),
                    record_history_included = table.Column<bool>(type: "boolean", nullable: false),
                    grant_request_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    grant_requested_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    grant_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    grant_status_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    approved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    grant_decided_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    target_approved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    target_approved_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    executed_export_authorization_id = table.Column<Guid>(type: "uuid", nullable: true),
                    executed_export_job_id = table.Column<Guid>(type: "uuid", nullable: true),
                    grant_executed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    grant_revoked_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    grant_revoked_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    grant_revocation_reason_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    grant_revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_data_governance_grants", x => x.data_governance_grant_id);
                    table.CheckConstraint("ck_data_governance_grant_decision", "(approved_by_user_id IS NULL OR approved_by_user_id <> requested_by_user_id) AND (grant_status_name IN ('Approved','Executed') <= (approved_by_user_id IS NOT NULL)) AND ((target_approved_by_user_id IS NULL) = (target_approved_on IS NULL))");
                    table.CheckConstraint("ck_data_governance_grant_execution", "(executed_export_authorization_id IS NULL) = (grant_executed_on IS NULL) AND (executed_export_job_id IS NULL) = (grant_executed_on IS NULL)");
                    table.CheckConstraint("ck_data_governance_grant_intent", "export_intent_name IN ('FullTenantAuthorized','MigrationPackage') AND (target_organization_id IS NULL OR (export_intent_name = 'MigrationPackage' AND target_organization_id <> organization_id)) AND (record_history_included = FALSE OR export_intent_name = 'MigrationPackage')");
                    table.CheckConstraint("ck_data_governance_grant_reason", "char_length(grant_request_reason) BETWEEN 10 AND 500 AND grant_expires_on > grant_requested_on");
                    table.CheckConstraint("ck_data_governance_grant_revocation", "(grant_revoked_on IS NULL) = (grant_revocation_reason_code IS NULL) AND (grant_status_name = 'Revoked') = (grant_revoked_on IS NOT NULL)");
                    table.CheckConstraint("ck_data_governance_grant_scope", "grant_scope_kind_name IN ('Organization','Form') AND (grant_scope_kind_name = 'Form') = (scope_form_definition_id IS NOT NULL)");
                    table.CheckConstraint("ck_data_governance_grant_status", "grant_status_name IN ('Requested','Approved','Rejected','Withdrawn','Revoked','Executed')");
                    table.ForeignKey(
                        name: "fk_data_governance_grant_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "uq_export_authorization_governance_grant",
                schema: "authority",
                table: "export_authorizations",
                column: "data_governance_grant_id",
                unique: true,
                filter: "data_governance_grant_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_export_authorization_intent",
                schema: "authority",
                table: "export_authorizations",
                sql: "export_intent_name IN ('AuthorizedProjection','FullTenantAuthorized','MigrationPackage') AND (export_intent_name = 'AuthorizedProjection') = (data_governance_grant_id IS NULL) AND (record_history_included = FALSE OR export_intent_name = 'MigrationPackage') AND excluded_challenged_record_count >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_export_authorization_records",
                schema: "authority",
                table: "export_authorizations",
                sql: "(export_intent_name = 'AuthorizedProjection' AND resolved_record_count BETWEEN 1 AND 500) OR (export_intent_name <> 'AuthorizedProjection' AND resolved_record_count BETWEEN 0 AND 10000)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_export_authorization_scope_kind",
                schema: "authority",
                table: "export_authorizations",
                sql: "(export_scope_kind_name = 'Form') = (scope_form_definition_id IS NOT NULL) AND export_scope_kind_name IN ('Form','RecordList','Organization') AND (export_scope_kind_name <> 'Organization' OR data_governance_grant_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_data_governance_grant_org",
                schema: "authority",
                table: "data_governance_grants",
                columns: new[] { "organization_id", "grant_requested_on" });

            migrationBuilder.CreateIndex(
                name: "ix_data_governance_grant_target",
                schema: "authority",
                table: "data_governance_grants",
                column: "target_organization_id",
                filter: "target_organization_id IS NOT NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_export_authorization_governance_grant",
                schema: "authority",
                table: "export_authorizations",
                column: "data_governance_grant_id",
                principalSchema: "authority",
                principalTable: "data_governance_grants",
                principalColumn: "data_governance_grant_id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_export_authorization_governance_grant",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropTable(
                name: "data_governance_grants",
                schema: "authority");

            migrationBuilder.DropIndex(
                name: "uq_export_authorization_governance_grant",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_export_authorization_intent",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_export_authorization_records",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_export_authorization_scope_kind",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropColumn(
                name: "data_governance_grant_id",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropColumn(
                name: "excluded_challenged_record_count",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropColumn(
                name: "record_history_included",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.AddCheckConstraint(
                name: "ck_export_authorization_intent",
                schema: "authority",
                table: "export_authorizations",
                sql: "export_intent_name = 'AuthorizedProjection'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_export_authorization_records",
                schema: "authority",
                table: "export_authorizations",
                sql: "resolved_record_count BETWEEN 1 AND 500");

            migrationBuilder.AddCheckConstraint(
                name: "ck_export_authorization_scope_kind",
                schema: "authority",
                table: "export_authorizations",
                sql: "(export_scope_kind_name = 'Form') = (scope_form_definition_id IS NOT NULL) AND export_scope_kind_name IN ('Form','RecordList')");
        }
    }
}
