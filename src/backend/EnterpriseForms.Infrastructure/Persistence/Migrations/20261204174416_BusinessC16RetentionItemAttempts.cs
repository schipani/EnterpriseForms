using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessC16RetentionItemAttempts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "retention_item_attempts",
                columns: table => new
                {
                    retention_item_attempt_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    retention_purge_run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    retention_category_name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    disposed_entity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    failed_attempt_count = table.Column<int>(type: "integer", nullable: false),
                    last_failed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_retention_item_attempts", x => x.retention_item_attempt_id);
                    table.CheckConstraint("ck_retention_item_attempts_count", "failed_attempt_count >= 1");
                    table.ForeignKey(
                        name: "fk_retention_item_attempts_run",
                        column: x => x.retention_purge_run_id,
                        principalTable: "retention_purge_runs",
                        principalColumn: "retention_purge_run_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "uq_retention_item_attempts_item",
                table: "retention_item_attempts",
                columns: new[] { "retention_purge_run_id", "retention_category_name", "disposed_entity_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "retention_item_attempts");
        }
    }
}
