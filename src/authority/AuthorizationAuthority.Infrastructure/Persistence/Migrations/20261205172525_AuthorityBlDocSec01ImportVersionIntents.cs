using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// BL-DOCSEC-01 DS-1 (C-253 review 2, B-m5): an Import intent may also be a later version of an imported attachment, bound to its
    /// replaced accepted version (<c>replaced_attachment_version_number &gt;= 1</c>) and to the Authority-held import evidence, instead of a
    /// Replacement intent bound to a business-held digest. Only the shape check changes; every other kind keeps its shape. No data change,
    /// no new privilege, no trigger or function.
    /// </summary>
    public partial class AuthorityBlDocSec01ImportVersionIntents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_document_attachment_intent_shape",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.AddCheckConstraint(
                name: "ck_document_attachment_intent_shape",
                schema: "authority",
                table: "document_attachment_intents",
                sql: "(intent_kind_name = 'NewDocument' AND intent_token_digest IS NOT NULL AND replaced_attachment_version_number IS NULL AND restore_source_file_attachment_id IS NULL AND import_authorization_id IS NULL) OR (intent_kind_name = 'Replacement' AND intent_token_digest IS NOT NULL AND replaced_attachment_version_number >= 1 AND restore_source_file_attachment_id IS NULL AND import_authorization_id IS NULL) OR (intent_kind_name = 'Restore' AND intent_token_digest IS NULL AND bound_content_sha256 IS NOT NULL AND restore_source_file_attachment_id IS NOT NULL AND restore_source_attachment_version_number >= 1 AND import_authorization_id IS NULL) OR (intent_kind_name = 'Import' AND intent_token_digest IS NULL AND bound_content_sha256 IS NOT NULL AND (replaced_attachment_version_number IS NULL OR replaced_attachment_version_number >= 1) AND import_authorization_id IS NOT NULL AND import_manifest_digest IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_document_attachment_intent_shape",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.AddCheckConstraint(
                name: "ck_document_attachment_intent_shape",
                schema: "authority",
                table: "document_attachment_intents",
                sql: "(intent_kind_name = 'NewDocument' AND intent_token_digest IS NOT NULL AND replaced_attachment_version_number IS NULL AND restore_source_file_attachment_id IS NULL AND import_authorization_id IS NULL) OR (intent_kind_name = 'Replacement' AND intent_token_digest IS NOT NULL AND replaced_attachment_version_number >= 1 AND restore_source_file_attachment_id IS NULL AND import_authorization_id IS NULL) OR (intent_kind_name = 'Restore' AND intent_token_digest IS NULL AND bound_content_sha256 IS NOT NULL AND restore_source_file_attachment_id IS NOT NULL AND restore_source_attachment_version_number >= 1 AND import_authorization_id IS NULL) OR (intent_kind_name = 'Import' AND intent_token_digest IS NULL AND bound_content_sha256 IS NOT NULL AND replaced_attachment_version_number IS NULL AND import_authorization_id IS NOT NULL AND import_manifest_digest IS NOT NULL)");
        }
    }
}
