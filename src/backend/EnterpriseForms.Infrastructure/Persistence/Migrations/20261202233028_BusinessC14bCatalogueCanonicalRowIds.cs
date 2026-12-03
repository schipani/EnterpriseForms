using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Phase C14b (AI review B-3; lane L-BE-FIX): the canonical identifier of a keyed catalogue row version. The organization-catalog/v1 body
    /// (and so the Authority digest) carries a list configuration, dependency or affinity by an identifier; an ordinary command stages a new
    /// row version whose own id IS that identifier (column null). A rebuild from an Authority-held body (operator reconciliation, a new
    /// organization's defaults) stages FRESH row versions (new ids) that carry the body's identifier here, so a tampered or superseded version
    /// holding that identifier as its primary key can no longer block the rebuild. Additive, nullable; the payload guard makes it immutable
    /// like every other payload column. No seeded (global) row changes (the generated no-op seed updates were removed: global rows are
    /// immutable for every role).
    /// </summary>
    public partial class BusinessC14bCatalogueCanonicalRowIds : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "canonical_organization_list_configuration_id",
                table: "organization_list_configurations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "canonical_option_geographic_affinity_id",
                table: "option_geographic_affinities",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "canonical_list_option_dependency_id",
                table: "list_option_dependencies",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "canonical_organization_list_configuration_id",
                table: "organization_list_configurations");

            migrationBuilder.DropColumn(
                name: "canonical_option_geographic_affinity_id",
                table: "option_geographic_affinities");

            migrationBuilder.DropColumn(
                name: "canonical_list_option_dependency_id",
                table: "list_option_dependencies");
        }
    }
}
