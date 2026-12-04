using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessC17GovernanceExports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_export_jobs_intent",
                table: "export_jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_export_jobs_scope_kind",
                table: "export_jobs");

            migrationBuilder.AddColumn<Guid>(
                name: "data_governance_grant_id",
                table: "export_jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "excluded_challenged_record_count",
                table: "export_jobs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "record_history_included",
                table: "export_jobs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "ck_export_jobs_intent",
                table: "export_jobs",
                sql: "export_intent_name IN ('AuthorizedProjection','FullTenantAuthorized','MigrationPackage') AND (export_intent_name = 'AuthorizedProjection') = (data_governance_grant_id IS NULL) AND (record_history_included = FALSE OR export_intent_name = 'MigrationPackage') AND excluded_challenged_record_count >= 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_export_jobs_scope_kind",
                table: "export_jobs",
                sql: "export_scope_kind_name IN ('Form','RecordList','Organization') AND (export_scope_kind_name <> 'Organization' OR data_governance_grant_id IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_export_jobs_intent",
                table: "export_jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_export_jobs_scope_kind",
                table: "export_jobs");

            migrationBuilder.DropColumn(
                name: "data_governance_grant_id",
                table: "export_jobs");

            migrationBuilder.DropColumn(
                name: "excluded_challenged_record_count",
                table: "export_jobs");

            migrationBuilder.DropColumn(
                name: "record_history_included",
                table: "export_jobs");

            migrationBuilder.AddCheckConstraint(
                name: "ck_export_jobs_intent",
                table: "export_jobs",
                sql: "export_intent_name = 'AuthorizedProjection'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_export_jobs_scope_kind",
                table: "export_jobs",
                sql: "export_scope_kind_name IN ('Form','RecordList')");
        }
    }
}
