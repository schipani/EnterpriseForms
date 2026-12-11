using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// BL-DOCSEC-01 DS-1 (C-253 AI review, items 1 and 2). An Import intent records what bound a later imported version
    /// (<c>import_binding_basis_name</c>: <c>ProducerChain</c> or <c>Phase1Fallback</c>; null for a first version, every other kind and every
    /// intent registered before this migration), so that Commit can refuse a Phase 1 fallback once enforcement is active. The intent guard is
    /// replaced (same trigger, same function name) so that <c>import_attachment_ordinal</c> and the new basis are frozen like every other
    /// registered binding column. The function keeps <c>SET search_path = pg_catalog, pg_temp</c>, runs with its caller's rights (never its owner's) and is not executable
    /// by PUBLIC. No data change, no new privilege. Down restores the DS-1 guard exactly and drops the column and its check.
    /// </summary>
    public partial class AuthorityBlDocSec01ImportBindingBasis : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "import_binding_basis_name",
                schema: "authority",
                table: "document_attachment_intents",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_document_attachment_intent_import_binding_basis",
                schema: "authority",
                table: "document_attachment_intents",
                sql: "import_binding_basis_name IS NULL OR (intent_kind_name = 'Import' AND replaced_attachment_version_number IS NOT NULL AND import_binding_basis_name IN ('ProducerChain','Phase1Fallback'))");

            // The intent guard, with the import document ordinal and the binding basis frozen like the other registered columns.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION authority.guard_document_attachment_intent_transition() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF OLD.intent_state_name <> 'Open' THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a % document intent is final', OLD.intent_state_name USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.document_attachment_intent_id IS DISTINCT FROM OLD.document_attachment_intent_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.form_record_id IS DISTINCT FROM OLD.form_record_id
                       OR NEW.form_definition_id IS DISTINCT FROM OLD.form_definition_id
                       OR NEW.field_definition_id IS DISTINCT FROM OLD.field_definition_id
                       OR NEW.file_attachment_id IS DISTINCT FROM OLD.file_attachment_id
                       OR NEW.intent_kind_name IS DISTINCT FROM OLD.intent_kind_name
                       OR NEW.upload_session_reference IS DISTINCT FROM OLD.upload_session_reference
                       OR NEW.intended_document_security_level IS DISTINCT FROM OLD.intended_document_security_level
                       OR NEW.intent_creator_user_id IS DISTINCT FROM OLD.intent_creator_user_id
                       OR NEW.declared_content_size_bytes IS DISTINCT FROM OLD.declared_content_size_bytes
                       OR NEW.intent_token_digest IS DISTINCT FROM OLD.intent_token_digest
                       OR NEW.replaced_attachment_version_number IS DISTINCT FROM OLD.replaced_attachment_version_number
                       OR NEW.restore_source_file_attachment_id IS DISTINCT FROM OLD.restore_source_file_attachment_id
                       OR NEW.restore_source_attachment_version_number IS DISTINCT FROM OLD.restore_source_attachment_version_number
                       OR NEW.import_authorization_id IS DISTINCT FROM OLD.import_authorization_id
                       OR NEW.import_manifest_digest IS DISTINCT FROM OLD.import_manifest_digest
                       OR NEW.import_attachment_ordinal IS DISTINCT FROM OLD.import_attachment_ordinal
                       OR NEW.import_binding_basis_name IS DISTINCT FROM OLD.import_binding_basis_name
                       OR NEW.intent_authorization_revision IS DISTINCT FROM OLD.intent_authorization_revision
                       OR NEW.intent_created_on IS DISTINCT FROM OLD.intent_created_on
                       OR NEW.intent_expires_on IS DISTINCT FROM OLD.intent_expires_on THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a document intent keeps what it was registered with' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.bound_content_sha256 IS NOT NULL AND NEW.bound_content_sha256 IS DISTINCT FROM OLD.bound_content_sha256 THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a document intent is bound to its content once' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                REVOKE ALL ON FUNCTION authority.guard_document_attachment_intent_transition() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The DS-1 guard as it was before this migration (20261205151807).
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION authority.guard_document_attachment_intent_transition() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF OLD.intent_state_name <> 'Open' THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a % document intent is final', OLD.intent_state_name USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.document_attachment_intent_id IS DISTINCT FROM OLD.document_attachment_intent_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.form_record_id IS DISTINCT FROM OLD.form_record_id
                       OR NEW.form_definition_id IS DISTINCT FROM OLD.form_definition_id
                       OR NEW.field_definition_id IS DISTINCT FROM OLD.field_definition_id
                       OR NEW.file_attachment_id IS DISTINCT FROM OLD.file_attachment_id
                       OR NEW.intent_kind_name IS DISTINCT FROM OLD.intent_kind_name
                       OR NEW.upload_session_reference IS DISTINCT FROM OLD.upload_session_reference
                       OR NEW.intended_document_security_level IS DISTINCT FROM OLD.intended_document_security_level
                       OR NEW.intent_creator_user_id IS DISTINCT FROM OLD.intent_creator_user_id
                       OR NEW.declared_content_size_bytes IS DISTINCT FROM OLD.declared_content_size_bytes
                       OR NEW.intent_token_digest IS DISTINCT FROM OLD.intent_token_digest
                       OR NEW.replaced_attachment_version_number IS DISTINCT FROM OLD.replaced_attachment_version_number
                       OR NEW.restore_source_file_attachment_id IS DISTINCT FROM OLD.restore_source_file_attachment_id
                       OR NEW.restore_source_attachment_version_number IS DISTINCT FROM OLD.restore_source_attachment_version_number
                       OR NEW.import_authorization_id IS DISTINCT FROM OLD.import_authorization_id
                       OR NEW.import_manifest_digest IS DISTINCT FROM OLD.import_manifest_digest
                       OR NEW.intent_authorization_revision IS DISTINCT FROM OLD.intent_authorization_revision
                       OR NEW.intent_created_on IS DISTINCT FROM OLD.intent_created_on
                       OR NEW.intent_expires_on IS DISTINCT FROM OLD.intent_expires_on THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a document intent keeps what it was registered with' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.bound_content_sha256 IS NOT NULL AND NEW.bound_content_sha256 IS DISTINCT FROM OLD.bound_content_sha256 THEN
                        RAISE EXCEPTION 'BL-DOCSEC-01: a document intent is bound to its content once' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                REVOKE ALL ON FUNCTION authority.guard_document_attachment_intent_transition() FROM PUBLIC;
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_document_attachment_intent_import_binding_basis",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.DropColumn(
                name: "import_binding_basis_name",
                schema: "authority",
                table: "document_attachment_intents");
        }
    }
}
