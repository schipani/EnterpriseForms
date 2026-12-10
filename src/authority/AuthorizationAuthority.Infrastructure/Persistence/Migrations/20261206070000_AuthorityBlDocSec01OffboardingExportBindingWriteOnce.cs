using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityBlDocSec01OffboardingExportBindingWriteOnce : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // BL-DOCSEC-01 DS-2a (C-255): the Export stage binds the export job, its authorization and its manifest digest once, together
            // with offboarding_exported_on. Once any of the three is set it is neither changed nor cleared; a first binding from NULL is
            // allowed and no state transition (including Cancel/Withdraw, which never touch these columns) is affected. A future authorized
            // re-bind needs its own insert-only binding history and a new controlled transition; none is authorized now.
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_offboarding_case_export_binding_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF (OLD.export_job_id IS NOT NULL AND NEW.export_job_id IS DISTINCT FROM OLD.export_job_id)
                       OR (OLD.export_authorization_id IS NOT NULL AND NEW.export_authorization_id IS DISTINCT FROM OLD.export_authorization_id)
                       OR (OLD.export_manifest_sha256 IS NOT NULL AND NEW.export_manifest_sha256 IS DISTINCT FROM OLD.export_manifest_sha256) THEN
                        RAISE EXCEPTION 'DS-2a: the bound export job, authorization and manifest digest are write-once' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_offboarding_case_export_binding_update
                    BEFORE UPDATE ON authority.organization_offboarding_cases
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_offboarding_case_export_binding_update();
                REVOKE ALL ON FUNCTION authority.guard_offboarding_case_export_binding_update() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER trg_offboarding_case_export_binding_update ON authority.organization_offboarding_cases;
                DROP FUNCTION authority.guard_offboarding_case_export_binding_update();
                """);
        }
    }
}
