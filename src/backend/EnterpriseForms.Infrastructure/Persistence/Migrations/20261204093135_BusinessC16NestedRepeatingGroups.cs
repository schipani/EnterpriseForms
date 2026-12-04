using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessC16NestedRepeatingGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "uq_form_record_group_revisions_position",
                table: "form_record_group_revisions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_form_record_group_revisions_no_nesting",
                table: "form_record_group_revisions");

            migrationBuilder.AddColumn<Guid>(
                name: "parent_group_definition_id",
                table: "group_definitions",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_group_definitions_parent",
                table: "group_definitions",
                column: "parent_group_definition_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_group_definitions_parent_not_self",
                table: "group_definitions",
                sql: "parent_group_definition_id IS NULL OR parent_group_definition_id <> group_definition_id");

            migrationBuilder.CreateIndex(
                name: "uq_form_record_group_revisions_position",
                table: "form_record_group_revisions",
                columns: new[] { "content_change_operation_id", "form_record_id", "group_definition_id", "parent_form_record_group_id", "group_sort_order" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.AddCheckConstraint(
                name: "ck_form_record_group_revisions_parent_not_self",
                table: "form_record_group_revisions",
                sql: "parent_form_record_group_id IS NULL OR parent_form_record_group_id <> form_record_group_id");

            migrationBuilder.AddForeignKey(
                name: "fk_group_definitions_parent",
                table: "group_definitions",
                column: "parent_group_definition_id",
                principalTable: "group_definitions",
                principalColumn: "group_definition_id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_group_definitions_parent",
                table: "group_definitions");

            migrationBuilder.DropIndex(
                name: "ix_group_definitions_parent",
                table: "group_definitions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_group_definitions_parent_not_self",
                table: "group_definitions");

            migrationBuilder.DropIndex(
                name: "uq_form_record_group_revisions_position",
                table: "form_record_group_revisions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_form_record_group_revisions_parent_not_self",
                table: "form_record_group_revisions");

            migrationBuilder.DropColumn(
                name: "parent_group_definition_id",
                table: "group_definitions");

            migrationBuilder.CreateIndex(
                name: "uq_form_record_group_revisions_position",
                table: "form_record_group_revisions",
                columns: new[] { "content_change_operation_id", "form_record_id", "group_definition_id", "group_sort_order" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_form_record_group_revisions_no_nesting",
                table: "form_record_group_revisions",
                sql: "parent_form_record_group_id IS NULL");
        }
    }
}
