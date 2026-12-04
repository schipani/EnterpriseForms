using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessC16FieldConcepts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "field_concept_id",
                table: "field_definitions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "field_concepts",
                columns: table => new
                {
                    field_concept_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    concept_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    concept_display_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    concept_description = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    concept_data_type = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    concept_lifecycle_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    field_concept_revision = table.Column<long>(type: "bigint", nullable: false, defaultValue: 1L),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    modified_by_user_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_field_concepts", x => x.field_concept_id);
                    table.CheckConstraint("ck_field_concepts_data_type", "concept_data_type IN ('String','Integer','Decimal','Date','DateTime','Boolean')");
                    table.CheckConstraint("ck_field_concepts_key", "concept_key ~ '^[a-z][a-z0-9_]{0,63}$'");
                    table.CheckConstraint("ck_field_concepts_lifecycle", "concept_lifecycle_status IN ('Active','Retired')");
                    table.CheckConstraint("ck_field_concepts_revision_positive", "field_concept_revision >= 1");
                    table.ForeignKey(
                        name: "fk_field_concepts_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_field_definitions_field_concept",
                table: "field_definitions",
                column: "field_concept_id",
                filter: "field_concept_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "uq_field_concepts_tenant_key",
                table: "field_concepts",
                columns: new[] { "tenant_id", "concept_key" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_field_definitions_field_concept",
                table: "field_definitions",
                column: "field_concept_id",
                principalTable: "field_concepts",
                principalColumn: "field_concept_id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_field_definitions_field_concept",
                table: "field_definitions");

            migrationBuilder.DropTable(
                name: "field_concepts");

            migrationBuilder.DropIndex(
                name: "ix_field_definitions_field_concept",
                table: "field_definitions");

            migrationBuilder.DropColumn(
                name: "field_concept_id",
                table: "field_definitions");
        }
    }
}
