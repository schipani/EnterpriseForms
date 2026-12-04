using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessC16Retention : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "legal_holds",
                columns: table => new
                {
                    legal_hold_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    hold_scope_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    form_definition_id = table.Column<Guid>(type: "uuid", nullable: true),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: true),
                    hold_reason_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    hold_status_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    placed_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    placed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    released_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    released_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    release_reason_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    hold_revision = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_legal_holds", x => x.legal_hold_id);
                    table.CheckConstraint("ck_legal_holds_reason", "char_length(hold_reason_text) BETWEEN 10 AND 500");
                    table.CheckConstraint("ck_legal_holds_release", "(hold_status_name = 'Active') = (released_on IS NULL) AND (released_on IS NULL) = (released_by_user_id IS NULL)");
                    table.CheckConstraint("ck_legal_holds_scope", "(hold_scope_name = 'Organization' AND form_definition_id IS NULL AND form_record_id IS NULL) OR (hold_scope_name = 'Form' AND form_definition_id IS NOT NULL AND form_record_id IS NULL) OR (hold_scope_name = 'Record' AND form_record_id IS NOT NULL)");
                    table.CheckConstraint("ck_legal_holds_status", "hold_status_name IN ('Active','Released')");
                    table.ForeignKey(
                        name: "fk_legal_holds_form",
                        column: x => x.form_definition_id,
                        principalTable: "form_definitions",
                        principalColumn: "form_definition_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_legal_holds_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "retention_policies",
                columns: table => new
                {
                    retention_policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    retention_category_name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    retention_period_days = table.Column<int>(type: "integer", nullable: false),
                    is_policy_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    policy_revision = table.Column<long>(type: "bigint", nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    modified_by_user_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_retention_policies", x => x.retention_policy_id);
                    table.CheckConstraint("ck_retention_policies_category", "retention_category_name IN ('DeletedRecords','ArchivedRecords','SoftDeletedAttachmentVersions','ImportJobMetadata','ExportJobMetadata','ResolvedAccessRequests','PreEncryptionPlaintextHistory')");
                    table.CheckConstraint("ck_retention_policies_period", "retention_period_days BETWEEN 1 AND 36500");
                    table.CheckConstraint("ck_retention_policies_revision", "policy_revision >= 1");
                    table.ForeignKey(
                        name: "fk_retention_policies_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "retention_purge_proposals",
                columns: table => new
                {
                    retention_purge_proposal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    disposition_basis_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    proposal_scope_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    form_definition_id = table.Column<Guid>(type: "uuid", nullable: true),
                    proposal_cutoffs_json = table.Column<string>(type: "jsonb", nullable: false),
                    proposal_scope_digest_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    proposal_status_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    proposal_reason_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: false),
                    estimated_item_count = table.Column<int>(type: "integer", nullable: false),
                    proposed_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    proposed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    proposal_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    proposal_revision = table.Column<long>(type: "bigint", nullable: false),
                    proposal_modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_retention_purge_proposals", x => x.retention_purge_proposal_id);
                    table.CheckConstraint("ck_retention_purge_proposals_digest", "proposal_scope_digest_hex ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_retention_purge_proposals_reason", "char_length(proposal_reason_text) BETWEEN 10 AND 500");
                    table.CheckConstraint("ck_retention_purge_proposals_scope", "(proposal_scope_name = 'Organization' AND form_definition_id IS NULL) OR (proposal_scope_name = 'Form' AND form_definition_id IS NOT NULL)");
                    table.CheckConstraint("ck_retention_purge_proposals_status", "proposal_status_name IN ('Proposed','Approved','Rejected','Withdrawn','Expired')");
                    table.ForeignKey(
                        name: "fk_retention_purge_proposals_proposer",
                        column: x => x.proposed_by_user_id,
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_retention_purge_proposals_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "retention_purge_approvals",
                columns: table => new
                {
                    retention_purge_approval_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    retention_purge_proposal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    approver_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    approval_decision_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    approval_reason_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    approval_recorded_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_retention_purge_approvals", x => x.retention_purge_approval_id);
                    table.CheckConstraint("ck_retention_purge_approvals_decision", "approval_decision_name IN ('Approved','Rejected')");
                    table.ForeignKey(
                        name: "fk_retention_purge_approvals_approver",
                        column: x => x.approver_user_id,
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_retention_purge_approvals_proposal",
                        column: x => x.retention_purge_proposal_id,
                        principalTable: "retention_purge_proposals",
                        principalColumn: "retention_purge_proposal_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "retention_purge_runs",
                columns: table => new
                {
                    retention_purge_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    disposition_operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    retention_purge_proposal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    disposition_basis_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    run_scope_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    form_definition_id = table.Column<Guid>(type: "uuid", nullable: true),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: true),
                    run_category_names_json = table.Column<string>(type: "jsonb", nullable: false),
                    run_status_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    run_queued_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    run_started_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    run_completed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    run_lease_owner_text = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    run_lease_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    run_attempt_count = table.Column<int>(type: "integer", nullable: false),
                    last_error_code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    requested_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_retention_purge_runs", x => x.retention_purge_run_id);
                    table.CheckConstraint("ck_retention_purge_runs_attempts", "run_attempt_count >= 0");
                    table.CheckConstraint("ck_retention_purge_runs_basis", "disposition_basis_name IN ('RetentionPolicy','OrganizationOffboarding')");
                    table.CheckConstraint("ck_retention_purge_runs_status", "run_status_name IN ('Queued','Running','Completed','Failed')");
                    table.ForeignKey(
                        name: "fk_retention_purge_runs_proposal",
                        column: x => x.retention_purge_proposal_id,
                        principalTable: "retention_purge_proposals",
                        principalColumn: "retention_purge_proposal_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_retention_purge_runs_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "retention_disposition_items",
                columns: table => new
                {
                    retention_disposition_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    retention_purge_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    retention_category_name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    disposed_entity_type_name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    disposed_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    disposition_outcome_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    disposition_reason_code = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: true),
                    disposition_recorded_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_retention_disposition_items", x => x.retention_disposition_item_id);
                    table.CheckConstraint("ck_retention_disposition_items_outcome", "disposition_outcome_name IN ('Deleted','RetainedByLegalHold','RetainedByImmutableAuditPolicy','ExceptionRequiresManualReview')");
                    table.ForeignKey(
                        name: "fk_retention_disposition_items_run",
                        column: x => x.retention_purge_run_id,
                        principalTable: "retention_purge_runs",
                        principalColumn: "retention_purge_run_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_legal_holds_form_definition_id",
                table: "legal_holds",
                column: "form_definition_id");

            migrationBuilder.CreateIndex(
                name: "ix_legal_holds_status",
                table: "legal_holds",
                columns: new[] { "tenant_id", "hold_status_name" });

            migrationBuilder.CreateIndex(
                name: "ix_retention_disposition_items_entity",
                table: "retention_disposition_items",
                columns: new[] { "tenant_id", "disposed_entity_type_name", "disposed_entity_id" });

            migrationBuilder.CreateIndex(
                name: "uq_retention_disposition_items_item",
                table: "retention_disposition_items",
                columns: new[] { "retention_purge_run_id", "retention_category_name", "disposed_entity_type_name", "disposed_entity_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_retention_policies_category",
                table: "retention_policies",
                columns: new[] { "tenant_id", "retention_category_name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_retention_purge_approvals_approver_user_id",
                table: "retention_purge_approvals",
                column: "approver_user_id");

            migrationBuilder.CreateIndex(
                name: "uq_retention_purge_approvals_proposal",
                table: "retention_purge_approvals",
                column: "retention_purge_proposal_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_retention_purge_proposals_proposed_by_user_id",
                table: "retention_purge_proposals",
                column: "proposed_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_retention_purge_proposals_status",
                table: "retention_purge_proposals",
                columns: new[] { "tenant_id", "proposal_status_name" });

            migrationBuilder.CreateIndex(
                name: "ix_retention_purge_runs_due",
                table: "retention_purge_runs",
                columns: new[] { "run_status_name", "run_queued_on" });

            migrationBuilder.CreateIndex(
                name: "IX_retention_purge_runs_retention_purge_proposal_id",
                table: "retention_purge_runs",
                column: "retention_purge_proposal_id");

            migrationBuilder.CreateIndex(
                name: "IX_retention_purge_runs_tenant_id",
                table: "retention_purge_runs",
                column: "tenant_id");

            migrationBuilder.CreateIndex(
                name: "uq_retention_purge_runs_operation",
                table: "retention_purge_runs",
                column: "disposition_operation_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "legal_holds");

            migrationBuilder.DropTable(
                name: "retention_disposition_items");

            migrationBuilder.DropTable(
                name: "retention_policies");

            migrationBuilder.DropTable(
                name: "retention_purge_approvals");

            migrationBuilder.DropTable(
                name: "retention_purge_runs");

            migrationBuilder.DropTable(
                name: "retention_purge_proposals");
        }
    }
}
