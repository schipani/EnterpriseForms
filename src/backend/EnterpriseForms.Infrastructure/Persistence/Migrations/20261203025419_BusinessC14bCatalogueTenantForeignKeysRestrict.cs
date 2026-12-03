using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Phase C14b (AI backend review minor 9; lane L-BE-FIX): one deliberate delete behaviour for the tenant foreign keys of the C14b catalogue
    /// tables — RESTRICT. Row versions, change records and settings candidates are history: deleting a tenant must never silently cascade them
    /// away (organization offboarding, PB-13, disposes of them explicitly). Previously the non-nullable keys cascaded and the nullable ones
    /// were NO ACTION. Constraint names unchanged.
    /// </summary>
    public partial class BusinessC14bCatalogueTenantForeignKeysRestrict : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_list_option_dependencies_tenant",
                table: "list_option_dependencies");

            migrationBuilder.DropForeignKey(
                name: "fk_option_geographic_affinities_tenant",
                table: "option_geographic_affinities");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_catalog_changes_tenant",
                table: "organization_catalog_changes");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_catalog_option_policies_tenant",
                table: "organization_catalog_option_policies");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_list_configurations_tenant",
                table: "organization_list_configurations");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_setting_candidates_tenant",
                table: "organization_setting_candidates");

            migrationBuilder.AddForeignKey(
                name: "fk_list_option_dependencies_tenant",
                table: "list_option_dependencies",
                column: "tenant_id",
                principalTable: "tenants",
                principalColumn: "tenant_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_option_geographic_affinities_tenant",
                table: "option_geographic_affinities",
                column: "tenant_id",
                principalTable: "tenants",
                principalColumn: "tenant_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_organization_catalog_changes_tenant",
                table: "organization_catalog_changes",
                column: "tenant_id",
                principalTable: "tenants",
                principalColumn: "tenant_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_organization_catalog_option_policies_tenant",
                table: "organization_catalog_option_policies",
                column: "tenant_id",
                principalTable: "tenants",
                principalColumn: "tenant_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_organization_list_configurations_tenant",
                table: "organization_list_configurations",
                column: "tenant_id",
                principalTable: "tenants",
                principalColumn: "tenant_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_organization_setting_candidates_tenant",
                table: "organization_setting_candidates",
                column: "tenant_id",
                principalTable: "tenants",
                principalColumn: "tenant_id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_list_option_dependencies_tenant",
                table: "list_option_dependencies");

            migrationBuilder.DropForeignKey(
                name: "fk_option_geographic_affinities_tenant",
                table: "option_geographic_affinities");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_catalog_changes_tenant",
                table: "organization_catalog_changes");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_catalog_option_policies_tenant",
                table: "organization_catalog_option_policies");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_list_configurations_tenant",
                table: "organization_list_configurations");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_setting_candidates_tenant",
                table: "organization_setting_candidates");

            migrationBuilder.AddForeignKey(
                name: "fk_list_option_dependencies_tenant",
                table: "list_option_dependencies",
                column: "tenant_id",
                principalTable: "tenants",
                principalColumn: "tenant_id");

            migrationBuilder.AddForeignKey(
                name: "fk_option_geographic_affinities_tenant",
                table: "option_geographic_affinities",
                column: "tenant_id",
                principalTable: "tenants",
                principalColumn: "tenant_id");

            migrationBuilder.AddForeignKey(
                name: "fk_organization_catalog_changes_tenant",
                table: "organization_catalog_changes",
                column: "tenant_id",
                principalTable: "tenants",
                principalColumn: "tenant_id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_organization_catalog_option_policies_tenant",
                table: "organization_catalog_option_policies",
                column: "tenant_id",
                principalTable: "tenants",
                principalColumn: "tenant_id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_organization_list_configurations_tenant",
                table: "organization_list_configurations",
                column: "tenant_id",
                principalTable: "tenants",
                principalColumn: "tenant_id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "fk_organization_setting_candidates_tenant",
                table: "organization_setting_candidates",
                column: "tenant_id",
                principalTable: "tenants",
                principalColumn: "tenant_id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
