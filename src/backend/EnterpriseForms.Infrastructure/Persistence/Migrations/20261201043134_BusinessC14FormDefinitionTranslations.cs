using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class BusinessC14FormDefinitionTranslations : Migration
    {
        /// <summary>
        /// Phase C14 (WP-0 §3.5, OD-C14-11 B): schema-owned guard of <c>form_definition_translations</c>. Identity, tenant, form, language
        /// and creation columns are immutable; removal is soft and final (a removed row never changes again, and a removal cannot be undone
        /// by clearing it: a later translation in the same language is a new row). No DELETE is granted to the runtime role. The runtime role
        /// cannot alter or drop this function (G08); a database administrator still can - these rows are unsigned and not verified at read
        /// time until G21 (WP-0 §3.9).
        /// </summary>
        private const string GuardSql = """
            CREATE FUNCTION public.form_definition_translations_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            BEGIN
                IF NEW.form_definition_translation_id IS DISTINCT FROM OLD.form_definition_translation_id OR NEW.tenant_id IS DISTINCT FROM OLD.tenant_id
                   OR NEW.form_definition_id IS DISTINCT FROM OLD.form_definition_id OR NEW.language_code IS DISTINCT FROM OLD.language_code
                   OR NEW.created_on IS DISTINCT FROM OLD.created_on OR NEW.created_by_user_id IS DISTINCT FROM OLD.created_by_user_id THEN
                    RAISE EXCEPTION 'FORM_DEFINITION_TRANSLATION_IDENTITY_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.translation_removed_on IS NOT NULL THEN
                    RAISE EXCEPTION 'FORM_DEFINITION_TRANSLATION_REMOVED_FINAL' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END;
            $guard$;
            CREATE TRIGGER trg_form_definition_translations_guard BEFORE UPDATE ON form_definition_translations
                FOR EACH ROW EXECUTE FUNCTION public.form_definition_translations_guard();

            REVOKE ALL ON FUNCTION public.form_definition_translations_guard() FROM PUBLIC;
            """;

        private const string DropGuardSql = "DROP TRIGGER IF EXISTS trg_form_definition_translations_guard ON form_definition_translations; DROP FUNCTION IF EXISTS public.form_definition_translations_guard();";

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "name_source_language_code",
                table: "form_definitions",
                type: "character varying(16)",
                maxLength: 16,
                nullable: false,
                defaultValue: "en");

            migrationBuilder.AddColumn<long>(
                name: "name_translations_revision",
                table: "form_definitions",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddUniqueConstraint(
                name: "uq_form_definitions_tenant_definition",
                table: "form_definitions",
                columns: new[] { "tenant_id", "form_definition_id" });

            migrationBuilder.CreateTable(
                name: "form_definition_translations",
                columns: table => new
                {
                    form_definition_translation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    language_code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    translated_form_definition_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    translated_form_definition_description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    translation_source_digest = table.Column<string>(type: "character(64)", nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    modified_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    translation_removed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    translation_removed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_form_definition_translations", x => x.form_definition_translation_id);
                    table.CheckConstraint("ck_form_definition_translations_description_present", "translated_form_definition_description IS NULL OR char_length(btrim(translated_form_definition_description)) > 0");
                    table.CheckConstraint("ck_form_definition_translations_language", "language_code IN ('en','fr','es','it','zh-Hans','de','pt','ar','hi','ru')");
                    table.CheckConstraint("ck_form_definition_translations_name_present", "char_length(btrim(translated_form_definition_name)) > 0");
                    table.CheckConstraint("ck_form_definition_translations_removal", "(translation_removed_on IS NULL) = (translation_removed_by_user_id IS NULL)");
                    table.CheckConstraint("ck_form_definition_translations_source_digest", "translation_source_digest ~ '^[0-9a-f]{64}$'");
                    table.ForeignKey(
                        name: "fk_form_definition_translations_definition",
                        columns: x => new { x.tenant_id, x.form_definition_id },
                        principalTable: "form_definitions",
                        principalColumns: new[] { "tenant_id", "form_definition_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_form_definition_translations_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_form_definitions_name_source_language",
                table: "form_definitions",
                sql: "name_source_language_code IN ('en','fr','es','it','zh-Hans','de','pt','ar','hi','ru')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_form_definitions_name_translations_revision_positive",
                table: "form_definitions",
                sql: "name_translations_revision >= 1");

            migrationBuilder.CreateIndex(
                name: "ix_form_definition_translations_tenant_definition",
                table: "form_definition_translations",
                columns: new[] { "tenant_id", "form_definition_id" });

            migrationBuilder.CreateIndex(
                name: "uq_form_definition_translations_active_language",
                table: "form_definition_translations",
                columns: new[] { "form_definition_id", "language_code" },
                unique: true,
                filter: "translation_removed_on IS NULL");

            migrationBuilder.Sql(GuardSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DropGuardSql);

            migrationBuilder.DropTable(
                name: "form_definition_translations");

            migrationBuilder.DropUniqueConstraint(
                name: "uq_form_definitions_tenant_definition",
                table: "form_definitions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_form_definitions_name_source_language",
                table: "form_definitions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_form_definitions_name_translations_revision_positive",
                table: "form_definitions");

            migrationBuilder.DropColumn(
                name: "name_source_language_code",
                table: "form_definitions");

            migrationBuilder.DropColumn(
                name: "name_translations_revision",
                table: "form_definitions");
        }
    }
}
