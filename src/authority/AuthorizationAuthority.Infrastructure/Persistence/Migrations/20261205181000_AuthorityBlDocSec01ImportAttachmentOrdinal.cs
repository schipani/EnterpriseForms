using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// BL-DOCSEC-01 DS-1 (C-253 AI review N-2): an Import intent records the approved manifest document (ordinal) it is bound to. A partial
    /// unique index lets each (document, version) of an import, record and field be consumed once (NULLS NOT DISTINCT, so two attachments
    /// cannot both consume one document's version 1); intents registered before the column existed keep a null ordinal and are not covered.
    /// Additive only: one nullable column, one index, one check constraint; no data change, no privilege, trigger or function.
    /// </summary>
    public partial class AuthorityBlDocSec01ImportAttachmentOrdinal : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "import_attachment_ordinal",
                schema: "authority",
                table: "document_attachment_intents",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "uq_document_attachment_intent_import_document",
                schema: "authority",
                table: "document_attachment_intents",
                columns: new[] { "organization_id", "import_authorization_id", "form_record_id", "field_definition_id", "import_attachment_ordinal", "replaced_attachment_version_number" },
                unique: true,
                filter: "intent_state_name = 'Consumed' AND import_attachment_ordinal IS NOT NULL")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.AddCheckConstraint(
                name: "ck_document_attachment_intent_import_ordinal",
                schema: "authority",
                table: "document_attachment_intents",
                sql: "import_attachment_ordinal IS NULL OR (intent_kind_name = 'Import' AND import_attachment_ordinal >= 0)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "uq_document_attachment_intent_import_document",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.DropCheckConstraint(
                name: "ck_document_attachment_intent_import_ordinal",
                schema: "authority",
                table: "document_attachment_intents");

            migrationBuilder.DropColumn(
                name: "import_attachment_ordinal",
                schema: "authority",
                table: "document_attachment_intents");
        }
    }
}
