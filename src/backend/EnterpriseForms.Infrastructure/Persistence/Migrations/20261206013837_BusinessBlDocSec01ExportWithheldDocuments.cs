using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessBlDocSec01ExportWithheldDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "withheld_document_count",
                table: "export_jobs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "withheld_documents_json",
                table: "export_jobs",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_export_jobs_withheld",
                table: "export_jobs",
                sql: "withheld_document_count >= 0 AND (withheld_document_count = 0) = (withheld_documents_json IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_export_jobs_withheld",
                table: "export_jobs");

            migrationBuilder.DropColumn(
                name: "withheld_document_count",
                table: "export_jobs");

            migrationBuilder.DropColumn(
                name: "withheld_documents_json",
                table: "export_jobs");
        }
    }
}
