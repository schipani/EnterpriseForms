using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityBlDocSec01PartialImportExcludedChallenged : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_import_identity_mapping_approval_partial",
                schema: "authority",
                table: "import_identity_mapping_approvals");

            migrationBuilder.DropCheckConstraint(
                name: "ck_import_authorization_source",
                schema: "authority",
                table: "import_authorizations");

            migrationBuilder.AddColumn<int>(
                name: "source_excluded_challenged_record_count",
                schema: "authority",
                table: "import_identity_mapping_approvals",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "source_excluded_challenged_record_count",
                schema: "authority",
                table: "import_authorizations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "ck_import_identity_mapping_approval_partial",
                schema: "authority",
                table: "import_identity_mapping_approvals",
                sql: "source_withheld_document_count >= 0 AND source_excluded_challenged_record_count >= 0 AND (source_withheld_document_count > 0 OR source_excluded_challenged_record_count > 0) = (acknowledged_partial_package_manifest_sha256 IS NOT NULL) AND (acknowledged_partial_package_manifest_sha256 IS NULL OR acknowledged_partial_package_manifest_sha256 = package_manifest_sha256)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_import_authorization_source",
                schema: "authority",
                table: "import_authorizations",
                sql: "(source_export_authorization_id IS NULL) = (source_manifest_sha256 IS NULL) AND (source_manifest_sha256 IS NULL OR octet_length(source_manifest_sha256) = 32) AND source_withheld_document_count >= 0 AND source_excluded_challenged_record_count >= 0 AND ((source_withheld_document_count = 0 AND source_excluded_challenged_record_count = 0) OR source_export_authorization_id IS NOT NULL) AND (source_withheld_document_count > 0 OR source_excluded_challenged_record_count > 0) = (acknowledged_partial_source_manifest_sha256 IS NOT NULL) AND (acknowledged_partial_source_manifest_sha256 IS NULL OR acknowledged_partial_source_manifest_sha256 = source_manifest_sha256)");

            // BL-DOCSEC-01 DS-2a (owner decision C-255): the excluded challenged record count is part of the write-once source binding.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION authority.guard_import_authorization_source_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.source_export_authorization_id IS DISTINCT FROM OLD.source_export_authorization_id
                       OR NEW.source_manifest_sha256 IS DISTINCT FROM OLD.source_manifest_sha256
                       OR NEW.source_withheld_document_count IS DISTINCT FROM OLD.source_withheld_document_count
                       OR NEW.source_excluded_challenged_record_count IS DISTINCT FROM OLD.source_excluded_challenged_record_count
                       OR NEW.acknowledged_partial_source_manifest_sha256 IS DISTINCT FROM OLD.acknowledged_partial_source_manifest_sha256 THEN
                        RAISE EXCEPTION 'DS-2a: the import source and its partial-package acknowledgement are immutable' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION authority.guard_import_authorization_source_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.source_export_authorization_id IS DISTINCT FROM OLD.source_export_authorization_id
                       OR NEW.source_manifest_sha256 IS DISTINCT FROM OLD.source_manifest_sha256
                       OR NEW.source_withheld_document_count IS DISTINCT FROM OLD.source_withheld_document_count
                       OR NEW.acknowledged_partial_source_manifest_sha256 IS DISTINCT FROM OLD.acknowledged_partial_source_manifest_sha256 THEN
                        RAISE EXCEPTION 'DS-2a: the import source and its partial-package acknowledgement are immutable' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_import_identity_mapping_approval_partial",
                schema: "authority",
                table: "import_identity_mapping_approvals");

            migrationBuilder.DropCheckConstraint(
                name: "ck_import_authorization_source",
                schema: "authority",
                table: "import_authorizations");

            migrationBuilder.DropColumn(
                name: "source_excluded_challenged_record_count",
                schema: "authority",
                table: "import_identity_mapping_approvals");

            migrationBuilder.DropColumn(
                name: "source_excluded_challenged_record_count",
                schema: "authority",
                table: "import_authorizations");

            migrationBuilder.AddCheckConstraint(
                name: "ck_import_identity_mapping_approval_partial",
                schema: "authority",
                table: "import_identity_mapping_approvals",
                sql: "source_withheld_document_count >= 0 AND (source_withheld_document_count > 0) = (acknowledged_partial_package_manifest_sha256 IS NOT NULL) AND (acknowledged_partial_package_manifest_sha256 IS NULL OR acknowledged_partial_package_manifest_sha256 = package_manifest_sha256)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_import_authorization_source",
                schema: "authority",
                table: "import_authorizations",
                sql: "(source_export_authorization_id IS NULL) = (source_manifest_sha256 IS NULL) AND (source_manifest_sha256 IS NULL OR octet_length(source_manifest_sha256) = 32) AND source_withheld_document_count >= 0 AND (source_withheld_document_count = 0 OR source_export_authorization_id IS NOT NULL) AND (source_withheld_document_count > 0) = (acknowledged_partial_source_manifest_sha256 IS NOT NULL) AND (acknowledged_partial_source_manifest_sha256 IS NULL OR acknowledged_partial_source_manifest_sha256 = source_manifest_sha256)");
        }
    }
}
