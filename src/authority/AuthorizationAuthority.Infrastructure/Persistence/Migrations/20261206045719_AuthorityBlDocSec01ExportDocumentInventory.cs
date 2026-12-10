using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityBlDocSec01ExportDocumentInventory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "published_document_inventory_sha256",
                schema: "authority",
                table: "export_authorizations",
                type: "bytea",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "published_included_current_document_count",
                schema: "authority",
                table: "export_authorizations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "published_included_retained_document_count",
                schema: "authority",
                table: "export_authorizations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "published_included_removed_document_count",
                schema: "authority",
                table: "export_authorizations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "published_withheld_current_document_count",
                schema: "authority",
                table: "export_authorizations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "published_withheld_retained_document_count",
                schema: "authority",
                table: "export_authorizations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "published_withheld_removed_document_count",
                schema: "authority",
                table: "export_authorizations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "ck_export_authorization_document_inventory",
                schema: "authority",
                table: "export_authorizations",
                sql: "published_included_current_document_count >= 0 AND published_included_retained_document_count >= 0 AND published_included_removed_document_count >= 0 AND published_withheld_current_document_count >= 0 AND published_withheld_retained_document_count >= 0 AND published_withheld_removed_document_count >= 0 AND (published_document_inventory_sha256 IS NULL OR (octet_length(published_document_inventory_sha256) = 32 AND published_on IS NOT NULL AND published_included_current_document_count + published_included_retained_document_count + published_included_removed_document_count = published_document_count AND published_withheld_current_document_count + published_withheld_retained_document_count + published_withheld_removed_document_count = published_withheld_document_count)) AND (published_document_inventory_sha256 IS NOT NULL OR (published_included_current_document_count = 0 AND published_included_retained_document_count = 0 AND published_included_removed_document_count = 0 AND published_withheld_current_document_count = 0 AND published_withheld_retained_document_count = 0 AND published_withheld_removed_document_count = 0))");

            // BL-DOCSEC-01 DS-2a WP-D (review M3): the retained-version inventory reads only a record's attachment leaves (one indexed query).
            migrationBuilder.CreateIndex(
                name: "ix_manifest_leaf_attachment",
                schema: "authority",
                table: "record_manifest_leaves",
                column: "record_manifest_commit_id",
                filter: "manifest_item_kind_code = 5");

            // BL-DOCSEC-01 DS-2a WP-D (C-255): the published document inventory is part of the once-only publication binding (the lane B
            // withheld-list guard style): once published, the six counts and the inventory digest never change.
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_export_authorization_document_inventory_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF OLD.published_on IS NOT NULL AND (NEW.published_document_inventory_sha256 IS DISTINCT FROM OLD.published_document_inventory_sha256
                       OR NEW.published_included_current_document_count IS DISTINCT FROM OLD.published_included_current_document_count
                       OR NEW.published_included_retained_document_count IS DISTINCT FROM OLD.published_included_retained_document_count
                       OR NEW.published_included_removed_document_count IS DISTINCT FROM OLD.published_included_removed_document_count
                       OR NEW.published_withheld_current_document_count IS DISTINCT FROM OLD.published_withheld_current_document_count
                       OR NEW.published_withheld_retained_document_count IS DISTINCT FROM OLD.published_withheld_retained_document_count
                       OR NEW.published_withheld_removed_document_count IS DISTINCT FROM OLD.published_withheld_removed_document_count) THEN
                        RAISE EXCEPTION 'DS-2a WP-D: an export publication document inventory is bound once per job' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_export_authorization_document_inventory_update
                    BEFORE UPDATE ON authority.export_authorizations
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_export_authorization_document_inventory_update();
                REVOKE ALL ON FUNCTION authority.guard_export_authorization_document_inventory_update() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER trg_export_authorization_document_inventory_update ON authority.export_authorizations;
                DROP FUNCTION authority.guard_export_authorization_document_inventory_update();
                """);

            migrationBuilder.DropIndex(
                name: "ix_manifest_leaf_attachment",
                schema: "authority",
                table: "record_manifest_leaves");

            migrationBuilder.DropCheckConstraint(
                name: "ck_export_authorization_document_inventory",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropColumn(
                name: "published_document_inventory_sha256",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropColumn(
                name: "published_included_current_document_count",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropColumn(
                name: "published_included_retained_document_count",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropColumn(
                name: "published_included_removed_document_count",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropColumn(
                name: "published_withheld_current_document_count",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropColumn(
                name: "published_withheld_retained_document_count",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropColumn(
                name: "published_withheld_removed_document_count",
                schema: "authority",
                table: "export_authorizations");
        }
    }
}
