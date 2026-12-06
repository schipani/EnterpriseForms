using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityBlDocSec01PartialImportAcknowledgement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "acknowledged_partial_package_manifest_sha256",
                schema: "authority",
                table: "import_identity_mapping_approvals",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "source_withheld_document_count",
                schema: "authority",
                table: "import_identity_mapping_approvals",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<byte[]>(
                name: "acknowledged_partial_source_manifest_sha256",
                schema: "authority",
                table: "import_authorizations",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "source_export_authorization_id",
                schema: "authority",
                table: "import_authorizations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "source_manifest_sha256",
                schema: "authority",
                table: "import_authorizations",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "source_withheld_document_count",
                schema: "authority",
                table: "import_authorizations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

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

            // BL-DOCSEC-01 DS-2a (review M1): the archive source and the partial-package acknowledgement are part of the import authorization's
            // write-once binding (C13 guard trigger style; the mapping approvals are insert-only already).
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_import_authorization_source_update() RETURNS trigger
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
                CREATE TRIGGER trg_import_authorization_source_update
                    BEFORE UPDATE ON authority.import_authorizations
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_import_authorization_source_update();
                REVOKE ALL ON FUNCTION authority.guard_import_authorization_source_update() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER trg_import_authorization_source_update ON authority.import_authorizations;
                DROP FUNCTION authority.guard_import_authorization_source_update();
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
                name: "acknowledged_partial_package_manifest_sha256",
                schema: "authority",
                table: "import_identity_mapping_approvals");

            migrationBuilder.DropColumn(
                name: "source_withheld_document_count",
                schema: "authority",
                table: "import_identity_mapping_approvals");

            migrationBuilder.DropColumn(
                name: "acknowledged_partial_source_manifest_sha256",
                schema: "authority",
                table: "import_authorizations");

            migrationBuilder.DropColumn(
                name: "source_export_authorization_id",
                schema: "authority",
                table: "import_authorizations");

            migrationBuilder.DropColumn(
                name: "source_manifest_sha256",
                schema: "authority",
                table: "import_authorizations");

            migrationBuilder.DropColumn(
                name: "source_withheld_document_count",
                schema: "authority",
                table: "import_authorizations");
        }
    }
}
