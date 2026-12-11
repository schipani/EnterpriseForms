using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessBlDocSec01PartialImportAcknowledgement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "acknowledged_partial_package_manifest_sha256_hex",
                table: "migration_import_jobs",
                type: "character(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "withheld_document_count",
                table: "migration_import_jobs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "source_manifest_sha256_hex",
                table: "import_jobs",
                type: "character(64)",
                fixedLength: true,
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "source_withheld_document_count",
                table: "import_jobs",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "ck_migration_import_jobs_withheld",
                table: "migration_import_jobs",
                sql: "withheld_document_count >= 0 AND (acknowledged_partial_package_manifest_sha256_hex IS NULL OR (withheld_document_count > 0 AND acknowledged_partial_package_manifest_sha256_hex = package_manifest_sha256))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_import_jobs_source_withheld",
                table: "import_jobs",
                sql: "source_withheld_document_count >= 0 AND (source_manifest_sha256_hex IS NULL OR source_manifest_sha256_hex ~ '^[0-9a-f]{64}$') AND (source_withheld_document_count = 0 OR source_manifest_sha256_hex IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_migration_import_jobs_withheld",
                table: "migration_import_jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_import_jobs_source_withheld",
                table: "import_jobs");

            migrationBuilder.DropColumn(
                name: "acknowledged_partial_package_manifest_sha256_hex",
                table: "migration_import_jobs");

            migrationBuilder.DropColumn(
                name: "withheld_document_count",
                table: "migration_import_jobs");

            migrationBuilder.DropColumn(
                name: "source_manifest_sha256_hex",
                table: "import_jobs");

            migrationBuilder.DropColumn(
                name: "source_withheld_document_count",
                table: "import_jobs");
        }
    }
}
