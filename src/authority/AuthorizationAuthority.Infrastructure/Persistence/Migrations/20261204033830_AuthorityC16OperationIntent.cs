using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC16OperationIntent : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "operation_intent_name",
                schema: "authority",
                table: "content_change_operations",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "restored_from_operation_id",
                schema: "authority",
                table: "content_change_operations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_content_operation_intent",
                schema: "authority",
                table: "content_change_operations",
                sql: "operation_intent_name IS NULL OR operation_intent_name IN ('Edit','Submit','Reopen','Archive','Unarchive','Restore')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_content_operation_restore_source",
                schema: "authority",
                table: "content_change_operations",
                sql: "(operation_intent_name IS NOT DISTINCT FROM 'Restore') = (restored_from_operation_id IS NOT NULL)");

            // Phase C16 AC-3: the stated intent and restore source are written once by the Prepare insert and never change.
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_content_operation_intent() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.operation_intent_name IS DISTINCT FROM OLD.operation_intent_name
                       OR NEW.restored_from_operation_id IS DISTINCT FROM OLD.restored_from_operation_id THEN
                        RAISE EXCEPTION 'C16: the intent of a content operation is immutable' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_content_operation_intent_guard
                    BEFORE UPDATE OF operation_intent_name, restored_from_operation_id ON authority.content_change_operations
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_content_operation_intent();
                REVOKE ALL ON FUNCTION authority.guard_content_operation_intent() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Development/Test only: a production rollback never runs Down.
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS trg_content_operation_intent_guard ON authority.content_change_operations;
                DROP FUNCTION IF EXISTS authority.guard_content_operation_intent();
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_content_operation_intent",
                schema: "authority",
                table: "content_change_operations");

            migrationBuilder.DropCheckConstraint(
                name: "ck_content_operation_restore_source",
                schema: "authority",
                table: "content_change_operations");

            migrationBuilder.DropColumn(
                name: "operation_intent_name",
                schema: "authority",
                table: "content_change_operations");

            migrationBuilder.DropColumn(
                name: "restored_from_operation_id",
                schema: "authority",
                table: "content_change_operations");
        }
    }
}
