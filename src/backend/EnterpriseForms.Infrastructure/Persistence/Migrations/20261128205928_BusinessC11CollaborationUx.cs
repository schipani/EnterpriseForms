using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessC11CollaborationUx : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "welcome_checklist_dismissed_on",
                table: "user_ui_preferences",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "record_access_requests",
                columns: table => new
                {
                    record_access_request_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requester_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_access_role = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    requested_share_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    request_reason_code = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    request_status_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    request_revision = table.Column<long>(type: "bigint", nullable: false),
                    request_submitted_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    request_resolved_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resolved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    fulfilling_record_share_id = table.Column<Guid>(type: "uuid", nullable: true),
                    fulfilling_security_command_id = table.Column<Guid>(type: "uuid", nullable: true),
                    approval_updates_existing_share = table.Column<bool>(type: "boolean", nullable: false),
                    approval_linked_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    approval_digest_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: true),
                    submission_digest_hex = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_record_access_requests", x => x.record_access_request_id);
                    table.CheckConstraint("ck_record_access_requests_approval_digest", "approval_digest_hex IS NULL OR approval_digest_hex ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_record_access_requests_digest", "submission_digest_hex ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_record_access_requests_link", "((fulfilling_record_share_id IS NULL) = (approval_linked_on IS NULL) AND (fulfilling_record_share_id IS NULL) = (approval_digest_hex IS NULL)) OR request_status_name <> 'Submitted'");
                    table.CheckConstraint("ck_record_access_requests_reason", "request_reason_code IS NULL OR request_reason_code IN ('AdditionalFieldsOrDocuments','EditingRequired','SharingRequired','AccessExpiring','DirectAccessRequired','OtherBusinessNeed')");
                    table.CheckConstraint("ck_record_access_requests_resolution", "(request_status_name = 'Submitted') = (request_resolved_on IS NULL)");
                    table.CheckConstraint("ck_record_access_requests_revision", "request_revision >= 1");
                    table.CheckConstraint("ck_record_access_requests_role", "requested_access_role IN ('Reader','Contributor','Manager')");
                    table.CheckConstraint("ck_record_access_requests_status", "request_status_name IN ('Submitted','Fulfilled','Declined','Cancelled','Closed')");
                    table.ForeignKey(
                        name: "fk_record_access_requests_record",
                        column: x => x.form_record_id,
                        principalTable: "form_records",
                        principalColumn: "form_record_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_record_access_requests_requester",
                        column: x => x.requester_user_id,
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_record_access_requests_resolver",
                        column: x => x.resolved_by_user_id,
                        principalTable: "users",
                        principalColumn: "user_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_record_access_requests_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "user_notifications",
                columns: table => new
                {
                    user_notification_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    recipient_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    notification_kind_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    notification_created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    target_form_record_id = table.Column<Guid>(type: "uuid", nullable: true),
                    target_upload_session_id = table.Column<Guid>(type: "uuid", nullable: true),
                    source_security_command_id = table.Column<Guid>(type: "uuid", nullable: true),
                    notification_read_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    notification_dismissed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_user_notifications", x => x.user_notification_id);
                    table.CheckConstraint("ck_user_notifications_kind", "notification_kind_name IN ('ShareGranted','ShareScopeChanged','ShareRevoked','OwnershipReceived','UploadReady','UploadRejected','UploadFailed')");
                    table.CheckConstraint("ck_user_notifications_single_target", "num_nonnulls(target_form_record_id, target_upload_session_id) = 1");
                    table.ForeignKey(
                        name: "fk_user_notifications_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_record_access_requests_form_record_id",
                table: "record_access_requests",
                column: "form_record_id");

            migrationBuilder.CreateIndex(
                name: "ix_record_access_requests_record",
                table: "record_access_requests",
                columns: new[] { "tenant_id", "form_record_id", "request_status_name" });

            migrationBuilder.CreateIndex(
                name: "ix_record_access_requests_requester",
                table: "record_access_requests",
                columns: new[] { "tenant_id", "requester_user_id", "request_submitted_on" });

            migrationBuilder.CreateIndex(
                name: "IX_record_access_requests_requester_user_id",
                table: "record_access_requests",
                column: "requester_user_id");

            migrationBuilder.CreateIndex(
                name: "IX_record_access_requests_resolved_by_user_id",
                table: "record_access_requests",
                column: "resolved_by_user_id");

            migrationBuilder.CreateIndex(
                name: "uq_record_access_requests_open",
                table: "record_access_requests",
                columns: new[] { "tenant_id", "requester_user_id", "form_record_id" },
                unique: true,
                filter: "request_status_name = 'Submitted'");

            migrationBuilder.CreateIndex(
                name: "ix_user_notifications_recipient",
                table: "user_notifications",
                columns: new[] { "tenant_id", "recipient_user_id", "notification_created_on" });

            migrationBuilder.CreateIndex(
                name: "uq_user_notifications_command",
                table: "user_notifications",
                columns: new[] { "tenant_id", "recipient_user_id", "notification_kind_name", "source_security_command_id" },
                unique: true,
                filter: "source_security_command_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "uq_user_notifications_upload",
                table: "user_notifications",
                columns: new[] { "tenant_id", "recipient_user_id", "notification_kind_name", "target_upload_session_id" },
                unique: true,
                filter: "target_upload_session_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "record_access_requests");

            migrationBuilder.DropTable(
                name: "user_notifications");

            migrationBuilder.DropColumn(
                name: "welcome_checklist_dismissed_on",
                table: "user_ui_preferences");
        }
    }
}
