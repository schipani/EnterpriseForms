using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC16FormArchive : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_resource_lifecycle_state",
                schema: "authority",
                table: "authority_resources");

            migrationBuilder.AddCheckConstraint(
                name: "ck_resource_lifecycle_state",
                schema: "authority",
                table: "authority_resources",
                sql: "resource_lifecycle_state IN ('Registered','Active','Revoked','Quarantined') OR (resource_type_name = 'record_share' AND resource_lifecycle_state IN ('Expired','Invalidated')) OR (resource_type_name = 'form_definition' AND resource_lifecycle_state = 'Archived') OR (resource_type_name = 'form_record' AND resource_lifecycle_state = 'Abandoned')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_resource_lifecycle_state",
                schema: "authority",
                table: "authority_resources");

            migrationBuilder.AddCheckConstraint(
                name: "ck_resource_lifecycle_state",
                schema: "authority",
                table: "authority_resources",
                sql: "resource_lifecycle_state IN ('Registered','Active','Revoked','Quarantined') OR (resource_type_name = 'record_share' AND resource_lifecycle_state IN ('Expired','Invalidated')) OR (resource_type_name = 'form_record' AND resource_lifecycle_state = 'Abandoned')");
        }
    }
}
