using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <summary>C16-AIR-R02: the write-once first encryption upgrade of each field (bounds field-history dispositions).</summary>
    public partial class AuthorityC16FirstProtectionUpgrade : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "field_protection_first_upgrades",
                schema: "authority",
                columns: table => new
                {
                    field_protection_first_upgrade_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    field_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_definition_id = table.Column<Guid>(type: "uuid", nullable: true),
                    first_upgraded_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    first_upgrade_security_command_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_field_protection_first_upgrades", x => x.field_protection_first_upgrade_id);
                    table.ForeignKey(
                        name: "fk_field_protection_first_upgrade_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "uq_field_protection_first_upgrade_field",
                schema: "authority",
                table: "field_protection_first_upgrades",
                columns: new[] { "organization_id", "field_definition_id" },
                unique: true);

            // C16-AIR-R02: write-once (no UPDATE; the runtime holds no DELETE). Existing requirements are seeded from their current registration
            // time: a requirement re-published before this migration keeps that later time (a pre-production residual, recorded in the report).
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_field_protection_first_upgrade_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    RAISE EXCEPTION 'C16: the first protection upgrade of a field is write-once' USING ERRCODE = 'check_violation';
                END
                $$;
                REVOKE ALL ON FUNCTION authority.guard_field_protection_first_upgrade_update() FROM PUBLIC;
                CREATE TRIGGER trg_field_protection_first_upgrade_update
                    BEFORE UPDATE ON authority.field_protection_first_upgrades
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_field_protection_first_upgrade_update();

                INSERT INTO authority.field_protection_first_upgrades
                    (field_protection_first_upgrade_id, organization_id, field_definition_id, form_definition_id, first_upgraded_on, first_upgrade_security_command_id)
                SELECT r.authority_resource_id, r.organization_id, r.resource_entity_id, r.parent_resource_entity_id, r.resource_registered_on, r.registered_by_security_command_id
                FROM authority.authority_resources r
                WHERE r.resource_type_name = 'field_protection_requirement'
                ON CONFLICT (organization_id, field_definition_id) DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_field_protection_first_upgrade_update ON authority.field_protection_first_upgrades; DROP FUNCTION IF EXISTS authority.guard_field_protection_first_upgrade_update();");

            migrationBuilder.DropTable(
                name: "field_protection_first_upgrades",
                schema: "authority");
        }
    }
}
