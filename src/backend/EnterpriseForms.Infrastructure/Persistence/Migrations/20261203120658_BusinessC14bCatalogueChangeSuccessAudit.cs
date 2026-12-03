using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Phase C14b (AI re-review m-D; lane L-FINAL-FIX): the business success audit envelope of a catalogue change, written once when the change
    /// is staged (insert only: the schema-owned <c>organization_catalog_changes_guard</c> keeps every column outside the state columns
    /// immutable, and the runtime role has no column UPDATE on it). Whichever switch makes the change current — the request itself or the
    /// recovery reconciler — emits it in the switch transaction, so a change completed by recovery is audited exactly once. Nullable: older
    /// records and operator reconciliation rebuilds carry none.
    /// </summary>
    public partial class BusinessC14bCatalogueChangeSuccessAudit : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "success_audit_entries_json",
                table: "organization_catalog_changes",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_organization_catalog_changes_success_audit",
                table: "organization_catalog_changes",
                sql: "success_audit_entries_json IS NULL OR jsonb_typeof(success_audit_entries_json) = 'object'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_organization_catalog_changes_success_audit",
                table: "organization_catalog_changes");

            migrationBuilder.DropColumn(
                name: "success_audit_entries_json",
                table: "organization_catalog_changes");
        }
    }
}
