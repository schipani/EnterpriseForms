using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// BL-DOCSEC-01 DS-1 (C-253 review note 7): the legacy set of an organization is written once, in its activation, and never grows
    /// afterwards. The activation writes (and flushes) the legacy rows before its policy row becomes Enforced, so this guard refuses every
    /// legacy row for an organization whose policy is already Enforced. <c>FOR SHARE</c> waits for an activation in flight that is
    /// updating the policy row and then re-checks the committed row (a concurrent hostile insert is refused once the activation commits).
    /// No schema change; the function runs with the inserting role's rights (it is not a definer-rights function) and is not executable by PUBLIC.
    /// </summary>
    public partial class AuthorityBlDocSec01LegacySetGuard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_document_security_legacy_attachment_insert() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    PERFORM 1
                      FROM authority.organization_document_security_policies policy_row
                     WHERE policy_row.organization_id = NEW.organization_id
                       AND policy_row.enforcement_phase_name = 'Enforced'
                       FOR SHARE;
                    IF FOUND THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: the legacy attachment set is written once, before document security enforcement is activated' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_document_security_legacy_attachment_insert
                    BEFORE INSERT ON authority.document_security_legacy_attachments
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_document_security_legacy_attachment_insert();
                REVOKE ALL ON FUNCTION authority.guard_document_security_legacy_attachment_insert() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS trg_document_security_legacy_attachment_insert ON authority.document_security_legacy_attachments;
                DROP FUNCTION IF EXISTS authority.guard_document_security_legacy_attachment_insert();
                """);
        }
    }
}
