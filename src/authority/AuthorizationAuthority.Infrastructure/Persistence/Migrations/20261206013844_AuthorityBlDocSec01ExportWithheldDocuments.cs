using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityBlDocSec01ExportWithheldDocuments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "published_withheld_document_count",
                schema: "authority",
                table: "export_authorizations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "published_withheld_documents_json",
                schema: "authority",
                table: "export_authorizations",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_export_authorization_withheld",
                schema: "authority",
                table: "export_authorizations",
                sql: "published_withheld_document_count >= 0 AND (published_withheld_document_count = 0) = (published_withheld_documents_json IS NULL) AND (published_withheld_documents_json IS NULL OR published_on IS NOT NULL)");

            // BL-DOCSEC-01 DS-2a: the withheld-document list is part of the once-only publication binding (C12 guard trigger style).
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_export_authorization_withheld_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF OLD.published_on IS NOT NULL AND (NEW.published_withheld_document_count IS DISTINCT FROM OLD.published_withheld_document_count
                       OR NEW.published_withheld_documents_json IS DISTINCT FROM OLD.published_withheld_documents_json) THEN
                        RAISE EXCEPTION 'DS-2a: an export publication is bound once per job' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_export_authorization_withheld_update
                    BEFORE UPDATE ON authority.export_authorizations
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_export_authorization_withheld_update();
                REVOKE ALL ON FUNCTION authority.guard_export_authorization_withheld_update() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER trg_export_authorization_withheld_update ON authority.export_authorizations;
                DROP FUNCTION authority.guard_export_authorization_withheld_update();
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_export_authorization_withheld",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropColumn(
                name: "published_withheld_document_count",
                schema: "authority",
                table: "export_authorizations");

            migrationBuilder.DropColumn(
                name: "published_withheld_documents_json",
                schema: "authority",
                table: "export_authorizations");
        }
    }
}
