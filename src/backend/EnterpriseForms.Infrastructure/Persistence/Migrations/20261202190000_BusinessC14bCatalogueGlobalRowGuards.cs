using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Phase C14b (delta review m12; lane L-BE-CAT hardening): a schema-owned guard so that no role other than the owner of the table (the
    /// migration identity) can INSERT, UPDATE or DELETE a global (null-tenant) row of <c>option_lists</c>, <c>option_list_items</c> (items of a
    /// global list), <c>list_option_dependencies</c> or <c>option_geographic_affinities</c>, nor insert a null-tenant dependency or affinity.
    /// The seeded global rows change only by a release migration. Detection stays with the build-compiled <c>reference-catalog/v1</c> digests
    /// (a database administrator who owns the tables can still change them, which the digests detect — never prevent). SQL only: the EF model
    /// is unchanged, so this migration has no target-model designer.
    /// </summary>
    [DbContext(typeof(BusinessDbContext))]
    [Migration("20261202190000_BusinessC14bCatalogueGlobalRowGuards")]
    public partial class BusinessC14bCatalogueGlobalRowGuards : Migration
    {
        private const string GuardSql = """
            CREATE FUNCTION public.catalog_global_row_write_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            DECLARE
                is_global boolean := false;
                owner_oid oid;
            BEGIN
                SELECT c.relowner INTO owner_oid FROM pg_catalog.pg_class c WHERE c.oid = TG_RELID;
                IF pg_catalog.pg_has_role(current_user, owner_oid, 'MEMBER') THEN
                    IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
                    RETURN NEW;
                END IF;
                IF TG_TABLE_NAME = 'option_list_items' THEN
                    IF TG_OP IN ('UPDATE', 'DELETE') THEN
                        SELECT (l.tenant_id IS NULL) INTO is_global FROM public.option_lists l WHERE l.option_list_id = OLD.option_list_id;
                    END IF;
                    IF NOT COALESCE(is_global, false) AND TG_OP IN ('INSERT', 'UPDATE') THEN
                        SELECT (l.tenant_id IS NULL) INTO is_global FROM public.option_lists l WHERE l.option_list_id = NEW.option_list_id;
                    END IF;
                ELSE
                    IF TG_OP IN ('UPDATE', 'DELETE') AND OLD.tenant_id IS NULL THEN
                        is_global := true;
                    END IF;
                    IF TG_OP IN ('INSERT', 'UPDATE') AND NEW.tenant_id IS NULL THEN
                        is_global := true;
                    END IF;
                END IF;
                IF COALESCE(is_global, false) THEN
                    RAISE EXCEPTION 'CATALOG_GLOBAL_ROW_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF TG_OP = 'DELETE' THEN RETURN OLD; END IF;
                RETURN NEW;
            END;
            $guard$;
            REVOKE ALL ON FUNCTION public.catalog_global_row_write_guard() FROM PUBLIC;
            CREATE TRIGGER trg_option_lists_global_row_guard BEFORE INSERT OR UPDATE OR DELETE ON option_lists
                FOR EACH ROW EXECUTE FUNCTION public.catalog_global_row_write_guard();
            CREATE TRIGGER trg_option_list_items_global_row_guard BEFORE INSERT OR UPDATE OR DELETE ON option_list_items
                FOR EACH ROW EXECUTE FUNCTION public.catalog_global_row_write_guard();
            CREATE TRIGGER trg_list_option_dependencies_global_row_guard BEFORE INSERT OR UPDATE OR DELETE ON list_option_dependencies
                FOR EACH ROW EXECUTE FUNCTION public.catalog_global_row_write_guard();
            CREATE TRIGGER trg_option_geographic_affinities_global_row_guard BEFORE INSERT OR UPDATE OR DELETE ON option_geographic_affinities
                FOR EACH ROW EXECUTE FUNCTION public.catalog_global_row_write_guard();
            """;

        private const string DropGuardSql = """
            DROP TRIGGER IF EXISTS trg_option_geographic_affinities_global_row_guard ON option_geographic_affinities;
            DROP TRIGGER IF EXISTS trg_list_option_dependencies_global_row_guard ON list_option_dependencies;
            DROP TRIGGER IF EXISTS trg_option_list_items_global_row_guard ON option_list_items;
            DROP TRIGGER IF EXISTS trg_option_lists_global_row_guard ON option_lists;
            DROP FUNCTION IF EXISTS public.catalog_global_row_write_guard();
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);
            migrationBuilder.Sql(GuardSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            ArgumentNullException.ThrowIfNull(migrationBuilder);
            migrationBuilder.Sql(DropGuardSql);
        }
    }
}
