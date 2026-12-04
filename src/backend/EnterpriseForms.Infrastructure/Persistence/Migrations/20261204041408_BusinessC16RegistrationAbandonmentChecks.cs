using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessC16RegistrationAbandonmentChecks : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "record_registration_abandonment_checks",
                columns: table => new
                {
                    record_registration_abandonment_check_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    abandonment_outcome_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    abandonment_reason_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    abandonment_security_command_id = table.Column<Guid>(type: "uuid", nullable: true),
                    abandonment_checked_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    abandonment_check_count = table.Column<int>(type: "integer", nullable: false),
                    business_cleanup_completed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_record_registration_abandonment_checks", x => x.record_registration_abandonment_check_id);
                    table.CheckConstraint("ck_record_registration_abandonment_checks_cleanup", "business_cleanup_completed_on IS NULL OR abandonment_outcome_name IN ('Abandoned','AlreadyAbandoned')");
                    table.CheckConstraint("ck_record_registration_abandonment_checks_outcome", "abandonment_outcome_name IN ('Abandoned','AlreadyAbandoned','NotEligible') AND abandonment_check_count >= 1");
                    table.ForeignKey(
                        name: "fk_record_registration_abandonment_checks_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_record_registration_abandonment_checks_outcome",
                table: "record_registration_abandonment_checks",
                columns: new[] { "abandonment_outcome_name", "abandonment_checked_on" });

            migrationBuilder.CreateIndex(
                name: "uq_record_registration_abandonment_checks_record",
                table: "record_registration_abandonment_checks",
                columns: new[] { "tenant_id", "form_record_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "record_registration_abandonment_checks");
        }
    }
}
