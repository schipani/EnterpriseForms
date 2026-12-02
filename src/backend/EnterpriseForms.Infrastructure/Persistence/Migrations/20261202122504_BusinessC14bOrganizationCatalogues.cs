using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace EnterpriseForms.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Phase C14b (WP-0 §3.1–§3.3, §3.7, §5; delta review M5, M7, m12): global reference catalogues (seeded, build-verified, read-only
    /// for the runtime role), Authority-headed organization catalogue tables with staged row versions, global-list support on the C2 option
    /// lists, the organization default region and natural-key foreign keys from <c>organization_settings</c>. Existing organizations get no
    /// policy rows (absent = enabled).
    /// </summary>
    public partial class BusinessC14bOrganizationCatalogues : Migration
    {
        /// <summary>
        /// Schema-owned guards (G08: the runtime role can neither alter nor drop them; a database administrator still can, which the
        /// Authority heads and the compiled reference digests detect - never prevent).
        /// <list type="bullet">
        /// <item><c>organization_catalog_row_version_guard</c> on the four headed row-version tables: a row version's payload and identity
        /// never change; only the state, the retiring change and the resolution time may, along Staged→Effective|Abandoned and
        /// Effective→Superseded; the retiring change may be set or released only while the version stays Effective; global seeded rows
        /// (null tenant) never change. Abandoned candidates are tombstoned by state, never deleted (no DELETE is granted).</item>
        /// <item><c>organization_catalog_changes_guard</c> and <c>organization_setting_candidates_guard</c>: identity immutable, states
        /// forward-only (a change: Staged→Registered|Abandoned|RecoveryBlocked; a candidate: Staged→Registered|Abandoned).</item>
        /// <item><c>list_option_dependencies_scope_guard</c> (insert): parent and child are items of different lists; a global edge links
        /// two global lists; an organization edge links lists that are global or the organization's own.</item>
        /// </list>
        /// </summary>
        private const string GuardSql = """
            CREATE FUNCTION public.organization_catalog_row_version_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            DECLARE
                mutable_columns text[] := ARRAY['row_version_state_name', 'retired_by_organization_catalog_change_id', 'row_version_resolved_on'];
            BEGIN
                IF OLD.tenant_id IS NULL THEN
                    RAISE EXCEPTION 'CATALOG_GLOBAL_ROW_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF (to_jsonb(NEW) - mutable_columns) IS DISTINCT FROM (to_jsonb(OLD) - mutable_columns) THEN
                    RAISE EXCEPTION 'CATALOG_ROW_VERSION_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF NEW.row_version_state_name IS DISTINCT FROM OLD.row_version_state_name THEN
                    IF NOT ((OLD.row_version_state_name = 'Staged' AND NEW.row_version_state_name IN ('Effective', 'Abandoned'))
                            OR (OLD.row_version_state_name = 'Effective' AND NEW.row_version_state_name = 'Superseded')) THEN
                        RAISE EXCEPTION 'CATALOG_ROW_VERSION_TRANSITION' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.row_version_state_name = 'Effective' AND NEW.retired_by_organization_catalog_change_id IS DISTINCT FROM OLD.retired_by_organization_catalog_change_id THEN
                        RAISE EXCEPTION 'CATALOG_ROW_VERSION_RETIREMENT' USING ERRCODE = 'check_violation';
                    END IF;
                ELSIF OLD.row_version_state_name <> 'Effective' AND (NEW.retired_by_organization_catalog_change_id IS DISTINCT FROM OLD.retired_by_organization_catalog_change_id
                        OR NEW.row_version_resolved_on IS DISTINCT FROM OLD.row_version_resolved_on) THEN
                    RAISE EXCEPTION 'CATALOG_ROW_VERSION_FINAL' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END;
            $guard$;
            REVOKE ALL ON FUNCTION public.organization_catalog_row_version_guard() FROM PUBLIC;
            CREATE TRIGGER trg_organization_catalog_option_policies_guard BEFORE UPDATE ON organization_catalog_option_policies
                FOR EACH ROW EXECUTE FUNCTION public.organization_catalog_row_version_guard();
            CREATE TRIGGER trg_organization_list_configurations_guard BEFORE UPDATE ON organization_list_configurations
                FOR EACH ROW EXECUTE FUNCTION public.organization_catalog_row_version_guard();
            CREATE TRIGGER trg_list_option_dependencies_guard BEFORE UPDATE ON list_option_dependencies
                FOR EACH ROW EXECUTE FUNCTION public.organization_catalog_row_version_guard();
            CREATE TRIGGER trg_option_geographic_affinities_guard BEFORE UPDATE ON option_geographic_affinities
                FOR EACH ROW EXECUTE FUNCTION public.organization_catalog_row_version_guard();

            CREATE FUNCTION public.organization_catalog_changes_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            DECLARE
                mutable_columns text[] := ARRAY['change_state_name', 'authority_security_command_id', 'change_resolved_on', 'change_resolved_by_user_id'];
            BEGIN
                IF (to_jsonb(NEW) - mutable_columns) IS DISTINCT FROM (to_jsonb(OLD) - mutable_columns) THEN
                    RAISE EXCEPTION 'CATALOG_CHANGE_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.authority_security_command_id IS NOT NULL AND NEW.authority_security_command_id IS DISTINCT FROM OLD.authority_security_command_id THEN
                    RAISE EXCEPTION 'CATALOG_CHANGE_COMMAND_FINAL' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.change_state_name <> 'Staged' AND (NEW.change_state_name IS DISTINCT FROM OLD.change_state_name
                        OR NEW.change_resolved_on IS DISTINCT FROM OLD.change_resolved_on OR NEW.change_resolved_by_user_id IS DISTINCT FROM OLD.change_resolved_by_user_id) THEN
                    RAISE EXCEPTION 'CATALOG_CHANGE_FINAL' USING ERRCODE = 'check_violation';
                END IF;
                IF NEW.change_state_name IS DISTINCT FROM OLD.change_state_name AND NEW.change_state_name NOT IN ('Registered', 'Abandoned', 'RecoveryBlocked') THEN
                    RAISE EXCEPTION 'CATALOG_CHANGE_TRANSITION' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END;
            $guard$;
            REVOKE ALL ON FUNCTION public.organization_catalog_changes_guard() FROM PUBLIC;
            CREATE TRIGGER trg_organization_catalog_changes_guard BEFORE UPDATE ON organization_catalog_changes
                FOR EACH ROW EXECUTE FUNCTION public.organization_catalog_changes_guard();

            CREATE FUNCTION public.organization_setting_candidates_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            DECLARE
                mutable_columns text[] := ARRAY['candidate_state_name', 'candidate_resolved_on'];
            BEGIN
                IF (to_jsonb(NEW) - mutable_columns) IS DISTINCT FROM (to_jsonb(OLD) - mutable_columns) THEN
                    RAISE EXCEPTION 'ORGANIZATION_SETTING_CANDIDATE_IMMUTABLE' USING ERRCODE = 'check_violation';
                END IF;
                IF OLD.candidate_state_name <> 'Staged' AND (NEW.candidate_state_name IS DISTINCT FROM OLD.candidate_state_name OR NEW.candidate_resolved_on IS DISTINCT FROM OLD.candidate_resolved_on) THEN
                    RAISE EXCEPTION 'ORGANIZATION_SETTING_CANDIDATE_FINAL' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END;
            $guard$;
            REVOKE ALL ON FUNCTION public.organization_setting_candidates_guard() FROM PUBLIC;
            CREATE TRIGGER trg_organization_setting_candidates_guard BEFORE UPDATE ON organization_setting_candidates
                FOR EACH ROW EXECUTE FUNCTION public.organization_setting_candidates_guard();

            CREATE FUNCTION public.list_option_dependencies_scope_guard() RETURNS trigger
            LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
            DECLARE
                parent_list uuid; parent_tenant uuid; child_list uuid; child_tenant uuid;
            BEGIN
                SELECT i.option_list_id, l.tenant_id INTO parent_list, parent_tenant
                    FROM public.option_list_items i JOIN public.option_lists l ON l.option_list_id = i.option_list_id
                    WHERE i.option_list_item_id = NEW.parent_option_list_item_id;
                SELECT i.option_list_id, l.tenant_id INTO child_list, child_tenant
                    FROM public.option_list_items i JOIN public.option_lists l ON l.option_list_id = i.option_list_id
                    WHERE i.option_list_item_id = NEW.child_option_list_item_id;
                IF parent_list IS NULL OR child_list IS NULL OR parent_list = child_list
                   OR (NEW.tenant_id IS NULL AND (parent_tenant IS NOT NULL OR child_tenant IS NOT NULL))
                   OR (NEW.tenant_id IS NOT NULL AND ((parent_tenant IS NOT NULL AND parent_tenant <> NEW.tenant_id) OR (child_tenant IS NOT NULL AND child_tenant <> NEW.tenant_id))) THEN
                    RAISE EXCEPTION 'DEPENDENCY_SCOPE_INVALID' USING ERRCODE = 'check_violation';
                END IF;
                RETURN NEW;
            END;
            $guard$;
            REVOKE ALL ON FUNCTION public.list_option_dependencies_scope_guard() FROM PUBLIC;
            CREATE TRIGGER trg_list_option_dependencies_scope_guard BEFORE INSERT ON list_option_dependencies
                FOR EACH ROW EXECUTE FUNCTION public.list_option_dependencies_scope_guard();
            """;

        private const string DropGuardSql = """
            DROP TRIGGER IF EXISTS trg_list_option_dependencies_scope_guard ON list_option_dependencies;
            DROP FUNCTION IF EXISTS public.list_option_dependencies_scope_guard();
            DROP TRIGGER IF EXISTS trg_organization_setting_candidates_guard ON organization_setting_candidates;
            DROP FUNCTION IF EXISTS public.organization_setting_candidates_guard();
            DROP TRIGGER IF EXISTS trg_organization_catalog_changes_guard ON organization_catalog_changes;
            DROP FUNCTION IF EXISTS public.organization_catalog_changes_guard();
            DROP TRIGGER IF EXISTS trg_option_geographic_affinities_guard ON option_geographic_affinities;
            DROP TRIGGER IF EXISTS trg_list_option_dependencies_guard ON list_option_dependencies;
            DROP TRIGGER IF EXISTS trg_organization_list_configurations_guard ON organization_list_configurations;
            DROP TRIGGER IF EXISTS trg_organization_catalog_option_policies_guard ON organization_catalog_option_policies;
            DROP FUNCTION IF EXISTS public.organization_catalog_row_version_guard();
            """;

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_option_lists_tenant",
                table: "option_lists");

            migrationBuilder.DropIndex(
                name: "uq_option_lists_tenant_name",
                table: "option_lists");

            migrationBuilder.AddColumn<Guid>(
                name: "default_region_id",
                table: "organization_settings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "effective_organization_catalog_change_id",
                table: "organization_settings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "tenant_id",
                table: "option_lists",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<string>(
                name: "global_list_key",
                table: "option_lists",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "list_scope_name",
                table: "option_lists",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Organization");

            migrationBuilder.AddColumn<Guid>(
                name: "administrative_division_id",
                table: "option_list_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "country_id",
                table: "option_list_items",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddUniqueConstraint(
                name: "uq_option_list_items_list_item",
                table: "option_list_items",
                columns: new[] { "option_list_id", "option_list_item_id" });

            migrationBuilder.CreateTable(
                name: "date_format_presets",
                columns: table => new
                {
                    date_format_preset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    date_format_preset_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    intl_locale_tag = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    date_month_style_name = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    date_hour_cycle_code = table.Column<string>(type: "character varying(4)", maxLength: 4, nullable: false),
                    display_sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_preset_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_date_format_presets", x => x.date_format_preset_id);
                    table.UniqueConstraint("uq_date_format_presets_key", x => x.date_format_preset_key);
                    table.CheckConstraint("ck_date_format_presets_key", "date_format_preset_key ~ '^[a-z0-9][a-z0-9-]{0,31}$'");
                    table.CheckConstraint("ck_date_format_presets_options", "date_month_style_name IN ('2-digit','numeric','short','long') AND date_hour_cycle_code IN ('h11','h12','h23','h24') AND char_length(intl_locale_tag) > 0");
                    table.CheckConstraint("ck_date_format_presets_sort", "display_sort_order >= 0");
                });

            migrationBuilder.CreateTable(
                name: "geographic_regions",
                columns: table => new
                {
                    geographic_region_id = table.Column<Guid>(type: "uuid", nullable: false),
                    region_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    legacy_region_code = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    display_sort_order = table.Column<int>(type: "integer", nullable: false),
                    top_level_choice_sort_order = table.Column<int>(type: "integer", nullable: true),
                    is_region_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_geographic_regions", x => x.geographic_region_id);
                    table.CheckConstraint("ck_geographic_regions_code", "region_code ~ '^[A-Z][A-Z_]{1,31}$' AND char_length(legacy_region_code) > 0");
                    table.CheckConstraint("ck_geographic_regions_sort", "display_sort_order >= 0 AND (top_level_choice_sort_order IS NULL OR top_level_choice_sort_order >= 1)");
                });

            migrationBuilder.CreateTable(
                name: "number_format_presets",
                columns: table => new
                {
                    number_format_preset_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number_format_preset_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    intl_locale_tag = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    number_example_text = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    display_sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_preset_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_number_format_presets", x => x.number_format_preset_id);
                    table.UniqueConstraint("uq_number_format_presets_key", x => x.number_format_preset_key);
                    table.CheckConstraint("ck_number_format_presets_key", "number_format_preset_key ~ '^[a-z0-9][a-z0-9-]{0,31}$' AND char_length(intl_locale_tag) > 0");
                    table.CheckConstraint("ck_number_format_presets_sort", "display_sort_order >= 0");
                });

            migrationBuilder.CreateTable(
                name: "organization_catalog_changes",
                columns: table => new
                {
                    organization_catalog_change_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    catalog_change_kind_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    candidate_head_entries_json = table.Column<string>(type: "jsonb", nullable: false),
                    idempotency_key_digest = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    change_reason_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    change_state_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    authority_security_command_id = table.Column<Guid>(type: "uuid", nullable: true),
                    change_staged_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    change_staged_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    change_resolved_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    change_resolved_by_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_organization_catalog_changes", x => x.organization_catalog_change_id);
                    table.CheckConstraint("ck_organization_catalog_changes_entries", "jsonb_typeof(candidate_head_entries_json) = 'array' AND jsonb_array_length(candidate_head_entries_json) >= 1");
                    table.CheckConstraint("ck_organization_catalog_changes_idempotency", "idempotency_key_digest ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_organization_catalog_changes_kind", "catalog_change_kind_name IN ('OptionPolicies','ListConfigurations','ListDependencies','OptionAffinities','OrganizationDefaults','InitialOrganizationDefaults')");
                    table.CheckConstraint("ck_organization_catalog_changes_reason", "change_reason_text IS NULL OR char_length(btrim(change_reason_text)) > 0");
                    table.CheckConstraint("ck_organization_catalog_changes_resolution", "(change_state_name = 'Staged') = (change_resolved_on IS NULL)");
                    table.CheckConstraint("ck_organization_catalog_changes_state", "change_state_name IN ('Staged','Registered','Abandoned','RecoveryBlocked')");
                    table.ForeignKey(
                        name: "fk_organization_catalog_changes_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "supported_languages",
                columns: table => new
                {
                    supported_language_id = table.Column<Guid>(type: "uuid", nullable: false),
                    language_code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    native_language_name = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    display_sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_interface_language = table.Column<bool>(type: "boolean", nullable: false),
                    is_language_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_supported_languages", x => x.supported_language_id);
                    table.UniqueConstraint("uq_supported_languages_language_code", x => x.language_code);
                    table.CheckConstraint("ck_supported_languages_code", "language_code ~ '^[a-z]{2,3}(-[A-Z][a-z]{3})?$'");
                    table.CheckConstraint("ck_supported_languages_name", "char_length(native_language_name) > 0");
                    table.CheckConstraint("ck_supported_languages_sort", "display_sort_order >= 0");
                });

            migrationBuilder.CreateTable(
                name: "time_zone_catalog",
                columns: table => new
                {
                    time_zone_catalog_id = table.Column<Guid>(type: "uuid", nullable: false),
                    iana_time_zone_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    time_zone_sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_time_zone_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_time_zone_catalog", x => x.time_zone_catalog_id);
                    table.UniqueConstraint("uq_time_zone_catalog_iana_time_zone_id", x => x.iana_time_zone_id);
                    table.CheckConstraint("ck_time_zone_catalog_identifier", "iana_time_zone_id ~ '^[A-Za-z][A-Za-z0-9_+/-]{1,63}$'");
                    table.CheckConstraint("ck_time_zone_catalog_sort", "time_zone_sort_order >= 0");
                });

            migrationBuilder.CreateTable(
                name: "countries",
                columns: table => new
                {
                    country_id = table.Column<Guid>(type: "uuid", nullable: false),
                    country_code = table.Column<string>(type: "character(2)", fixedLength: true, maxLength: 2, nullable: false),
                    geographic_region_id = table.Column<Guid>(type: "uuid", nullable: true),
                    display_sort_order = table.Column<int>(type: "integer", nullable: false),
                    top_level_choice_sort_order = table.Column<int>(type: "integer", nullable: true),
                    is_country_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_countries", x => x.country_id);
                    table.UniqueConstraint("uq_countries_country_code", x => x.country_code);
                    table.CheckConstraint("ck_countries_code", "country_code ~ '^[A-Z]{2}$'");
                    table.CheckConstraint("ck_countries_sort", "display_sort_order >= 0 AND (top_level_choice_sort_order IS NULL OR top_level_choice_sort_order >= 1)");
                    table.ForeignKey(
                        name: "fk_countries_region",
                        column: x => x.geographic_region_id,
                        principalTable: "geographic_regions",
                        principalColumn: "geographic_region_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "list_option_dependencies",
                columns: table => new
                {
                    list_option_dependency_id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_option_list_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    child_option_list_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: true),
                    dependency_sort_order = table.Column<int>(type: "integer", nullable: false),
                    dependency_revision = table.Column<long>(type: "bigint", nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    row_version_state_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    staged_by_organization_catalog_change_id = table.Column<Guid>(type: "uuid", nullable: true),
                    retired_by_organization_catalog_change_id = table.Column<Guid>(type: "uuid", nullable: true),
                    row_version_resolved_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_list_option_dependencies", x => x.list_option_dependency_id);
                    table.CheckConstraint("ck_list_option_dependencies_not_self", "parent_option_list_item_id <> child_option_list_item_id");
                    table.CheckConstraint("ck_list_option_dependencies_row_version", "(tenant_id IS NULL AND row_version_state_name = 'Effective' AND staged_by_organization_catalog_change_id IS NULL AND retired_by_organization_catalog_change_id IS NULL) OR (tenant_id IS NOT NULL AND staged_by_organization_catalog_change_id IS NOT NULL AND (row_version_state_name <> 'Superseded' OR retired_by_organization_catalog_change_id IS NOT NULL) AND (row_version_state_name NOT IN ('Staged','Abandoned') OR retired_by_organization_catalog_change_id IS NULL) AND (retired_by_organization_catalog_change_id IS NULL OR retired_by_organization_catalog_change_id <> staged_by_organization_catalog_change_id) AND (row_version_state_name <> 'Staged' OR row_version_resolved_on IS NULL))");
                    table.CheckConstraint("ck_list_option_dependencies_state", "row_version_state_name IN ('Staged','Effective','Superseded','Abandoned')");
                    table.CheckConstraint("ck_list_option_dependencies_values", "dependency_sort_order >= 0 AND dependency_revision >= 1 AND (tenant_id IS NULL) = (created_by_user_id IS NULL)");
                    table.ForeignKey(
                        name: "fk_list_option_dependencies_child",
                        column: x => x.child_option_list_item_id,
                        principalTable: "option_list_items",
                        principalColumn: "option_list_item_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_list_option_dependencies_parent",
                        column: x => x.parent_option_list_item_id,
                        principalTable: "option_list_items",
                        principalColumn: "option_list_item_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_list_option_dependencies_retired_change",
                        column: x => x.retired_by_organization_catalog_change_id,
                        principalTable: "organization_catalog_changes",
                        principalColumn: "organization_catalog_change_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_list_option_dependencies_staged_change",
                        column: x => x.staged_by_organization_catalog_change_id,
                        principalTable: "organization_catalog_changes",
                        principalColumn: "organization_catalog_change_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_list_option_dependencies_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id");
                });

            migrationBuilder.CreateTable(
                name: "organization_list_configurations",
                columns: table => new
                {
                    organization_list_configuration_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    option_list_id = table.Column<Guid>(type: "uuid", nullable: false),
                    default_option_list_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_list_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    list_configuration_revision = table.Column<long>(type: "bigint", nullable: false),
                    created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    row_version_state_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    staged_by_organization_catalog_change_id = table.Column<Guid>(type: "uuid", nullable: true),
                    retired_by_organization_catalog_change_id = table.Column<Guid>(type: "uuid", nullable: true),
                    row_version_resolved_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_organization_list_configurations", x => x.organization_list_configuration_id);
                    table.CheckConstraint("ck_organization_list_configurations_revision", "list_configuration_revision >= 1");
                    table.CheckConstraint("ck_organization_list_configurations_row_version", "staged_by_organization_catalog_change_id IS NOT NULL AND (row_version_state_name <> 'Superseded' OR retired_by_organization_catalog_change_id IS NOT NULL) AND (row_version_state_name NOT IN ('Staged','Abandoned') OR retired_by_organization_catalog_change_id IS NULL) AND (retired_by_organization_catalog_change_id IS NULL OR retired_by_organization_catalog_change_id <> staged_by_organization_catalog_change_id) AND (row_version_state_name <> 'Staged' OR row_version_resolved_on IS NULL)");
                    table.CheckConstraint("ck_organization_list_configurations_state", "row_version_state_name IN ('Staged','Effective','Superseded','Abandoned')");
                    table.ForeignKey(
                        name: "fk_organization_list_configurations_default_item",
                        columns: x => new { x.option_list_id, x.default_option_list_item_id },
                        principalTable: "option_list_items",
                        principalColumns: new[] { "option_list_id", "option_list_item_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_list_configurations_list",
                        column: x => x.option_list_id,
                        principalTable: "option_lists",
                        principalColumn: "option_list_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_list_configurations_retired_change",
                        column: x => x.retired_by_organization_catalog_change_id,
                        principalTable: "organization_catalog_changes",
                        principalColumn: "organization_catalog_change_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_list_configurations_staged_change",
                        column: x => x.staged_by_organization_catalog_change_id,
                        principalTable: "organization_catalog_changes",
                        principalColumn: "organization_catalog_change_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_list_configurations_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "administrative_divisions",
                columns: table => new
                {
                    administrative_division_id = table.Column<Guid>(type: "uuid", nullable: false),
                    country_id = table.Column<Guid>(type: "uuid", nullable: false),
                    division_code = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    division_type_name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    display_sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_division_active = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_administrative_divisions", x => x.administrative_division_id);
                    table.CheckConstraint("ck_administrative_divisions_code", "division_code ~ '^[A-Z]{2}-[A-Z0-9]{1,3}$'");
                    table.CheckConstraint("ck_administrative_divisions_sort", "display_sort_order >= 0");
                    table.CheckConstraint("ck_administrative_divisions_type", "division_type_name IN ('Province','Territory','State','FederalDistrict','FederalEntity','OutlyingArea','Region')");
                    table.ForeignKey(
                        name: "fk_administrative_divisions_country",
                        column: x => x.country_id,
                        principalTable: "countries",
                        principalColumn: "country_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "organization_setting_candidates",
                columns: table => new
                {
                    organization_setting_candidate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_catalog_change_id = table.Column<Guid>(type: "uuid", nullable: false),
                    default_country_code = table.Column<string>(type: "character(2)", fixedLength: true, maxLength: 2, nullable: false),
                    default_region_id = table.Column<Guid>(type: "uuid", nullable: true),
                    default_iana_time_zone_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    default_language_code = table.Column<string>(type: "character varying(12)", maxLength: 12, nullable: false),
                    default_date_format_preset_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    default_number_format_preset_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    expected_setting_revision = table.Column<long>(type: "bigint", nullable: false),
                    candidate_state_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    candidate_staged_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    candidate_staged_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    candidate_resolved_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_organization_setting_candidates", x => x.organization_setting_candidate_id);
                    table.CheckConstraint("ck_organization_setting_candidates_resolution", "(candidate_state_name = 'Staged') = (candidate_resolved_on IS NULL)");
                    table.CheckConstraint("ck_organization_setting_candidates_revision", "expected_setting_revision >= 0");
                    table.CheckConstraint("ck_organization_setting_candidates_state", "candidate_state_name IN ('Staged','Registered','Abandoned')");
                    table.ForeignKey(
                        name: "fk_organization_setting_candidates_change",
                        column: x => x.organization_catalog_change_id,
                        principalTable: "organization_catalog_changes",
                        principalColumn: "organization_catalog_change_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_setting_candidates_country",
                        column: x => x.default_country_code,
                        principalTable: "countries",
                        principalColumn: "country_code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_setting_candidates_date_format",
                        column: x => x.default_date_format_preset_key,
                        principalTable: "date_format_presets",
                        principalColumn: "date_format_preset_key",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_setting_candidates_language",
                        column: x => x.default_language_code,
                        principalTable: "supported_languages",
                        principalColumn: "language_code",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_setting_candidates_number_format",
                        column: x => x.default_number_format_preset_key,
                        principalTable: "number_format_presets",
                        principalColumn: "number_format_preset_key",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_setting_candidates_region",
                        column: x => x.default_region_id,
                        principalTable: "geographic_regions",
                        principalColumn: "geographic_region_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_setting_candidates_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_organization_setting_candidates_time_zone",
                        column: x => x.default_iana_time_zone_id,
                        principalTable: "time_zone_catalog",
                        principalColumn: "iana_time_zone_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "time_zone_geographic_mappings",
                columns: table => new
                {
                    time_zone_geographic_mapping_id = table.Column<Guid>(type: "uuid", nullable: false),
                    time_zone_catalog_id = table.Column<Guid>(type: "uuid", nullable: false),
                    country_id = table.Column<Guid>(type: "uuid", nullable: true),
                    geographic_region_id = table.Column<Guid>(type: "uuid", nullable: true),
                    mapping_sort_order = table.Column<int>(type: "integer", nullable: false),
                    mapping_source_name = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_time_zone_geographic_mappings", x => x.time_zone_geographic_mapping_id);
                    table.CheckConstraint("ck_time_zone_geographic_mappings_sort", "mapping_sort_order >= 0");
                    table.CheckConstraint("ck_time_zone_geographic_mappings_source", "mapping_source_name IN ('zone.tab','zone1970.tab','zone.tab+zone1970.tab')");
                    table.CheckConstraint("ck_time_zone_geographic_mappings_target", "num_nonnulls(country_id, geographic_region_id) = 1");
                    table.ForeignKey(
                        name: "fk_time_zone_geographic_mappings_country",
                        column: x => x.country_id,
                        principalTable: "countries",
                        principalColumn: "country_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_time_zone_geographic_mappings_region",
                        column: x => x.geographic_region_id,
                        principalTable: "geographic_regions",
                        principalColumn: "geographic_region_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_time_zone_geographic_mappings_time_zone",
                        column: x => x.time_zone_catalog_id,
                        principalTable: "time_zone_catalog",
                        principalColumn: "time_zone_catalog_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "option_geographic_affinities",
                columns: table => new
                {
                    option_geographic_affinity_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: true),
                    catalog_type_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    geographic_region_id = table.Column<Guid>(type: "uuid", nullable: true),
                    country_id = table.Column<Guid>(type: "uuid", nullable: true),
                    administrative_division_id = table.Column<Guid>(type: "uuid", nullable: true),
                    time_zone_catalog_id = table.Column<Guid>(type: "uuid", nullable: true),
                    supported_language_id = table.Column<Guid>(type: "uuid", nullable: true),
                    date_format_preset_id = table.Column<Guid>(type: "uuid", nullable: true),
                    number_format_preset_id = table.Column<Guid>(type: "uuid", nullable: true),
                    option_list_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    affinity_country_id = table.Column<Guid>(type: "uuid", nullable: true),
                    affinity_geographic_region_id = table.Column<Guid>(type: "uuid", nullable: true),
                    affinity_priority = table.Column<int>(type: "integer", nullable: false),
                    affinity_basis_text = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    affinity_revision = table.Column<long>(type: "bigint", nullable: false),
                    row_version_state_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    staged_by_organization_catalog_change_id = table.Column<Guid>(type: "uuid", nullable: true),
                    retired_by_organization_catalog_change_id = table.Column<Guid>(type: "uuid", nullable: true),
                    row_version_resolved_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_option_geographic_affinities", x => x.option_geographic_affinity_id);
                    table.CheckConstraint("ck_option_geographic_affinities_reference", "catalog_type_key IN ('REGION','COUNTRY','ADMINISTRATIVE_DIVISION','TIME_ZONE','LANGUAGE','DATE_FORMAT','NUMBER_FORMAT','LIST_OPTION') AND num_nonnulls(geographic_region_id, country_id, administrative_division_id, time_zone_catalog_id, supported_language_id, date_format_preset_id, number_format_preset_id, option_list_item_id) = 1 AND (catalog_type_key = 'REGION') = (geographic_region_id IS NOT NULL) AND (catalog_type_key = 'COUNTRY') = (country_id IS NOT NULL) AND (catalog_type_key = 'ADMINISTRATIVE_DIVISION') = (administrative_division_id IS NOT NULL) AND (catalog_type_key = 'TIME_ZONE') = (time_zone_catalog_id IS NOT NULL) AND (catalog_type_key = 'LANGUAGE') = (supported_language_id IS NOT NULL) AND (catalog_type_key = 'DATE_FORMAT') = (date_format_preset_id IS NOT NULL) AND (catalog_type_key = 'NUMBER_FORMAT') = (number_format_preset_id IS NOT NULL) AND (catalog_type_key = 'LIST_OPTION') = (option_list_item_id IS NOT NULL)");
                    table.CheckConstraint("ck_option_geographic_affinities_row_version", "(tenant_id IS NULL AND row_version_state_name = 'Effective' AND staged_by_organization_catalog_change_id IS NULL AND retired_by_organization_catalog_change_id IS NULL) OR (tenant_id IS NOT NULL AND staged_by_organization_catalog_change_id IS NOT NULL AND (row_version_state_name <> 'Superseded' OR retired_by_organization_catalog_change_id IS NOT NULL) AND (row_version_state_name NOT IN ('Staged','Abandoned') OR retired_by_organization_catalog_change_id IS NULL) AND (retired_by_organization_catalog_change_id IS NULL OR retired_by_organization_catalog_change_id <> staged_by_organization_catalog_change_id) AND (row_version_state_name <> 'Staged' OR row_version_resolved_on IS NULL))");
                    table.CheckConstraint("ck_option_geographic_affinities_state", "row_version_state_name IN ('Staged','Effective','Superseded','Abandoned')");
                    table.CheckConstraint("ck_option_geographic_affinities_target", "num_nonnulls(affinity_country_id, affinity_geographic_region_id) = 1");
                    table.CheckConstraint("ck_option_geographic_affinities_values", "affinity_priority >= 0 AND affinity_revision >= 1 AND (affinity_basis_text IS NULL OR char_length(affinity_basis_text) > 0)");
                    table.ForeignKey(
                        name: "fk_option_geographic_affinities_affinity_country",
                        column: x => x.affinity_country_id,
                        principalTable: "countries",
                        principalColumn: "country_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_option_geographic_affinities_affinity_region",
                        column: x => x.affinity_geographic_region_id,
                        principalTable: "geographic_regions",
                        principalColumn: "geographic_region_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_option_geographic_affinities_country",
                        column: x => x.country_id,
                        principalTable: "countries",
                        principalColumn: "country_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_option_geographic_affinities_date_format",
                        column: x => x.date_format_preset_id,
                        principalTable: "date_format_presets",
                        principalColumn: "date_format_preset_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_option_geographic_affinities_division",
                        column: x => x.administrative_division_id,
                        principalTable: "administrative_divisions",
                        principalColumn: "administrative_division_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_option_geographic_affinities_language",
                        column: x => x.supported_language_id,
                        principalTable: "supported_languages",
                        principalColumn: "supported_language_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_option_geographic_affinities_list_item",
                        column: x => x.option_list_item_id,
                        principalTable: "option_list_items",
                        principalColumn: "option_list_item_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_option_geographic_affinities_number_format",
                        column: x => x.number_format_preset_id,
                        principalTable: "number_format_presets",
                        principalColumn: "number_format_preset_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_option_geographic_affinities_region",
                        column: x => x.geographic_region_id,
                        principalTable: "geographic_regions",
                        principalColumn: "geographic_region_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_option_geographic_affinities_retired_change",
                        column: x => x.retired_by_organization_catalog_change_id,
                        principalTable: "organization_catalog_changes",
                        principalColumn: "organization_catalog_change_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_option_geographic_affinities_staged_change",
                        column: x => x.staged_by_organization_catalog_change_id,
                        principalTable: "organization_catalog_changes",
                        principalColumn: "organization_catalog_change_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_option_geographic_affinities_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id");
                    table.ForeignKey(
                        name: "fk_option_geographic_affinities_time_zone",
                        column: x => x.time_zone_catalog_id,
                        principalTable: "time_zone_catalog",
                        principalColumn: "time_zone_catalog_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "organization_catalog_option_policies",
                columns: table => new
                {
                    organization_catalog_option_policy_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    catalog_type_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    geographic_region_id = table.Column<Guid>(type: "uuid", nullable: true),
                    country_id = table.Column<Guid>(type: "uuid", nullable: true),
                    administrative_division_id = table.Column<Guid>(type: "uuid", nullable: true),
                    time_zone_catalog_id = table.Column<Guid>(type: "uuid", nullable: true),
                    supported_language_id = table.Column<Guid>(type: "uuid", nullable: true),
                    date_format_preset_id = table.Column<Guid>(type: "uuid", nullable: true),
                    number_format_preset_id = table.Column<Guid>(type: "uuid", nullable: true),
                    option_list_item_id = table.Column<Guid>(type: "uuid", nullable: true),
                    field_option_id = table.Column<Guid>(type: "uuid", nullable: true),
                    is_option_enabled = table.Column<bool>(type: "boolean", nullable: false),
                    policy_reason_text = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    policy_revision = table.Column<long>(type: "bigint", nullable: false),
                    policy_modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    policy_modified_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    row_version_state_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    staged_by_organization_catalog_change_id = table.Column<Guid>(type: "uuid", nullable: true),
                    retired_by_organization_catalog_change_id = table.Column<Guid>(type: "uuid", nullable: true),
                    row_version_resolved_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_organization_catalog_option_policies", x => x.organization_catalog_option_policy_id);
                    table.CheckConstraint("ck_organization_catalog_option_policies_reference", "catalog_type_key IN ('REGION','COUNTRY','ADMINISTRATIVE_DIVISION','TIME_ZONE','LANGUAGE','DATE_FORMAT','NUMBER_FORMAT','LIST_OPTION','FIELD_OPTION') AND num_nonnulls(geographic_region_id, country_id, administrative_division_id, time_zone_catalog_id, supported_language_id, date_format_preset_id, number_format_preset_id, option_list_item_id, field_option_id) = 1 AND (catalog_type_key = 'REGION') = (geographic_region_id IS NOT NULL) AND (catalog_type_key = 'COUNTRY') = (country_id IS NOT NULL) AND (catalog_type_key = 'ADMINISTRATIVE_DIVISION') = (administrative_division_id IS NOT NULL) AND (catalog_type_key = 'TIME_ZONE') = (time_zone_catalog_id IS NOT NULL) AND (catalog_type_key = 'LANGUAGE') = (supported_language_id IS NOT NULL) AND (catalog_type_key = 'DATE_FORMAT') = (date_format_preset_id IS NOT NULL) AND (catalog_type_key = 'NUMBER_FORMAT') = (number_format_preset_id IS NOT NULL) AND (catalog_type_key = 'LIST_OPTION') = (option_list_item_id IS NOT NULL) AND (catalog_type_key = 'FIELD_OPTION') = (field_option_id IS NOT NULL)");
                    table.CheckConstraint("ck_organization_catalog_option_policies_row_version", "staged_by_organization_catalog_change_id IS NOT NULL AND (row_version_state_name <> 'Superseded' OR retired_by_organization_catalog_change_id IS NOT NULL) AND (row_version_state_name NOT IN ('Staged','Abandoned') OR retired_by_organization_catalog_change_id IS NULL) AND (retired_by_organization_catalog_change_id IS NULL OR retired_by_organization_catalog_change_id <> staged_by_organization_catalog_change_id) AND (row_version_state_name <> 'Staged' OR row_version_resolved_on IS NULL)");
                    table.CheckConstraint("ck_organization_catalog_option_policies_state", "row_version_state_name IN ('Staged','Effective','Superseded','Abandoned')");
                    table.CheckConstraint("ck_organization_catalog_option_policies_values", "policy_revision >= 1 AND (policy_reason_text IS NULL OR char_length(btrim(policy_reason_text)) > 0)");
                    table.ForeignKey(
                        name: "fk_organization_catalog_option_policies_country",
                        column: x => x.country_id,
                        principalTable: "countries",
                        principalColumn: "country_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_catalog_option_policies_date_format",
                        column: x => x.date_format_preset_id,
                        principalTable: "date_format_presets",
                        principalColumn: "date_format_preset_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_catalog_option_policies_division",
                        column: x => x.administrative_division_id,
                        principalTable: "administrative_divisions",
                        principalColumn: "administrative_division_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_catalog_option_policies_field_option",
                        column: x => x.field_option_id,
                        principalTable: "field_options",
                        principalColumn: "field_option_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_catalog_option_policies_language",
                        column: x => x.supported_language_id,
                        principalTable: "supported_languages",
                        principalColumn: "supported_language_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_catalog_option_policies_list_item",
                        column: x => x.option_list_item_id,
                        principalTable: "option_list_items",
                        principalColumn: "option_list_item_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_catalog_option_policies_number_format",
                        column: x => x.number_format_preset_id,
                        principalTable: "number_format_presets",
                        principalColumn: "number_format_preset_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_catalog_option_policies_region",
                        column: x => x.geographic_region_id,
                        principalTable: "geographic_regions",
                        principalColumn: "geographic_region_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_catalog_option_policies_retired_change",
                        column: x => x.retired_by_organization_catalog_change_id,
                        principalTable: "organization_catalog_changes",
                        principalColumn: "organization_catalog_change_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_catalog_option_policies_staged_change",
                        column: x => x.staged_by_organization_catalog_change_id,
                        principalTable: "organization_catalog_changes",
                        principalColumn: "organization_catalog_change_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_catalog_option_policies_tenant",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_organization_catalog_option_policies_time_zone",
                        column: x => x.time_zone_catalog_id,
                        principalTable: "time_zone_catalog",
                        principalColumn: "time_zone_catalog_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "reference_catalog_names",
                columns: table => new
                {
                    reference_catalog_name_id = table.Column<Guid>(type: "uuid", nullable: false),
                    catalog_type_key = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    geographic_region_id = table.Column<Guid>(type: "uuid", nullable: true),
                    country_id = table.Column<Guid>(type: "uuid", nullable: true),
                    administrative_division_id = table.Column<Guid>(type: "uuid", nullable: true),
                    time_zone_catalog_id = table.Column<Guid>(type: "uuid", nullable: true),
                    supported_language_id = table.Column<Guid>(type: "uuid", nullable: true),
                    date_format_preset_id = table.Column<Guid>(type: "uuid", nullable: true),
                    number_format_preset_id = table.Column<Guid>(type: "uuid", nullable: true),
                    language_code = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    localized_display_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_reference_catalog_names", x => x.reference_catalog_name_id);
                    table.CheckConstraint("ck_reference_catalog_names_language", "language_code ~ '^[a-z]{2,3}(-[A-Z][a-z]{3})?$'");
                    table.CheckConstraint("ck_reference_catalog_names_name", "char_length(btrim(localized_display_name)) > 0");
                    table.CheckConstraint("ck_reference_catalog_names_reference", "catalog_type_key IN ('REGION','COUNTRY','ADMINISTRATIVE_DIVISION','TIME_ZONE','LANGUAGE','DATE_FORMAT','NUMBER_FORMAT') AND num_nonnulls(geographic_region_id, country_id, administrative_division_id, time_zone_catalog_id, supported_language_id, date_format_preset_id, number_format_preset_id) = 1 AND (catalog_type_key = 'REGION') = (geographic_region_id IS NOT NULL) AND (catalog_type_key = 'COUNTRY') = (country_id IS NOT NULL) AND (catalog_type_key = 'ADMINISTRATIVE_DIVISION') = (administrative_division_id IS NOT NULL) AND (catalog_type_key = 'TIME_ZONE') = (time_zone_catalog_id IS NOT NULL) AND (catalog_type_key = 'LANGUAGE') = (supported_language_id IS NOT NULL) AND (catalog_type_key = 'DATE_FORMAT') = (date_format_preset_id IS NOT NULL) AND (catalog_type_key = 'NUMBER_FORMAT') = (number_format_preset_id IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_reference_catalog_names_country",
                        column: x => x.country_id,
                        principalTable: "countries",
                        principalColumn: "country_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reference_catalog_names_date_format",
                        column: x => x.date_format_preset_id,
                        principalTable: "date_format_presets",
                        principalColumn: "date_format_preset_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reference_catalog_names_division",
                        column: x => x.administrative_division_id,
                        principalTable: "administrative_divisions",
                        principalColumn: "administrative_division_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reference_catalog_names_language",
                        column: x => x.supported_language_id,
                        principalTable: "supported_languages",
                        principalColumn: "supported_language_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reference_catalog_names_number_format",
                        column: x => x.number_format_preset_id,
                        principalTable: "number_format_presets",
                        principalColumn: "number_format_preset_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reference_catalog_names_region",
                        column: x => x.geographic_region_id,
                        principalTable: "geographic_regions",
                        principalColumn: "geographic_region_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_reference_catalog_names_time_zone",
                        column: x => x.time_zone_catalog_id,
                        principalTable: "time_zone_catalog",
                        principalColumn: "time_zone_catalog_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "date_format_presets",
                columns: new[] { "date_format_preset_id", "date_format_preset_key", "date_hour_cycle_code", "date_month_style_name", "display_sort_order", "intl_locale_tag", "is_preset_active" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-71c8-a519-e1fbe9a0f397"), "mdy-12h", "h12", "2-digit", 4, "en-US", true },
                    { new Guid("01a2340d-0c00-7667-9ec4-dac1733c4e1c"), "iso-24h", "h23", "2-digit", 1, "en-CA", true },
                    { new Guid("01a2340d-0c00-771a-a4b6-ac475ccbe2dc"), "dmy-text-24h", "h23", "short", 5, "en-GB", true },
                    { new Guid("01a2340d-0c00-77c8-acb8-a940c8e289df"), "iso-12h", "h12", "2-digit", 2, "en-CA", true },
                    { new Guid("01a2340d-0c00-7c27-9d77-f216f4272c45"), "dmy-24h", "h23", "2-digit", 3, "en-GB", true },
                    { new Guid("01a2340d-0c00-7fad-99ab-87e5c2957171"), "mdy-text-12h", "h12", "short", 6, "en-US", true }
                });

            migrationBuilder.InsertData(
                table: "geographic_regions",
                columns: new[] { "geographic_region_id", "display_sort_order", "is_region_active", "legacy_region_code", "region_code", "top_level_choice_sort_order" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-7929-b187-182443a8d948"), 1, true, "NorthAmerica", "NORTH_AMERICA", null },
                    { new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), 2, true, "Europe", "EUROPE", 2 }
                });

            migrationBuilder.InsertData(
                table: "number_format_presets",
                columns: new[] { "number_format_preset_id", "display_sort_order", "intl_locale_tag", "is_preset_active", "number_example_text", "number_format_preset_key" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-710d-8533-d64c5c4f8e83"), 2, "fr-CA", true, "1 234,56", "fr-ca" },
                    { new Guid("01a2340d-0c00-73a8-a174-c92dd362bf06"), 6, "fr-FR", true, "1 234,56", "fr-fr" },
                    { new Guid("01a2340d-0c00-7565-8a50-247337557082"), 3, "en-US", true, "1,234.56", "en-us" },
                    { new Guid("01a2340d-0c00-775f-a105-bf6622bb052c"), 5, "de-DE", true, "1.234,56", "de-de" },
                    { new Guid("01a2340d-0c00-7979-ae4c-70ed9ca367b8"), 1, "en-CA", true, "1,234.56", "en-ca" },
                    { new Guid("01a2340d-0c00-7b1e-ae41-dfe1200ee8b7"), 7, "en-IN", true, "1,23,456.78", "en-in" },
                    { new Guid("01a2340d-0c00-7b3c-b740-c5f6edc28487"), 4, "es-MX", true, "1,234.56", "es-mx" }
                });

            migrationBuilder.InsertData(
                table: "option_lists",
                columns: new[] { "option_list_id", "created_by_user_id", "created_on", "global_list_key", "lifecycle_status", "list_scope_name", "modified_by_user_id", "modified_on", "option_list_description", "option_list_name", "option_list_revision", "tenant_id" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-7719-914d-c756b32e960d"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "administrative_divisions_ca", "Active", "Global", new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "The 13 provinces and territories of Canada (ISO 3166-2).", "Canadian provinces and territories", 1L, null },
                    { new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "administrative_divisions_us", "Active", "Global", new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "States, the District of Columbia and territories of the United States (ISO 3166-2).", "United States states, district and territories", 1L, null },
                    { new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "countries", "Active", "Global", new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Countries of the reference catalogue (ISO 3166-1 alpha-2).", "Countries", 1L, null },
                    { new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "administrative_divisions_mx", "Active", "Global", new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "The 32 federal entities of Mexico (ISO 3166-2).", "Mexican states", 1L, null }
                });

            migrationBuilder.InsertData(
                table: "supported_languages",
                columns: new[] { "supported_language_id", "display_sort_order", "is_interface_language", "is_language_active", "language_code", "native_language_name" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-7009-a218-9e56a1cdea0b"), 5, false, true, "zh-Hans", "简体中文" },
                    { new Guid("01a2340d-0c00-7166-9c86-11060eff7df9"), 1, true, true, "en", "English" },
                    { new Guid("01a2340d-0c00-7209-8911-a66d8bf21082"), 7, false, true, "pt", "Português" },
                    { new Guid("01a2340d-0c00-72f2-9d65-46d11946da3e"), 2, true, true, "fr", "Français" },
                    { new Guid("01a2340d-0c00-7777-bf20-349b18a46f38"), 6, false, true, "de", "Deutsch" },
                    { new Guid("01a2340d-0c00-77be-be60-3ce9e929605c"), 9, false, true, "hi", "हिन्दी" },
                    { new Guid("01a2340d-0c00-78ab-a2b9-47721e7329e3"), 10, false, true, "ru", "Русский" },
                    { new Guid("01a2340d-0c00-7d22-91cf-fef66a0210c2"), 3, false, true, "es", "Español" },
                    { new Guid("01a2340d-0c00-7dfc-9ec9-33a269f71b8a"), 4, false, true, "it", "Italiano" },
                    { new Guid("01a2340d-0c00-7fc7-acc1-6dd67a2e031f"), 8, false, true, "ar", "العربية" }
                });

            migrationBuilder.InsertData(
                table: "time_zone_catalog",
                columns: new[] { "time_zone_catalog_id", "iana_time_zone_id", "is_time_zone_active", "time_zone_sort_order" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-7016-a7d7-cd037473926f"), "Asia/Pyongyang", true, 270 },
                    { new Guid("01a2340d-0c00-703c-925b-6bdf66238cc8"), "America/Maceio", true, 199 },
                    { new Guid("01a2340d-0c00-7043-bebb-946d3e87aaf9"), "Africa/Johannesburg", true, 382 },
                    { new Guid("01a2340d-0c00-7046-a8c7-5610e40c62cf"), "Europe/Zurich", true, 31 },
                    { new Guid("01a2340d-0c00-7050-8c27-8a773a384d15"), "Asia/Krasnoyarsk", true, 333 },
                    { new Guid("01a2340d-0c00-705c-972e-e2d151cb0b9d"), "Pacific/Fiji", true, 232 },
                    { new Guid("01a2340d-0c00-7062-aad8-ce0eb1c9974a"), "America/Asuncion", true, 323 },
                    { new Guid("01a2340d-0c00-7064-a428-e5196bdccb92"), "Australia/Brisbane", true, 175 },
                    { new Guid("01a2340d-0c00-7064-b2d9-9043b043962f"), "Asia/Omsk", true, 337 },
                    { new Guid("01a2340d-0c00-707f-82bb-f3f9012aed08"), "America/Barbados", true, 186 },
                    { new Guid("01a2340d-0c00-7098-9985-509c678d1c91"), "America/Chicago", true, 11 },
                    { new Guid("01a2340d-0c00-70a1-9a76-a2286ba4527c"), "Europe/Moscow", true, 348 },
                    { new Guid("01a2340d-0c00-70af-b121-97de09b86604"), "Europe/Gibraltar", true, 238 },
                    { new Guid("01a2340d-0c00-70c0-9e78-9afb69ac4a57"), "Asia/Aqtau", true, 273 },
                    { new Guid("01a2340d-0c00-70d1-9c48-1662304e32b8"), "Asia/Amman", true, 263 },
                    { new Guid("01a2340d-0c00-70e7-97ff-1af2891f4f6c"), "America/Merida", true, 141 },
                    { new Guid("01a2340d-0c00-70eb-959b-5590da107510"), "America/Puerto_Rico", true, 319 },
                    { new Guid("01a2340d-0c00-70fa-9864-fe71a2c15479"), "Europe/Vienna", true, 32 },
                    { new Guid("01a2340d-0c00-70fc-b5e5-8927358e5ee8"), "America/Ojinaga", true, 142 },
                    { new Guid("01a2340d-0c00-7118-b20f-6531319ea862"), "Africa/Juba", true, 359 },
                    { new Guid("01a2340d-0c00-711a-b1c7-d60198400806"), "Atlantic/Bermuda", true, 189 },
                    { new Guid("01a2340d-0c00-7122-a200-818027fd7202"), "Africa/Abidjan", true, 210 },
                    { new Guid("01a2340d-0c00-7135-94ba-67184a76a8ca"), "Atlantic/South_Georgia", true, 244 },
                    { new Guid("01a2340d-0c00-7139-a4dd-29d535396db3"), "America/Havana", true, 220 },
                    { new Guid("01a2340d-0c00-713f-a9a5-6339ed0c13ba"), "Asia/Hovd", true, 289 },
                    { new Guid("01a2340d-0c00-714a-a426-c49f63c72b00"), "Asia/Vladivostok", true, 342 },
                    { new Guid("01a2340d-0c00-714d-880f-9cd4e7c4b6fa"), "America/Manaus", true, 200 },
                    { new Guid("01a2340d-0c00-715b-8eca-97ffc6a3e642"), "America/New_York", true, 10 },
                    { new Guid("01a2340d-0c00-7161-922c-9b487bc3b009"), "Asia/Anadyr", true, 327 },
                    { new Guid("01a2340d-0c00-7167-ba06-40a3b404a23b"), "Europe/Dublin", true, 23 },
                    { new Guid("01a2340d-0c00-7171-b928-786519f84f70"), "Asia/Ashgabat", true, 369 },
                    { new Guid("01a2340d-0c00-7177-9cab-8878cfee87d1"), "Africa/Tripoli", true, 284 },
                    { new Guid("01a2340d-0c00-7178-96e6-1f2db054dfff"), "America/Resolute", true, 112 },
                    { new Guid("01a2340d-0c00-7190-b96e-7a9822c61966"), "Asia/Samarkand", true, 376 },
                    { new Guid("01a2340d-0c00-7192-a654-3fe65aff283a"), "Pacific/Rarotonga", true, 211 },
                    { new Guid("01a2340d-0c00-7196-b7ee-fe7b0f410f8d"), "America/Lima", true, 309 },
                    { new Guid("01a2340d-0c00-71b0-9a34-7f5d45c1a53c"), "Asia/Irkutsk", true, 330 },
                    { new Guid("01a2340d-0c00-71b9-b054-1f68665f81be"), "Asia/Yekaterinburg", true, 344 },
                    { new Guid("01a2340d-0c00-71d1-8d71-369ad4e0696b"), "Africa/Windhoek", true, 298 },
                    { new Guid("01a2340d-0c00-71d9-815f-71fc6c101b6f"), "America/Noronha", true, 201 },
                    { new Guid("01a2340d-0c00-7205-b0e9-68ef27becd1c"), "America/Eirunepe", true, 197 },
                    { new Guid("01a2340d-0c00-721f-a5d4-061fb93f6ac6"), "America/Hermosillo", true, 138 },
                    { new Guid("01a2340d-0c00-7223-be34-1768beab29da"), "Antarctica/Vostok", true, 159 },
                    { new Guid("01a2340d-0c00-726f-9ee8-f414a73999ff"), "Indian/Maldives", true, 295 },
                    { new Guid("01a2340d-0c00-7271-99ae-45037c58b2a6"), "America/Campo_Grande", true, 195 },
                    { new Guid("01a2340d-0c00-7287-9fbb-598a19f9ea91"), "Africa/Cairo", true, 230 },
                    { new Guid("01a2340d-0c00-7289-8e7a-68f42efa4c97"), "America/Menominee", true, 128 },
                    { new Guid("01a2340d-0c00-72b5-9c64-dcdbf97709ce"), "Asia/Novokuznetsk", true, 335 },
                    { new Guid("01a2340d-0c00-72b5-b1c7-24ef968f6d3b"), "America/Blanc-Sablon", true, 101 },
                    { new Guid("01a2340d-0c00-72bb-868a-cd3b7bc5f5bd"), "America/Yakutat", true, 135 },
                    { new Guid("01a2340d-0c00-72c6-b27f-930f601b026f"), "Europe/Ulyanovsk", true, 352 },
                    { new Guid("01a2340d-0c00-72ca-964d-fbc742ff0d5f"), "Asia/Hong_Kong", true, 249 },
                    { new Guid("01a2340d-0c00-72ca-bf6a-2bc33153c583"), "Asia/Damascus", true, 362 },
                    { new Guid("01a2340d-0c00-72cb-a797-25a8f5b7c3f3"), "America/Santarem", true, 205 },
                    { new Guid("01a2340d-0c00-72df-b93f-7f380939ef15"), "Asia/Atyrau", true, 275 },
                    { new Guid("01a2340d-0c00-72e3-9e40-d73d30a5984c"), "Pacific/Palau", true, 322 },
                    { new Guid("01a2340d-0c00-72ef-b780-65e2de51e68b"), "America/Indiana/Vincennes", true, 123 },
                    { new Guid("01a2340d-0c00-7309-8370-90ee1033005b"), "America/Metlakatla", true, 129 },
                    { new Guid("01a2340d-0c00-7316-8219-74dcf4f562b8"), "Africa/Nairobi", true, 265 },
                    { new Guid("01a2340d-0c00-7324-9d71-00115add6ba2"), "Asia/Qostanay", true, 277 },
                    { new Guid("01a2340d-0c00-7328-a9be-e542a8b30854"), "Pacific/Tahiti", true, 312 },
                    { new Guid("01a2340d-0c00-7350-9dd4-370be2d952fe"), "Australia/Melbourne", true, 182 },
                    { new Guid("01a2340d-0c00-7357-ac01-e801bbbef386"), "Europe/Budapest", true, 252 },
                    { new Guid("01a2340d-0c00-737b-a498-58d103e10468"), "Asia/Khandyga", true, 332 },
                    { new Guid("01a2340d-0c00-7390-b559-8a72e9f4c7a0"), "America/Winnipeg", true, 2 },
                    { new Guid("01a2340d-0c00-7394-b3d4-4c9ea21cb76a"), "Asia/Qyzylorda", true, 278 },
                    { new Guid("01a2340d-0c00-739e-9681-790dd27f6805"), "America/Grand_Turk", true, 363 },
                    { new Guid("01a2340d-0c00-73a8-92ef-1dfbebf5126d"), "Antarctica/Macquarie", true, 173 },
                    { new Guid("01a2340d-0c00-73ad-a585-f5bd54326ee6"), "Antarctica/Casey", true, 153 },
                    { new Guid("01a2340d-0c00-73b3-bcc0-f09d5132c628"), "Europe/Simferopol", true, 351 },
                    { new Guid("01a2340d-0c00-73d3-9e1a-d957180b4a33"), "Australia/Broken_Hill", true, 176 },
                    { new Guid("01a2340d-0c00-73e5-aeb9-d0c7eeb7e312"), "America/La_Paz", true, 190 },
                    { new Guid("01a2340d-0c00-73ea-921a-fcc5cbd3cb43"), "Pacific/Efate", true, 380 },
                    { new Guid("01a2340d-0c00-740f-b6ec-a8549c1f017b"), "Europe/Astrakhan", true, 345 },
                    { new Guid("01a2340d-0c00-7417-8ad7-0ea23004565b"), "America/Mexico_City", true, 17 },
                    { new Guid("01a2340d-0c00-741c-845b-3bca72336557"), "Pacific/Niue", true, 305 },
                    { new Guid("01a2340d-0c00-741d-9138-03c5f17cc476"), "America/Martinique", true, 292 },
                    { new Guid("01a2340d-0c00-7421-885f-70cc794a3cdb"), "America/Cuiaba", true, 196 },
                    { new Guid("01a2340d-0c00-742c-987c-6a07d31bc112"), "America/Boise", true, 115 },
                    { new Guid("01a2340d-0c00-742c-a1bb-c9bffde3f6b3"), "Pacific/Norfolk", true, 300 },
                    { new Guid("01a2340d-0c00-7433-a53d-c439ae72cb7b"), "America/Anchorage", true, 15 },
                    { new Guid("01a2340d-0c00-7446-ae8c-d7fcc64f5625"), "Europe/Busingen", true, 143 },
                    { new Guid("01a2340d-0c00-7451-8740-80f932be9545"), "Africa/Bissau", true, 247 },
                    { new Guid("01a2340d-0c00-7455-bf6e-52021cfc5e7e"), "Europe/Kyiv", true, 374 },
                    { new Guid("01a2340d-0c00-7460-b49a-dc1e5b094952"), "America/Sao_Paulo", true, 206 },
                    { new Guid("01a2340d-0c00-7469-b937-f172429311b0"), "America/Bahia", true, 192 },
                    { new Guid("01a2340d-0c00-748d-9c80-df42d143332e"), "Atlantic/Madeira", true, 147 },
                    { new Guid("01a2340d-0c00-74ae-b3ab-7fc35dc6346e"), "Asia/Novosibirsk", true, 336 },
                    { new Guid("01a2340d-0c00-74b4-a065-150181714326"), "Pacific/Fakaofo", true, 367 },
                    { new Guid("01a2340d-0c00-74b5-8549-c13201f80cc9"), "America/Cayenne", true, 237 },
                    { new Guid("01a2340d-0c00-74bd-98dd-e972164b9902"), "Asia/Dubai", true, 149 },
                    { new Guid("01a2340d-0c00-74c1-9202-0212a8bd29a0"), "Pacific/Auckland", true, 306 },
                    { new Guid("01a2340d-0c00-74cd-9f2d-22acd1905528"), "America/Argentina/Catamarca", true, 161 },
                    { new Guid("01a2340d-0c00-74d0-9eb9-a6e0d0c4b306"), "Pacific/Kwajalein", true, 287 },
                    { new Guid("01a2340d-0c00-74e2-af22-004a1b8968a9"), "Asia/Manila", true, 315 },
                    { new Guid("01a2340d-0c00-74fc-bbc1-3a159310fe5b"), "Africa/Algiers", true, 226 },
                    { new Guid("01a2340d-0c00-7515-b57a-5c9949574562"), "America/Glace_Bay", true, 107 },
                    { new Guid("01a2340d-0c00-7528-b7bf-14d0502fdb21"), "Europe/Lisbon", true, 24 },
                    { new Guid("01a2340d-0c00-7554-81a1-9fe875977150"), "America/Santo_Domingo", true, 225 },
                    { new Guid("01a2340d-0c00-756d-b7d8-c9753fc8a42e"), "Europe/Athens", true, 243 },
                    { new Guid("01a2340d-0c00-7572-892e-17fe3fe6c1d2"), "America/El_Salvador", true, 361 },
                    { new Guid("01a2340d-0c00-758a-8181-66212c96f733"), "Pacific/Galapagos", true, 228 },
                    { new Guid("01a2340d-0c00-758c-affa-b71bac728fb9"), "Atlantic/Canary", true, 145 },
                    { new Guid("01a2340d-0c00-758e-af25-6b19c6f32886"), "America/Guatemala", true, 245 },
                    { new Guid("01a2340d-0c00-7594-8b38-2a4dc11aa195"), "Europe/Minsk", true, 208 },
                    { new Guid("01a2340d-0c00-7597-9861-8aaf7dd14a1a"), "Europe/Bucharest", true, 325 },
                    { new Guid("01a2340d-0c00-759a-b6d4-369e5c1b2dc0"), "Asia/Pontianak", true, 256 },
                    { new Guid("01a2340d-0c00-75a6-b3e5-729cf6a39452"), "Europe/Rome", true, 27 },
                    { new Guid("01a2340d-0c00-75b2-a53a-cd32653db07d"), "America/Toronto", true, 1 },
                    { new Guid("01a2340d-0c00-75b3-8d82-d51298425ffa"), "Asia/Bishkek", true, 266 },
                    { new Guid("01a2340d-0c00-75b4-9066-af5a6d806d7b"), "Asia/Nicosia", true, 223 },
                    { new Guid("01a2340d-0c00-75c5-8a3a-2e8a0a88764c"), "Pacific/Apia", true, 381 },
                    { new Guid("01a2340d-0c00-75d1-9b5d-3cc5b1eba92c"), "America/Iqaluit", true, 9 },
                    { new Guid("01a2340d-0c00-75e1-ae42-7670f471ee8f"), "Asia/Almaty", true, 272 },
                    { new Guid("01a2340d-0c00-75e2-a5a4-7557bba1fe0f"), "Africa/Tunis", true, 370 },
                    { new Guid("01a2340d-0c00-75e9-a493-93decc72fbab"), "America/Belem", true, 193 },
                    { new Guid("01a2340d-0c00-75f8-bc35-a61a7409e9b9"), "Asia/Jayapura", true, 254 },
                    { new Guid("01a2340d-0c00-75fb-aee0-f7c4afe6160d"), "Australia/Perth", true, 183 },
                    { new Guid("01a2340d-0c00-75fc-80e4-34cac504b462"), "Pacific/Honolulu", true, 16 },
                    { new Guid("01a2340d-0c00-7606-a379-6d7c86812f9b"), "Antarctica/Rothera", true, 157 },
                    { new Guid("01a2340d-0c00-7630-8c2b-eae263c350a2"), "America/Punta_Arenas", true, 213 },
                    { new Guid("01a2340d-0c00-7646-a1c5-36e25520d5b8"), "America/St_Johns", true, 6 },
                    { new Guid("01a2340d-0c00-7653-a233-fffaef22ac0d"), "Europe/Riga", true, 283 },
                    { new Guid("01a2340d-0c00-7676-9adc-b6a489677116"), "Australia/Lindeman", true, 180 },
                    { new Guid("01a2340d-0c00-767d-9a2f-80f2664f0fbc"), "Asia/Tokyo", true, 264 },
                    { new Guid("01a2340d-0c00-7692-87a8-2ed17210293e"), "America/Danmarkshavn", true, 239 },
                    { new Guid("01a2340d-0c00-76a1-bc62-ac4ecb466e58"), "Asia/Makassar", true, 255 },
                    { new Guid("01a2340d-0c00-76a7-84ea-d99082e155d4"), "Pacific/Noumea", true, 299 },
                    { new Guid("01a2340d-0c00-76c9-aeb4-4f6b0f2bb5ce"), "Asia/Yakutsk", true, 343 },
                    { new Guid("01a2340d-0c00-76d6-8599-3868c39ec10a"), "Pacific/Bougainville", true, 313 },
                    { new Guid("01a2340d-0c00-76e2-91e9-810c606e5233"), "Europe/Tirane", true, 151 },
                    { new Guid("01a2340d-0c00-76e5-899b-a24ff6f1ebdb"), "America/Tegucigalpa", true, 250 },
                    { new Guid("01a2340d-0c00-76e9-b7e0-4b322b67b46d"), "Pacific/Gambier", true, 310 },
                    { new Guid("01a2340d-0c00-76ed-88a6-a520e86f6d6d"), "America/Detroit", true, 116 },
                    { new Guid("01a2340d-0c00-76f1-b60d-ee08c4c6dc4d"), "Asia/Aqtobe", true, 274 },
                    { new Guid("01a2340d-0c00-76f9-a3d9-c9412b18860a"), "Pacific/Chatham", true, 307 },
                    { new Guid("01a2340d-0c00-7703-ac01-023681fb3ab0"), "America/Coyhaique", true, 212 },
                    { new Guid("01a2340d-0c00-7708-8a66-88f11f99a6ae"), "America/Phoenix", true, 13 },
                    { new Guid("01a2340d-0c00-7714-ae9f-eac3786e6387"), "Africa/Monrovia", true, 281 },
                    { new Guid("01a2340d-0c00-7718-8aec-f258ad008ba3"), "Europe/Stockholm", true, 33 },
                    { new Guid("01a2340d-0c00-7724-8dd5-4dac4383a9d2"), "America/Costa_Rica", true, 219 },
                    { new Guid("01a2340d-0c00-772b-831f-0f42189afcc1"), "Europe/Brussels", true, 30 },
                    { new Guid("01a2340d-0c00-772e-b456-9ae5987c5332"), "Asia/Barnaul", true, 328 },
                    { new Guid("01a2340d-0c00-773e-8141-daff02f5b0b9"), "America/Tijuana", true, 21 },
                    { new Guid("01a2340d-0c00-774c-98ec-a1b0804adf49"), "Africa/El_Aaiun", true, 231 },
                    { new Guid("01a2340d-0c00-7763-872c-49683854e164"), "America/Cambridge_Bay", true, 102 },
                    { new Guid("01a2340d-0c00-7763-8ce1-9c1a369393a3"), "America/Mazatlan", true, 140 },
                    { new Guid("01a2340d-0c00-7780-8721-5f06f58e57a0"), "Europe/Paris", true, 25 },
                    { new Guid("01a2340d-0c00-7785-94f2-679dd6ceffa0"), "Asia/Tomsk", true, 340 },
                    { new Guid("01a2340d-0c00-7788-9864-f1b2eea81639"), "Europe/Andorra", true, 148 },
                    { new Guid("01a2340d-0c00-77b3-8f01-8e946f95f4f0"), "Indian/Mauritius", true, 294 },
                    { new Guid("01a2340d-0c00-77d2-9921-ee00525407be"), "Pacific/Kosrae", true, 234 },
                    { new Guid("01a2340d-0c00-77d2-af2a-d55fa3dc7d7d"), "America/Panama", true, 308 },
                    { new Guid("01a2340d-0c00-77db-9edf-c2d196260c16"), "Asia/Qatar", true, 324 },
                    { new Guid("01a2340d-0c00-77e5-9f31-56916814fdbf"), "Asia/Taipei", true, 373 },
                    { new Guid("01a2340d-0c00-77f5-98f5-c504c607df2c"), "America/Matamoros", true, 139 },
                    { new Guid("01a2340d-0c00-7804-9de2-cdcb35991517"), "Pacific/Marquesas", true, 311 },
                    { new Guid("01a2340d-0c00-7807-99bb-282763ce447b"), "Antarctica/Davis", true, 154 },
                    { new Guid("01a2340d-0c00-781b-9fa8-b48ede950aa5"), "Asia/Chita", true, 329 },
                    { new Guid("01a2340d-0c00-7824-841c-67768af92fd3"), "Europe/Istanbul", true, 372 },
                    { new Guid("01a2340d-0c00-7827-bf2f-df2d2822a5ed"), "America/Juneau", true, 125 },
                    { new Guid("01a2340d-0c00-7828-b427-4e45dd266cb8"), "America/Fortaleza", true, 198 },
                    { new Guid("01a2340d-0c00-782d-a148-82e90a357999"), "America/Whitehorse", true, 8 },
                    { new Guid("01a2340d-0c00-7837-9fdc-85173aca0a03"), "America/Argentina/Ushuaia", true, 171 },
                    { new Guid("01a2340d-0c00-7865-8e17-9cf714e2e523"), "Asia/Kabul", true, 150 },
                    { new Guid("01a2340d-0c00-7866-a27a-f58c949e572d"), "Asia/Beirut", true, 279 },
                    { new Guid("01a2340d-0c00-7867-b1e9-20a81592fd3c"), "America/Rio_Branco", true, 204 },
                    { new Guid("01a2340d-0c00-786d-84c7-2bab3c35d90e"), "Europe/Sofia", true, 188 },
                    { new Guid("01a2340d-0c00-786e-a5c9-e1c9af0eec5f"), "Asia/Bangkok", true, 365 },
                    { new Guid("01a2340d-0c00-7879-89f2-a4c9667619c9"), "America/Inuvik", true, 109 },
                    { new Guid("01a2340d-0c00-787b-99bf-2aeb7944bfd8"), "Pacific/Kanton", true, 267 },
                    { new Guid("01a2340d-0c00-787b-ad5f-5fd4e0b834fd"), "America/Adak", true, 114 },
                    { new Guid("01a2340d-0c00-7889-81cb-5e716e862923"), "America/Vancouver", true, 4 },
                    { new Guid("01a2340d-0c00-788a-b091-2039e85d7cfa"), "America/Sitka", true, 134 },
                    { new Guid("01a2340d-0c00-78ad-be9e-fd8ef52745ec"), "America/Bahia_Banderas", true, 136 },
                    { new Guid("01a2340d-0c00-78b8-835b-bb23ce358d31"), "America/Thule", true, 242 },
                    { new Guid("01a2340d-0c00-78bb-8ee4-6724b1d01c1a"), "America/Argentina/San_Juan", true, 168 },
                    { new Guid("01a2340d-0c00-78c5-999b-2892b820ae87"), "America/Goose_Bay", true, 108 },
                    { new Guid("01a2340d-0c00-78d4-b984-d4f2418dfed0"), "Europe/Copenhagen", true, 35 },
                    { new Guid("01a2340d-0c00-78e5-ab90-2dd006a47d91"), "Pacific/Kiritimati", true, 268 },
                    { new Guid("01a2340d-0c00-78ec-a0f9-6bfa0548a327"), "America/Argentina/Mendoza", true, 165 },
                    { new Guid("01a2340d-0c00-7900-823b-59277f70162a"), "Asia/Singapore", true, 357 },
                    { new Guid("01a2340d-0c00-7900-be2c-ae131d781a85"), "Antarctica/Palmer", true, 156 },
                    { new Guid("01a2340d-0c00-7902-ade8-fbe22f4056fa"), "America/Argentina/Jujuy", true, 163 },
                    { new Guid("01a2340d-0c00-7908-9dfc-c3ac7ab563bb"), "Asia/Thimphu", true, 207 },
                    { new Guid("01a2340d-0c00-791f-8547-5a91ea152f1f"), "Europe/Kirov", true, 347 },
                    { new Guid("01a2340d-0c00-7953-a776-214e199200dd"), "America/Creston", true, 103 },
                    { new Guid("01a2340d-0c00-7957-9fd9-1b02406404ba"), "America/Indiana/Petersburg", true, 120 },
                    { new Guid("01a2340d-0c00-7960-a8e2-398bb7ffc44b"), "Pacific/Guadalcanal", true, 355 },
                    { new Guid("01a2340d-0c00-7976-8c47-54f88bd4a84e"), "Atlantic/Faroe", true, 235 },
                    { new Guid("01a2340d-0c00-7998-94bc-be43bebdda94"), "Asia/Tehran", true, 261 },
                    { new Guid("01a2340d-0c00-79a8-ac1f-ccae33fb41e9"), "Pacific/Tongatapu", true, 371 },
                    { new Guid("01a2340d-0c00-79ac-9091-6ecc04f91350"), "Africa/Sao_Tome", true, 360 },
                    { new Guid("01a2340d-0c00-79c8-b0dc-5c71699816d4"), "America/Scoresbysund", true, 241 },
                    { new Guid("01a2340d-0c00-79d9-a63b-5e3ee32304da"), "Pacific/Nauru", true, 304 },
                    { new Guid("01a2340d-0c00-79ee-bda0-59c7ad4c8ca3"), "America/Los_Angeles", true, 14 },
                    { new Guid("01a2340d-0c00-79f8-a7c8-7cc00158017b"), "America/Cancun", true, 19 },
                    { new Guid("01a2340d-0c00-79fa-b20a-74c76ff9f74d"), "Atlantic/Cape_Verde", true, 221 },
                    { new Guid("01a2340d-0c00-7a09-a1df-59a773b83b5c"), "America/Argentina/Buenos_Aires", true, 160 },
                    { new Guid("01a2340d-0c00-7a0b-a84d-9158697669bc"), "Europe/Vilnius", true, 282 },
                    { new Guid("01a2340d-0c00-7a0f-a9d2-209a151519c1"), "Europe/Amsterdam", true, 29 },
                    { new Guid("01a2340d-0c00-7a24-a43d-396ebdffd450"), "America/Indiana/Vevay", true, 122 },
                    { new Guid("01a2340d-0c00-7a37-b1b8-27f8edfbf1f0"), "America/Boa_Vista", true, 194 },
                    { new Guid("01a2340d-0c00-7a3a-a2c1-357ece2626d1"), "Europe/Kaliningrad", true, 346 },
                    { new Guid("01a2340d-0c00-7a3e-8265-1c8bc66b80a9"), "Antarctica/Mawson", true, 155 },
                    { new Guid("01a2340d-0c00-7a43-8cb7-294f16938c14"), "Asia/Famagusta", true, 222 },
                    { new Guid("01a2340d-0c00-7a4b-aa69-d10b9cfe58cc"), "America/Indiana/Tell_City", true, 121 },
                    { new Guid("01a2340d-0c00-7a4c-aed2-6f65523e4004"), "America/Atikokan", true, 100 },
                    { new Guid("01a2340d-0c00-7a64-9137-e298db5a1375"), "America/Indiana/Marengo", true, 119 },
                    { new Guid("01a2340d-0c00-7a70-9e51-ed4b93d6295b"), "Asia/Ho_Chi_Minh", true, 379 },
                    { new Guid("01a2340d-0c00-7a8a-bbb8-6c43ceac4b1f"), "Europe/London", true, 22 },
                    { new Guid("01a2340d-0c00-7a8b-9b29-9406b2ba1b3c"), "Asia/Jerusalem", true, 257 },
                    { new Guid("01a2340d-0c00-7a93-a04d-87e8354e3fb0"), "Africa/Casablanca", true, 285 },
                    { new Guid("01a2340d-0c00-7a93-a1cf-5c5d11738389"), "Asia/Dili", true, 368 },
                    { new Guid("01a2340d-0c00-7ab3-a343-83172e264dc4"), "America/North_Dakota/Beulah", true, 131 },
                    { new Guid("01a2340d-0c00-7abd-8446-ecbb5d55fec4"), "Atlantic/Stanley", true, 233 },
                    { new Guid("01a2340d-0c00-7ac1-8cf9-9ee51ebba9fc"), "Indian/Chagos", true, 259 },
                    { new Guid("01a2340d-0c00-7ac6-9f66-3b37e5056313"), "Europe/Malta", true, 293 },
                    { new Guid("01a2340d-0c00-7ac8-b6b3-fe0833c33900"), "Europe/Oslo", true, 34 },
                    { new Guid("01a2340d-0c00-7add-8a17-9897835f69db"), "Europe/Berlin", true, 26 },
                    { new Guid("01a2340d-0c00-7ae5-a3ca-24daaec02a4f"), "America/Nome", true, 130 },
                    { new Guid("01a2340d-0c00-7b05-84b9-d4a89bc7373b"), "America/Miquelon", true, 317 },
                    { new Guid("01a2340d-0c00-7b0d-8301-bf1c8f9d78ed"), "Africa/Khartoum", true, 356 },
                    { new Guid("01a2340d-0c00-7b0f-8243-74cb339a05c1"), "America/Chihuahua", true, 20 },
                    { new Guid("01a2340d-0c00-7b14-9e52-4835b426663e"), "Etc/UTC", true, 99 },
                    { new Guid("01a2340d-0c00-7b17-b26c-86398971e01d"), "Asia/Tashkent", true, 377 },
                    { new Guid("01a2340d-0c00-7b19-b863-f9aaa3f2c1c6"), "Africa/Ndjamena", true, 364 },
                    { new Guid("01a2340d-0c00-7b20-8524-0cb8c7b07b3a"), "Asia/Seoul", true, 271 },
                    { new Guid("01a2340d-0c00-7b46-bead-d33ee4b3a550"), "America/Caracas", true, 378 },
                    { new Guid("01a2340d-0c00-7b49-9f82-3c0fbdde8fd6"), "America/Guayaquil", true, 227 },
                    { new Guid("01a2340d-0c00-7b55-b1c6-d487dcf0e4a0"), "America/Rankin_Inlet", true, 111 },
                    { new Guid("01a2340d-0c00-7b6a-a7b3-765a495f52a8"), "Africa/Ceuta", true, 144 },
                    { new Guid("01a2340d-0c00-7b6b-8636-0c018b3ed399"), "America/Guyana", true, 248 },
                    { new Guid("01a2340d-0c00-7b77-9b78-075e62db3d93"), "America/Managua", true, 302 },
                    { new Guid("01a2340d-0c00-7b78-92f2-567815a1a28c"), "Asia/Ust-Nera", true, 341 },
                    { new Guid("01a2340d-0c00-7b81-bdac-9fbb33c389ae"), "Asia/Jakarta", true, 253 },
                    { new Guid("01a2340d-0c00-7b84-9bab-d9f424d9a939"), "Asia/Baghdad", true, 260 },
                    { new Guid("01a2340d-0c00-7b9c-8288-a82a42c955fb"), "America/Belize", true, 209 },
                    { new Guid("01a2340d-0c00-7baf-9f6c-2cf3895bf5bf"), "Europe/Saratov", true, 350 },
                    { new Guid("01a2340d-0c00-7bb7-9741-bed4a0ffe8f8"), "America/Dawson_Creek", true, 105 },
                    { new Guid("01a2340d-0c00-7bca-8c69-305381bcb6f6"), "America/Halifax", true, 5 },
                    { new Guid("01a2340d-0c00-7bce-b806-93fc56d86d46"), "Europe/Belgrade", true, 326 },
                    { new Guid("01a2340d-0c00-7bd3-978f-1074eef52536"), "America/Edmonton", true, 3 },
                    { new Guid("01a2340d-0c00-7be5-b0e5-f677d9562d74"), "Africa/Lagos", true, 301 },
                    { new Guid("01a2340d-0c00-7be6-a159-e79e7a7a7c5a"), "Australia/Sydney", true, 184 },
                    { new Guid("01a2340d-0c00-7bf7-93da-fab92dadb634"), "Asia/Baku", true, 185 },
                    { new Guid("01a2340d-0c00-7c0c-bbb0-53b5eb968f01"), "America/North_Dakota/Center", true, 132 },
                    { new Guid("01a2340d-0c00-7c12-b0b5-661e77b1c713"), "Asia/Oral", true, 276 },
                    { new Guid("01a2340d-0c00-7c14-bac4-34b033f2780b"), "Asia/Kolkata", true, 258 },
                    { new Guid("01a2340d-0c00-7c19-8a05-ec2276dba85a"), "Pacific/Pitcairn", true, 318 },
                    { new Guid("01a2340d-0c00-7c1b-b619-b99c7de5d509"), "Australia/Hobart", true, 179 },
                    { new Guid("01a2340d-0c00-7c27-99eb-ebb80c93b155"), "Asia/Ulaanbaatar", true, 290 },
                    { new Guid("01a2340d-0c00-7c28-a42f-13db80e6e5e2"), "Asia/Kuching", true, 296 },
                    { new Guid("01a2340d-0c00-7c30-beb8-3c544c7347be"), "America/Argentina/Rio_Gallegos", true, 166 },
                    { new Guid("01a2340d-0c00-7c33-b6d3-1ce0f626d0f7"), "Asia/Gaza", true, 320 },
                    { new Guid("01a2340d-0c00-7c61-961f-d66df1e4cf18"), "Australia/Lord_Howe", true, 181 },
                    { new Guid("01a2340d-0c00-7c99-9a74-18b7c1c5eec8"), "Asia/Srednekolymsk", true, 339 },
                    { new Guid("01a2340d-0c00-7ccf-aadd-756571fbe887"), "Asia/Riyadh", true, 354 },
                    { new Guid("01a2340d-0c00-7cdc-92d0-96424ba83bc0"), "Pacific/Port_Moresby", true, 314 },
                    { new Guid("01a2340d-0c00-7cdc-9bab-027defdbf6d3"), "Atlantic/Azores", true, 146 },
                    { new Guid("01a2340d-0c00-7cf5-8b72-fae5946f7985"), "Europe/Madrid", true, 28 },
                    { new Guid("01a2340d-0c00-7d0c-a11e-605c6b4bb9b6"), "Asia/Hebron", true, 321 },
                    { new Guid("01a2340d-0c00-7d0d-995d-f56791cae816"), "Asia/Yangon", true, 288 },
                    { new Guid("01a2340d-0c00-7d0d-b996-9aa9a7766b8d"), "America/Indiana/Winamac", true, 124 },
                    { new Guid("01a2340d-0c00-7d0e-af63-04298d51946d"), "America/Port-au-Prince", true, 251 },
                    { new Guid("01a2340d-0c00-7d14-ba16-24783e1d5c25"), "America/Argentina/Salta", true, 167 },
                    { new Guid("01a2340d-0c00-7d1a-bfce-60b924d06181"), "America/Monterrey", true, 18 },
                    { new Guid("01a2340d-0c00-7d1f-9284-0a66824cd4c8"), "Asia/Magadan", true, 334 },
                    { new Guid("01a2340d-0c00-7d4d-becc-a47acabed4c3"), "America/Argentina/Tucuman", true, 170 },
                    { new Guid("01a2340d-0c00-7d6b-8db4-a8c2cda8b05e"), "Australia/Darwin", true, 177 },
                    { new Guid("01a2340d-0c00-7d84-86d5-d3343b54135d"), "Africa/Maputo", true, 297 },
                    { new Guid("01a2340d-0c00-7dab-b517-eb341e7564a2"), "Antarctica/Troll", true, 158 },
                    { new Guid("01a2340d-0c00-7dad-9524-4cabba0583a0"), "America/Nuuk", true, 240 },
                    { new Guid("01a2340d-0c00-7daf-8d60-b8f79372ff07"), "Asia/Kathmandu", true, 303 },
                    { new Guid("01a2340d-0c00-7db7-911b-5515ef23e5c3"), "Pacific/Pago_Pago", true, 172 },
                    { new Guid("01a2340d-0c00-7db7-a1d6-b09f0cf795cd"), "America/Jamaica", true, 262 },
                    { new Guid("01a2340d-0c00-7dba-842d-5d3ff262a7af"), "Asia/Dhaka", true, 187 },
                    { new Guid("01a2340d-0c00-7dc9-9449-1f7089e745cc"), "America/Paramaribo", true, 358 },
                    { new Guid("01a2340d-0c00-7dca-8ebc-a6b35c9b0834"), "Asia/Sakhalin", true, 338 },
                    { new Guid("01a2340d-0c00-7dce-965b-4282db47fbed"), "Asia/Dushanbe", true, 366 },
                    { new Guid("01a2340d-0c00-7e0e-887d-6cf284a4c632"), "Europe/Warsaw", true, 36 },
                    { new Guid("01a2340d-0c00-7e14-96fe-ab3bcbf48245"), "Asia/Urumqi", true, 217 },
                    { new Guid("01a2340d-0c00-7e1d-a24b-518845dc28d4"), "Europe/Volgograd", true, 353 },
                    { new Guid("01a2340d-0c00-7e31-8970-b857037d3c75"), "Pacific/Tarawa", true, 269 },
                    { new Guid("01a2340d-0c00-7e3c-a188-64258b5bb3ed"), "Asia/Macau", true, 291 },
                    { new Guid("01a2340d-0c00-7e55-bb21-e728817c96c1"), "America/Argentina/San_Luis", true, 169 },
                    { new Guid("01a2340d-0c00-7e57-a971-46b6e955806d"), "Asia/Tbilisi", true, 236 },
                    { new Guid("01a2340d-0c00-7e59-9e3a-f35298014541"), "America/Denver", true, 12 },
                    { new Guid("01a2340d-0c00-7e59-aaad-caefe66366b5"), "America/Moncton", true, 110 },
                    { new Guid("01a2340d-0c00-7e5a-93c8-c05bf84d5809"), "America/Kentucky/Louisville", true, 126 },
                    { new Guid("01a2340d-0c00-7e5a-a471-6580619443ad"), "Europe/Prague", true, 224 },
                    { new Guid("01a2340d-0c00-7e70-8086-d0fec635527a"), "Asia/Karachi", true, 316 },
                    { new Guid("01a2340d-0c00-7e80-8516-65a8a9108bcd"), "Europe/Chisinau", true, 286 },
                    { new Guid("01a2340d-0c00-7e8e-8c66-bff7649d508d"), "Europe/Tallinn", true, 229 },
                    { new Guid("01a2340d-0c00-7e9b-8229-13a5a352ff7c"), "America/Bogota", true, 218 },
                    { new Guid("01a2340d-0c00-7ea7-b559-c43d5fa60c26"), "Asia/Kamchatka", true, 331 },
                    { new Guid("01a2340d-0c00-7eb3-98c1-8e7138797586"), "Europe/Helsinki", true, 37 },
                    { new Guid("01a2340d-0c00-7edf-828b-5e8e79fd9571"), "America/Ciudad_Juarez", true, 137 },
                    { new Guid("01a2340d-0c00-7ee2-9723-764e1d50b069"), "Pacific/Easter", true, 215 },
                    { new Guid("01a2340d-0c00-7efb-a074-b199dc8fde0b"), "America/North_Dakota/New_Salem", true, 133 },
                    { new Guid("01a2340d-0c00-7f11-832d-d736b8c58441"), "Australia/Eucla", true, 178 },
                    { new Guid("01a2340d-0c00-7f11-9985-58de400cd5b5"), "America/Argentina/Cordoba", true, 162 },
                    { new Guid("01a2340d-0c00-7f1b-98bc-33f71a9bfc76"), "America/Indiana/Indianapolis", true, 117 },
                    { new Guid("01a2340d-0c00-7f1c-b72e-9c7eb0f69641"), "Australia/Adelaide", true, 174 },
                    { new Guid("01a2340d-0c00-7f24-bb9c-5e8c22bc289a"), "America/Swift_Current", true, 113 },
                    { new Guid("01a2340d-0c00-7f26-867f-49532c8b61eb"), "Pacific/Guam", true, 246 },
                    { new Guid("01a2340d-0c00-7f2b-85cc-57f15745601b"), "America/Indiana/Knox", true, 118 },
                    { new Guid("01a2340d-0c00-7f42-b6a2-07a0ea2a9f69"), "America/Santiago", true, 214 },
                    { new Guid("01a2340d-0c00-7f46-a9d4-d1026e1fd1da"), "Asia/Colombo", true, 280 },
                    { new Guid("01a2340d-0c00-7f46-b92a-f76bf6b186c0"), "America/Dawson", true, 104 },
                    { new Guid("01a2340d-0c00-7f4b-81be-408b5119389d"), "America/Argentina/La_Rioja", true, 164 },
                    { new Guid("01a2340d-0c00-7f6c-a812-290653a18592"), "Asia/Yerevan", true, 152 },
                    { new Guid("01a2340d-0c00-7f82-9fb4-f5eb64a29066"), "Europe/Samara", true, 349 },
                    { new Guid("01a2340d-0c00-7f89-94c7-7d04867ef96f"), "America/Regina", true, 7 },
                    { new Guid("01a2340d-0c00-7f9b-9840-3e3b1cfa0c98"), "Asia/Shanghai", true, 216 },
                    { new Guid("01a2340d-0c00-7fac-a3eb-b36d5a1a29b6"), "America/Fort_Nelson", true, 106 },
                    { new Guid("01a2340d-0c00-7fc8-a8bf-f6c19e70cf8c"), "America/Recife", true, 203 },
                    { new Guid("01a2340d-0c00-7fd0-9fbf-27b0d75caaa1"), "America/Araguaina", true, 191 },
                    { new Guid("01a2340d-0c00-7fd4-a0d3-49a988c2c90e"), "America/Porto_Velho", true, 202 },
                    { new Guid("01a2340d-0c00-7fe0-9cd4-ce4058a90e5c"), "America/Montevideo", true, 375 },
                    { new Guid("01a2340d-0c00-7feb-ba11-1f31ca8ba4aa"), "America/Kentucky/Monticello", true, 127 }
                });

            migrationBuilder.InsertData(
                table: "countries",
                columns: new[] { "country_id", "country_code", "display_sort_order", "geographic_region_id", "is_country_active", "top_level_choice_sort_order" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), "MX", 3, new Guid("01a2340d-0c00-7929-b187-182443a8d948"), true, 3 },
                    { new Guid("01a2340d-0c00-71e0-815f-8253fde0ce87"), "IE", 5, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-726c-8707-b761510a6359"), "DE", 7, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), "US", 2, new Guid("01a2340d-0c00-7929-b187-182443a8d948"), true, 4 },
                    { new Guid("01a2340d-0c00-748d-b515-ce5479299203"), "AT", 14, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-75d4-b423-93eca8ecb031"), "NO", 16, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-75f3-90ad-bba11d1a222b"), "GB", 4, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-76ae-8537-d102417e8abc"), "BE", 12, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-76e3-bbcb-4df3f6b0045b"), "DK", 17, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-7ae3-b1cb-5b10c361559f"), "CH", 13, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-7b08-8db5-3b1837d4dad5"), "FI", 18, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-7b47-9fc2-9e37f696ec0d"), "IT", 8, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-7bf0-9a90-7ce7e4e75a96"), "FR", 6, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-7c77-96c5-55e56683f7a4"), "PT", 10, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-7ce2-8a55-7d04f7b7492d"), "ES", 9, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-7ced-a133-268441fe0b7a"), "NL", 11, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), "CA", 1, new Guid("01a2340d-0c00-7929-b187-182443a8d948"), true, 1 },
                    { new Guid("01a2340d-0c00-7fbb-a6fc-f0caa803db44"), "SE", 15, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null },
                    { new Guid("01a2340d-0c00-7fea-9eac-a76a965a1f80"), "PL", 19, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), true, null }
                });

            migrationBuilder.InsertData(
                table: "reference_catalog_names",
                columns: new[] { "reference_catalog_name_id", "administrative_division_id", "catalog_type_key", "country_id", "date_format_preset_id", "geographic_region_id", "language_code", "localized_display_name", "number_format_preset_id", "supported_language_id", "time_zone_catalog_id" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-7009-87e0-bdb74c11fa7e"), null, "TIME_ZONE", null, null, null, "en", "Eastern Time (Toronto)", null, null, new Guid("01a2340d-0c00-75b2-a53a-cd32653db07d") },
                    { new Guid("01a2340d-0c00-7016-a522-7851a18cd4d1"), null, "TIME_ZONE", null, null, null, "en", "Riyadh", null, null, new Guid("01a2340d-0c00-7ccf-aadd-756571fbe887") },
                    { new Guid("01a2340d-0c00-7020-926e-9e2242602c12"), null, "TIME_ZONE", null, null, null, "fr", "Oulianovsk", null, null, new Guid("01a2340d-0c00-72c6-b27f-930f601b026f") },
                    { new Guid("01a2340d-0c00-7023-924e-f2ebf7043228"), null, "TIME_ZONE", null, null, null, "en", "Asuncion", null, null, new Guid("01a2340d-0c00-7062-aad8-ce0eb1c9974a") },
                    { new Guid("01a2340d-0c00-7025-8633-db6a7cf173a3"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Europe centrale (Paris)", null, null, new Guid("01a2340d-0c00-7780-8721-5f06f58e57a0") },
                    { new Guid("01a2340d-0c00-7038-9c99-37272441b681"), null, "TIME_ZONE", null, null, null, "en", "Kosrae", null, null, new Guid("01a2340d-0c00-77d2-9921-ee00525407be") },
                    { new Guid("01a2340d-0c00-7049-8dbc-1c7bd0665ee2"), null, "TIME_ZONE", null, null, null, "en", "Atyrau", null, null, new Guid("01a2340d-0c00-72df-b93f-7f380939ef15") },
                    { new Guid("01a2340d-0c00-704f-855f-91985df41569"), null, "TIME_ZONE", null, null, null, "en", "Mazatlan", null, null, new Guid("01a2340d-0c00-7763-8ce1-9c1a369393a3") },
                    { new Guid("01a2340d-0c00-704f-87b9-fd3853dd5205"), null, "LANGUAGE", null, null, null, "en", "Portuguese", null, new Guid("01a2340d-0c00-7209-8911-a66d8bf21082"), null },
                    { new Guid("01a2340d-0c00-704f-ab2e-49a880d367d0"), null, "TIME_ZONE", null, null, null, "en", "Central European Time (Rome)", null, null, new Guid("01a2340d-0c00-75a6-b3e5-729cf6a39452") },
                    { new Guid("01a2340d-0c00-7054-b8e7-1f8afe69b162"), null, "TIME_ZONE", null, null, null, "en", "Gibraltar", null, null, new Guid("01a2340d-0c00-70af-b121-97de09b86604") },
                    { new Guid("01a2340d-0c00-7056-aad2-4195b6a91ac3"), null, "TIME_ZONE", null, null, null, "en", "Managua", null, null, new Guid("01a2340d-0c00-7b77-9b78-075e62db3d93") },
                    { new Guid("01a2340d-0c00-7056-b852-46ab5e4bdcea"), null, "TIME_ZONE", null, null, null, "fr", "Macquarie Island", null, null, new Guid("01a2340d-0c00-73a8-92ef-1dfbebf5126d") },
                    { new Guid("01a2340d-0c00-705b-925d-aa64661363c7"), null, "TIME_ZONE", null, null, null, "en", "Central European Time (Zurich)", null, null, new Guid("01a2340d-0c00-7046-a8c7-5610e40c62cf") },
                    { new Guid("01a2340d-0c00-705c-8e98-05584a7eeadd"), null, "TIME_ZONE", null, null, null, "en", "Fortaleza", null, null, new Guid("01a2340d-0c00-7828-b427-4e45dd266cb8") },
                    { new Guid("01a2340d-0c00-705d-b62e-95b42ddd5583"), null, "TIME_ZONE", null, null, null, "fr", "Managua", null, null, new Guid("01a2340d-0c00-7b77-9b78-075e62db3d93") },
                    { new Guid("01a2340d-0c00-7062-8bf6-a1653ad4262a"), null, "TIME_ZONE", null, null, null, "fr", "Melbourne", null, null, new Guid("01a2340d-0c00-7350-9dd4-370be2d952fe") },
                    { new Guid("01a2340d-0c00-7064-b960-eb3f1f254acb"), null, "TIME_ZONE", null, null, null, "en", "Saratov", null, null, new Guid("01a2340d-0c00-7baf-9f6c-2cf3895bf5bf") },
                    { new Guid("01a2340d-0c00-7066-92f1-7d8039255ac3"), null, "TIME_ZONE", null, null, null, "en", "Auckland", null, null, new Guid("01a2340d-0c00-74c1-9202-0212a8bd29a0") },
                    { new Guid("01a2340d-0c00-7072-beed-ace98196d0a3"), null, "TIME_ZONE", null, null, null, "fr", "Aktaou", null, null, new Guid("01a2340d-0c00-70c0-9e78-9afb69ac4a57") },
                    { new Guid("01a2340d-0c00-7074-86be-8facbbd146ed"), null, "TIME_ZONE", null, null, null, "fr", "Brisbane", null, null, new Guid("01a2340d-0c00-7064-a428-e5196bdccb92") },
                    { new Guid("01a2340d-0c00-7082-98b9-8d1f8afa8ac3"), null, "TIME_ZONE", null, null, null, "en", "Central European Time (Madrid)", null, null, new Guid("01a2340d-0c00-7cf5-8b72-fae5946f7985") },
                    { new Guid("01a2340d-0c00-7084-9ee9-700f3b946fc8"), null, "TIME_ZONE", null, null, null, "fr", "Kzyl Orda", null, null, new Guid("01a2340d-0c00-7394-b3d4-4c9ea21cb76a") },
                    { new Guid("01a2340d-0c00-7085-a591-095f74878fae"), null, "LANGUAGE", null, null, null, "en", "Spanish", null, new Guid("01a2340d-0c00-7d22-91cf-fef66a0210c2"), null },
                    { new Guid("01a2340d-0c00-7087-aad5-b297da06b19f"), null, "DATE_FORMAT", null, new Guid("01a2340d-0c00-7c27-9d77-f216f4272c45"), null, "en", "03/11/2026, 24-hour clock", null, null, null },
                    { new Guid("01a2340d-0c00-708c-87aa-c49204a0cdaa"), null, "TIME_ZONE", null, null, null, "en", "Pitcairn Islands", null, null, new Guid("01a2340d-0c00-7c19-8a05-ec2276dba85a") },
                    { new Guid("01a2340d-0c00-708e-afed-865696f585d1"), null, "TIME_ZONE", null, null, null, "en", "Cairo", null, null, new Guid("01a2340d-0c00-7287-9fbb-598a19f9ea91") },
                    { new Guid("01a2340d-0c00-7095-94c0-bc4c779607e6"), null, "TIME_ZONE", null, null, null, "fr", "Bougainville", null, null, new Guid("01a2340d-0c00-76d6-8599-3868c39ec10a") },
                    { new Guid("01a2340d-0c00-7099-91a9-375168cbee2b"), null, "TIME_ZONE", null, null, null, "fr", "La Rioja", null, null, new Guid("01a2340d-0c00-7f4b-81be-408b5119389d") },
                    { new Guid("01a2340d-0c00-709c-a61b-04722a82e496"), null, "TIME_ZONE", null, null, null, "fr", "Resolute", null, null, new Guid("01a2340d-0c00-7178-96e6-1f2db054dfff") },
                    { new Guid("01a2340d-0c00-709c-b8e4-1670f409454f"), null, "TIME_ZONE", null, null, null, "fr", "Kirov", null, null, new Guid("01a2340d-0c00-791f-8547-5a91ea152f1f") },
                    { new Guid("01a2340d-0c00-70a5-b62b-63da12dffc1f"), null, "TIME_ZONE", null, null, null, "en", "Central Time (Mexico City)", null, null, new Guid("01a2340d-0c00-7417-8ad7-0ea23004565b") },
                    { new Guid("01a2340d-0c00-70a6-83e6-bb9dc4ea6c7b"), null, "TIME_ZONE", null, null, null, "en", "Maceio", null, null, new Guid("01a2340d-0c00-703c-925b-6bdf66238cc8") },
                    { new Guid("01a2340d-0c00-70a8-a888-f8d6780ff36d"), null, "TIME_ZONE", null, null, null, "fr", "Vilnius", null, null, new Guid("01a2340d-0c00-7a0b-a84d-9158697669bc") },
                    { new Guid("01a2340d-0c00-70ad-9a8a-3d85811e96d8"), null, "TIME_ZONE", null, null, null, "fr", "Kolkata", null, null, new Guid("01a2340d-0c00-7c14-bac4-34b033f2780b") },
                    { new Guid("01a2340d-0c00-70af-beea-df4d5f5fe22f"), null, "TIME_ZONE", null, null, null, "fr", "Heure normale de l'Est (Cancún)", null, null, new Guid("01a2340d-0c00-79f8-a7c8-7cc00158017b") },
                    { new Guid("01a2340d-0c00-70b0-90ec-5a62b53397bc"), null, "TIME_ZONE", null, null, null, "fr", "Tchita", null, null, new Guid("01a2340d-0c00-781b-9fa8-b48ede950aa5") },
                    { new Guid("01a2340d-0c00-70b3-8bc8-2ece48ad0564"), null, "TIME_ZONE", null, null, null, "en", "Coordinated Universal Time (UTC)", null, null, new Guid("01a2340d-0c00-7b14-9e52-4835b426663e") },
                    { new Guid("01a2340d-0c00-70b7-95bb-8f2b8a17f917"), null, "TIME_ZONE", null, null, null, "fr", "San Luis", null, null, new Guid("01a2340d-0c00-7e55-bb21-e728817c96c1") },
                    { new Guid("01a2340d-0c00-70b8-85ba-8b0490b7b890"), null, "TIME_ZONE", null, null, null, "fr", "Ojinaga", null, null, new Guid("01a2340d-0c00-70fc-b5e5-8927358e5ee8") },
                    { new Guid("01a2340d-0c00-70b9-833a-59a10f69559e"), null, "TIME_ZONE", null, null, null, "fr", "Heure du Yukon (Whitehorse)", null, null, new Guid("01a2340d-0c00-782d-a148-82e90a357999") },
                    { new Guid("01a2340d-0c00-70b9-a0de-7c6292f7d2e6"), null, "TIME_ZONE", null, null, null, "en", "Baghdad", null, null, new Guid("01a2340d-0c00-7b84-9bab-d9f424d9a939") },
                    { new Guid("01a2340d-0c00-70ba-bb75-b91de4622f74"), null, "TIME_ZONE", null, null, null, "en", "Juneau", null, null, new Guid("01a2340d-0c00-7827-bf2f-df2d2822a5ed") },
                    { new Guid("01a2340d-0c00-70be-82e2-159bb39c7733"), null, "TIME_ZONE", null, null, null, "en", "Belem", null, null, new Guid("01a2340d-0c00-75e9-a493-93decc72fbab") },
                    { new Guid("01a2340d-0c00-70be-a007-5fb0c0131625"), null, "TIME_ZONE", null, null, null, "en", "Dushanbe", null, null, new Guid("01a2340d-0c00-7dce-965b-4282db47fbed") },
                    { new Guid("01a2340d-0c00-70c3-a809-7d6939f6466c"), null, "TIME_ZONE", null, null, null, "en", "Mauritius", null, null, new Guid("01a2340d-0c00-77b3-8f01-8e946f95f4f0") },
                    { new Guid("01a2340d-0c00-70c6-98d2-3c4e80c47d89"), null, "TIME_ZONE", null, null, null, "fr", "Lima", null, null, new Guid("01a2340d-0c00-7196-b7ee-fe7b0f410f8d") },
                    { new Guid("01a2340d-0c00-70ca-a43a-b2b117f5c274"), null, "TIME_ZONE", null, null, null, "fr", "Khandyga", null, null, new Guid("01a2340d-0c00-737b-a498-58d103e10468") },
                    { new Guid("01a2340d-0c00-70d1-89fc-4d11b9457b7f"), null, "TIME_ZONE", null, null, null, "en", "Kyzylorda", null, null, new Guid("01a2340d-0c00-7394-b3d4-4c9ea21cb76a") },
                    { new Guid("01a2340d-0c00-70e0-9369-c6ecb467a950"), null, "NUMBER_FORMAT", null, null, null, "en", "1.234,56 (Germany)", new Guid("01a2340d-0c00-775f-a105-bf6622bb052c"), null, null },
                    { new Guid("01a2340d-0c00-70e6-91e5-40b2c68d16f7"), null, "DATE_FORMAT", null, new Guid("01a2340d-0c00-7fad-99ab-87e5c2957171"), null, "en", "Nov 3, 2026, 12-hour clock", null, null, null },
                    { new Guid("01a2340d-0c00-70f9-ab89-695b1d849830"), null, "TIME_ZONE", null, null, null, "fr", "Açores", null, null, new Guid("01a2340d-0c00-7cdc-9bab-027defdbf6d3") },
                    { new Guid("01a2340d-0c00-70fa-8489-f055bf24ced5"), null, "TIME_ZONE", null, null, null, "fr", "Pago Pago", null, null, new Guid("01a2340d-0c00-7db7-911b-5515ef23e5c3") },
                    { new Guid("01a2340d-0c00-70fd-9da7-6f77399ff8a0"), null, "TIME_ZONE", null, null, null, "fr", "Samarcande", null, null, new Guid("01a2340d-0c00-7190-b96e-7a9822c61966") },
                    { new Guid("01a2340d-0c00-7105-884b-19997b8cf40d"), null, "TIME_ZONE", null, null, null, "en", "Kuching", null, null, new Guid("01a2340d-0c00-7c28-a42f-13db80e6e5e2") },
                    { new Guid("01a2340d-0c00-7106-b0c1-68ecc80a2297"), null, "TIME_ZONE", null, null, null, "en", "Baku", null, null, new Guid("01a2340d-0c00-7bf7-93da-fab92dadb634") },
                    { new Guid("01a2340d-0c00-710e-ad85-fc5a52fcc84b"), null, "TIME_ZONE", null, null, null, "fr", "Galápagos Islands", null, null, new Guid("01a2340d-0c00-758a-8181-66212c96f733") },
                    { new Guid("01a2340d-0c00-7118-8e8f-5cbd2eb9a021"), null, "TIME_ZONE", null, null, null, "en", "Prague", null, null, new Guid("01a2340d-0c00-7e5a-a471-6580619443ad") },
                    { new Guid("01a2340d-0c00-712b-946c-77cda0953782"), null, "NUMBER_FORMAT", null, null, null, "en", "1,234.56 (Canada, English)", new Guid("01a2340d-0c00-7979-ae4c-70ed9ca367b8"), null, null },
                    { new Guid("01a2340d-0c00-712f-a92f-9abda6be9b9f"), null, "TIME_ZONE", null, null, null, "fr", "Heure du Royaume-Uni (Londres)", null, null, new Guid("01a2340d-0c00-7a8a-bbb8-6c43ceac4b1f") },
                    { new Guid("01a2340d-0c00-7130-8d82-6927cbf8b604"), null, "TIME_ZONE", null, null, null, "fr", "Heure d'Irlande (Dublin)", null, null, new Guid("01a2340d-0c00-7167-ba06-40a3b404a23b") },
                    { new Guid("01a2340d-0c00-713a-9566-6d602bf5e0d5"), null, "TIME_ZONE", null, null, null, "en", "Tirane", null, null, new Guid("01a2340d-0c00-76e2-91e9-810c606e5233") },
                    { new Guid("01a2340d-0c00-7140-b3ed-0b62a7bd996f"), null, "TIME_ZONE", null, null, null, "en", "Novosibirsk", null, null, new Guid("01a2340d-0c00-74ae-b3ab-7fc35dc6346e") },
                    { new Guid("01a2340d-0c00-7146-8705-ba7bd4f4a4e3"), null, "TIME_ZONE", null, null, null, "fr", "Bahia de Banderas", null, null, new Guid("01a2340d-0c00-78ad-be9e-fd8ef52745ec") },
                    { new Guid("01a2340d-0c00-714e-b6b1-a02a0bdfb51a"), null, "TIME_ZONE", null, null, null, "fr", "Qatar", null, null, new Guid("01a2340d-0c00-77db-9edf-c2d196260c16") },
                    { new Guid("01a2340d-0c00-7152-93f1-afb922005185"), null, "TIME_ZONE", null, null, null, "en", "Central Time (Chicago)", null, null, new Guid("01a2340d-0c00-7098-9985-509c678d1c91") },
                    { new Guid("01a2340d-0c00-7154-932c-3e7db16fe3b2"), null, "TIME_ZONE", null, null, null, "fr", "Volgograd", null, null, new Guid("01a2340d-0c00-7e1d-a24b-518845dc28d4") },
                    { new Guid("01a2340d-0c00-715e-bc38-f0ab8f12f351"), null, "TIME_ZONE", null, null, null, "fr", "Cordoba", null, null, new Guid("01a2340d-0c00-7f11-9985-58de400cd5b5") },
                    { new Guid("01a2340d-0c00-7165-9197-02b016465f96"), null, "TIME_ZONE", null, null, null, "en", "Dawson", null, null, new Guid("01a2340d-0c00-7f46-b92a-f76bf6b186c0") },
                    { new Guid("01a2340d-0c00-716c-9ae0-36a0ffdee874"), null, "TIME_ZONE", null, null, null, "en", "Eastern Standard Time (Cancún)", null, null, new Guid("01a2340d-0c00-79f8-a7c8-7cc00158017b") },
                    { new Guid("01a2340d-0c00-7170-8a8c-496ec3ca5ba9"), null, "TIME_ZONE", null, null, null, "fr", "Erevan", null, null, new Guid("01a2340d-0c00-7f6c-a812-290653a18592") },
                    { new Guid("01a2340d-0c00-7176-bcac-24b072d24ffa"), null, "TIME_ZONE", null, null, null, "en", "Noronha", null, null, new Guid("01a2340d-0c00-71d9-815f-71fc6c101b6f") },
                    { new Guid("01a2340d-0c00-7177-aa50-13fe35ff2c01"), null, "TIME_ZONE", null, null, null, "en", "Seoul", null, null, new Guid("01a2340d-0c00-7b20-8524-0cb8c7b07b3a") },
                    { new Guid("01a2340d-0c00-7180-a55d-d050fc77e766"), null, "TIME_ZONE", null, null, null, "en", "Vilnius", null, null, new Guid("01a2340d-0c00-7a0b-a84d-9158697669bc") },
                    { new Guid("01a2340d-0c00-7183-a5d7-01a60dc16bd9"), null, "TIME_ZONE", null, null, null, "fr", "Monrovia", null, null, new Guid("01a2340d-0c00-7714-ae9f-eac3786e6387") },
                    { new Guid("01a2340d-0c00-7186-8049-42af27b1abce"), null, "TIME_ZONE", null, null, null, "en", "Almaty", null, null, new Guid("01a2340d-0c00-75e1-ae42-7670f471ee8f") },
                    { new Guid("01a2340d-0c00-718d-9c2a-c8905d15ca52"), null, "TIME_ZONE", null, null, null, "en", "Manaus", null, null, new Guid("01a2340d-0c00-714d-880f-9cd4e7c4b6fa") },
                    { new Guid("01a2340d-0c00-7191-ace9-1611412d2594"), null, "TIME_ZONE", null, null, null, "fr", "Amman", null, null, new Guid("01a2340d-0c00-70d1-9c48-1662304e32b8") },
                    { new Guid("01a2340d-0c00-7193-b287-a99ce3d170fd"), null, "TIME_ZONE", null, null, null, "fr", "Danmarkshavn", null, null, new Guid("01a2340d-0c00-7692-87a8-2ed17210293e") },
                    { new Guid("01a2340d-0c00-719f-b778-5df9a1c67c89"), null, "TIME_ZONE", null, null, null, "fr", "Chatham Islands", null, null, new Guid("01a2340d-0c00-76f9-a3d9-c9412b18860a") },
                    { new Guid("01a2340d-0c00-71a3-bba4-46d342e8dcb5"), null, "TIME_ZONE", null, null, null, "en", "Kolkata", null, null, new Guid("01a2340d-0c00-7c14-bac4-34b033f2780b") },
                    { new Guid("01a2340d-0c00-71af-b14d-7abae77cab8c"), null, "TIME_ZONE", null, null, null, "fr", "Eucla", null, null, new Guid("01a2340d-0c00-7f11-832d-d736b8c58441") },
                    { new Guid("01a2340d-0c00-71c3-8a38-548715d4f744"), null, "TIME_ZONE", null, null, null, "fr", "Kiritimati", null, null, new Guid("01a2340d-0c00-78e5-ab90-2dd006a47d91") },
                    { new Guid("01a2340d-0c00-71d2-a2d4-4bf30f25b64c"), null, "TIME_ZONE", null, null, null, "fr", "Tarawa", null, null, new Guid("01a2340d-0c00-7e31-8970-b857037d3c75") },
                    { new Guid("01a2340d-0c00-71e0-aeae-07b89043eb2b"), null, "TIME_ZONE", null, null, null, "en", "Metlakatla", null, null, new Guid("01a2340d-0c00-7309-8370-90ee1033005b") },
                    { new Guid("01a2340d-0c00-71e5-a7a8-4600d9f95d16"), null, "TIME_ZONE", null, null, null, "en", "Yakutat", null, null, new Guid("01a2340d-0c00-72bb-868a-cd3b7bc5f5bd") },
                    { new Guid("01a2340d-0c00-71e6-89ab-402cf8b5de30"), null, "TIME_ZONE", null, null, null, "en", "Rio Branco", null, null, new Guid("01a2340d-0c00-7867-b1e9-20a81592fd3c") },
                    { new Guid("01a2340d-0c00-71f6-9477-3287d6959432"), null, "TIME_ZONE", null, null, null, "fr", "Ouralsk", null, null, new Guid("01a2340d-0c00-7c12-b0b5-661e77b1c713") },
                    { new Guid("01a2340d-0c00-71f8-b7da-3abfc7d9dad5"), null, "TIME_ZONE", null, null, null, "fr", "Heure du Pacifique (Los Angeles)", null, null, new Guid("01a2340d-0c00-79ee-bda0-59c7ad4c8ca3") },
                    { new Guid("01a2340d-0c00-7200-a2a6-64e0b4af678e"), null, "TIME_ZONE", null, null, null, "en", "Campo Grande", null, null, new Guid("01a2340d-0c00-7271-99ae-45037c58b2a6") },
                    { new Guid("01a2340d-0c00-7200-adb4-180b5c95865b"), null, "TIME_ZONE", null, null, null, "en", "Faroe", null, null, new Guid("01a2340d-0c00-7976-8c47-54f88bd4a84e") },
                    { new Guid("01a2340d-0c00-7206-9f10-b4b1000cf309"), null, "TIME_ZONE", null, null, null, "en", "Guayaquil", null, null, new Guid("01a2340d-0c00-7b49-9f82-3c0fbdde8fd6") },
                    { new Guid("01a2340d-0c00-7214-a2d9-29c4b3cfd8c1"), null, "TIME_ZONE", null, null, null, "en", "Central European Time (Oslo)", null, null, new Guid("01a2340d-0c00-7ac8-b6b3-fe0833c33900") },
                    { new Guid("01a2340d-0c00-7215-8521-2c566dd48be7"), null, "TIME_ZONE", null, null, null, "en", "Tehran", null, null, new Guid("01a2340d-0c00-7998-94bc-be43bebdda94") },
                    { new Guid("01a2340d-0c00-7219-a86a-add730b93ed2"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Alaska (Anchorage)", null, null, new Guid("01a2340d-0c00-7433-a53d-c439ae72cb7b") },
                    { new Guid("01a2340d-0c00-721a-8cad-33d616714870"), null, "NUMBER_FORMAT", null, null, null, "fr", "1.234,56 (Allemagne)", new Guid("01a2340d-0c00-775f-a105-bf6622bb052c"), null, null },
                    { new Guid("01a2340d-0c00-7229-9dce-9aef4a520805"), null, "TIME_ZONE", null, null, null, "en", "Tucuman", null, null, new Guid("01a2340d-0c00-7d4d-becc-a47acabed4c3") },
                    { new Guid("01a2340d-0c00-7234-8e4b-1081ed39b648"), null, "TIME_ZONE", null, null, null, "en", "Kabul", null, null, new Guid("01a2340d-0c00-7865-8e17-9cf714e2e523") },
                    { new Guid("01a2340d-0c00-7240-b640-4bdde7dce256"), null, "TIME_ZONE", null, null, null, "en", "Montevideo", null, null, new Guid("01a2340d-0c00-7fe0-9cd4-ce4058a90e5c") },
                    { new Guid("01a2340d-0c00-7241-97ff-3f5d7116eea0"), null, "LANGUAGE", null, null, null, "en", "Italian", null, new Guid("01a2340d-0c00-7dfc-9ec9-33a269f71b8a"), null },
                    { new Guid("01a2340d-0c00-7241-9a3f-a3fd9944d29b"), null, "TIME_ZONE", null, null, null, "en", "Central European Time (Copenhagen)", null, null, new Guid("01a2340d-0c00-78d4-b984-d4f2418dfed0") },
                    { new Guid("01a2340d-0c00-7248-8f0f-b65709bf95cb"), null, "TIME_ZONE", null, null, null, "fr", "Nome", null, null, new Guid("01a2340d-0c00-7ae5-a3ca-24daaec02a4f") },
                    { new Guid("01a2340d-0c00-724e-a7e2-eb0b8a8e4749"), null, "TIME_ZONE", null, null, null, "en", "Tell City", null, null, new Guid("01a2340d-0c00-7a4b-aa69-d10b9cfe58cc") },
                    { new Guid("01a2340d-0c00-726a-b74f-7286b2127f16"), null, "TIME_ZONE", null, null, null, "en", "Rothera Station", null, null, new Guid("01a2340d-0c00-7606-a379-6d7c86812f9b") },
                    { new Guid("01a2340d-0c00-7272-80e3-df98a3a35721"), null, "TIME_ZONE", null, null, null, "en", "Norfolk Island", null, null, new Guid("01a2340d-0c00-742c-a1bb-c9bffde3f6b3") },
                    { new Guid("01a2340d-0c00-7275-99d5-be312f2c49f2"), null, "TIME_ZONE", null, null, null, "en", "Nauru", null, null, new Guid("01a2340d-0c00-79d9-a63b-5e3ee32304da") },
                    { new Guid("01a2340d-0c00-7278-b1a5-95e57c1afa93"), null, "TIME_ZONE", null, null, null, "en", "Eastern Time (Iqaluit)", null, null, new Guid("01a2340d-0c00-75d1-9b5d-3cc5b1eba92c") },
                    { new Guid("01a2340d-0c00-7279-9845-6a2286e043b6"), null, "TIME_ZONE", null, null, null, "en", "Yerevan", null, null, new Guid("01a2340d-0c00-7f6c-a812-290653a18592") },
                    { new Guid("01a2340d-0c00-727e-81c7-a2fc74126246"), null, "TIME_ZONE", null, null, null, "en", "Tallinn", null, null, new Guid("01a2340d-0c00-7e8e-8c66-bff7649d508d") },
                    { new Guid("01a2340d-0c00-728a-a0e5-cf505e50f70a"), null, "TIME_ZONE", null, null, null, "fr", "Krasnoïarsk", null, null, new Guid("01a2340d-0c00-7050-8c27-8a773a384d15") },
                    { new Guid("01a2340d-0c00-7293-9b2b-77e650122667"), null, "TIME_ZONE", null, null, null, "fr", "Moscou", null, null, new Guid("01a2340d-0c00-70a1-9a76-a2286ba4527c") },
                    { new Guid("01a2340d-0c00-72a0-9398-9e34cb32c7b7"), null, "DATE_FORMAT", null, new Guid("01a2340d-0c00-771a-a4b6-ac475ccbe2dc"), null, "fr", "03 nov. 2026, format 24 heures", null, null, null },
                    { new Guid("01a2340d-0c00-72a4-93ee-ac79a23f46ae"), null, "TIME_ZONE", null, null, null, "en", "Volgograd", null, null, new Guid("01a2340d-0c00-7e1d-a24b-518845dc28d4") },
                    { new Guid("01a2340d-0c00-72af-8782-6eb45f01789f"), null, "TIME_ZONE", null, null, null, "fr", "Guam", null, null, new Guid("01a2340d-0c00-7f26-867f-49532c8b61eb") },
                    { new Guid("01a2340d-0c00-72af-a8ca-df61fd321ac4"), null, "TIME_ZONE", null, null, null, "fr", "Saratov", null, null, new Guid("01a2340d-0c00-7baf-9f6c-2cf3895bf5bf") },
                    { new Guid("01a2340d-0c00-72bb-9628-d5767b66380a"), null, "TIME_ZONE", null, null, null, "fr", "Heure d'Hawaï (Honolulu)", null, null, new Guid("01a2340d-0c00-75fc-80e4-34cac504b462") },
                    { new Guid("01a2340d-0c00-72bd-8067-0119e9d3be1f"), null, "TIME_ZONE", null, null, null, "fr", "Malte", null, null, new Guid("01a2340d-0c00-7ac6-9f66-3b37e5056313") },
                    { new Guid("01a2340d-0c00-72bd-9a0a-a15917169f5b"), null, "TIME_ZONE", null, null, null, "fr", "Guyana", null, null, new Guid("01a2340d-0c00-7b6b-8636-0c018b3ed399") },
                    { new Guid("01a2340d-0c00-72c2-a713-04a23d9cf2dc"), null, "LANGUAGE", null, null, null, "en", "English", null, new Guid("01a2340d-0c00-7166-9c86-11060eff7df9"), null },
                    { new Guid("01a2340d-0c00-72c4-ad23-454b42c28059"), null, "TIME_ZONE", null, null, null, "fr", "Barnaul", null, null, new Guid("01a2340d-0c00-772e-b456-9ae5987c5332") },
                    { new Guid("01a2340d-0c00-72c6-a103-9a026d610268"), null, "TIME_ZONE", null, null, null, "fr", "Madère", null, null, new Guid("01a2340d-0c00-748d-9c80-df42d143332e") },
                    { new Guid("01a2340d-0c00-72c7-83aa-4490bf701ef9"), null, "TIME_ZONE", null, null, null, "fr", "Fidji", null, null, new Guid("01a2340d-0c00-705c-972e-e2d151cb0b9d") },
                    { new Guid("01a2340d-0c00-72c7-ad0b-fc3b4726f85e"), null, "TIME_ZONE", null, null, null, "fr", "Karachi", null, null, new Guid("01a2340d-0c00-7e70-8086-d0fec635527a") },
                    { new Guid("01a2340d-0c00-72c7-bd94-98246c54c02a"), null, "TIME_ZONE", null, null, null, "fr", "Heure des Rocheuses (Denver)", null, null, new Guid("01a2340d-0c00-7e59-9e3a-f35298014541") },
                    { new Guid("01a2340d-0c00-72d7-bce4-dc0f6a732d46"), null, "NUMBER_FORMAT", null, null, null, "fr", "1,234.56 (Mexique)", new Guid("01a2340d-0c00-7b3c-b740-c5f6edc28487"), null, null },
                    { new Guid("01a2340d-0c00-72dc-9ac4-bba54aa9a36c"), null, "TIME_ZONE", null, null, null, "en", "Santiago", null, null, new Guid("01a2340d-0c00-7f42-b6a2-07a0ea2a9f69") },
                    { new Guid("01a2340d-0c00-72e0-985b-9acf33a3d295"), null, "TIME_ZONE", null, null, null, "fr", "Menominee", null, null, new Guid("01a2340d-0c00-7289-8e7a-68f42efa4c97") },
                    { new Guid("01a2340d-0c00-72ef-a71e-5cbd050370ec"), null, "TIME_ZONE", null, null, null, "en", "Simferopol", null, null, new Guid("01a2340d-0c00-73b3-bcc0-f09d5132c628") },
                    { new Guid("01a2340d-0c00-72f2-b265-871758708be6"), null, "TIME_ZONE", null, null, null, "en", "Irish Time (Dublin)", null, null, new Guid("01a2340d-0c00-7167-ba06-40a3b404a23b") },
                    { new Guid("01a2340d-0c00-72f5-b117-7d54e45d95c0"), null, "TIME_ZONE", null, null, null, "fr", "Busingen", null, null, new Guid("01a2340d-0c00-7446-ae8c-d7fcc64f5625") },
                    { new Guid("01a2340d-0c00-7300-9966-07edbc94edb9"), null, "TIME_ZONE", null, null, null, "fr", "Fakaofo", null, null, new Guid("01a2340d-0c00-74b4-a065-150181714326") },
                    { new Guid("01a2340d-0c00-7301-88e2-cc99a006647e"), null, "TIME_ZONE", null, null, null, "fr", "Port Moresby", null, null, new Guid("01a2340d-0c00-7cdc-92d0-96424ba83bc0") },
                    { new Guid("01a2340d-0c00-7302-a57d-2b3f38e3fd7b"), null, "TIME_ZONE", null, null, null, "fr", "Apia", null, null, new Guid("01a2340d-0c00-75c5-8a3a-2e8a0a88764c") },
                    { new Guid("01a2340d-0c00-7304-920d-e534402b9d3d"), null, "TIME_ZONE", null, null, null, "en", "Cayenne", null, null, new Guid("01a2340d-0c00-74b5-8549-c13201f80cc9") },
                    { new Guid("01a2340d-0c00-7310-ae05-0c846f08ebcb"), null, "TIME_ZONE", null, null, null, "en", "Famagusta", null, null, new Guid("01a2340d-0c00-7a43-8cb7-294f16938c14") },
                    { new Guid("01a2340d-0c00-7320-9c6a-5f78a938ae98"), null, "TIME_ZONE", null, null, null, "fr", "Lagos", null, null, new Guid("01a2340d-0c00-7be5-b0e5-f677d9562d74") },
                    { new Guid("01a2340d-0c00-7329-bd07-53894cf1570c"), null, "TIME_ZONE", null, null, null, "en", "Nicosia", null, null, new Guid("01a2340d-0c00-75b4-9066-af5a6d806d7b") },
                    { new Guid("01a2340d-0c00-732f-a9b4-8c6f551c1b1c"), null, "TIME_ZONE", null, null, null, "en", "Azores", null, null, new Guid("01a2340d-0c00-7cdc-9bab-027defdbf6d3") },
                    { new Guid("01a2340d-0c00-733b-a63c-6202a76baf14"), null, "TIME_ZONE", null, null, null, "fr", "Broken Hill", null, null, new Guid("01a2340d-0c00-73d3-9e1a-d957180b4a33") },
                    { new Guid("01a2340d-0c00-733d-afdb-412c06596c22"), null, "TIME_ZONE", null, null, null, "en", "Colombo", null, null, new Guid("01a2340d-0c00-7f46-a9d4-d1026e1fd1da") },
                    { new Guid("01a2340d-0c00-7342-a47f-4f267b289f2c"), null, "TIME_ZONE", null, null, null, "en", "Beulah", null, null, new Guid("01a2340d-0c00-7ab3-a343-83172e264dc4") },
                    { new Guid("01a2340d-0c00-7343-898e-ebce4ed48c67"), null, "TIME_ZONE", null, null, null, "fr", "Atikokan", null, null, new Guid("01a2340d-0c00-7a4c-aed2-6f65523e4004") },
                    { new Guid("01a2340d-0c00-7354-b8e7-daa3e072f4c6"), null, "NUMBER_FORMAT", null, null, null, "en", "1,234.56 (Mexico)", new Guid("01a2340d-0c00-7b3c-b740-c5f6edc28487"), null, null },
                    { new Guid("01a2340d-0c00-7363-bd2f-c655ed49174f"), null, "TIME_ZONE", null, null, null, "fr", "Beyrouth", null, null, new Guid("01a2340d-0c00-7866-a27a-f58c949e572d") },
                    { new Guid("01a2340d-0c00-7365-84cf-7bc85dde068b"), null, "TIME_ZONE", null, null, null, "en", "Ulyanovsk", null, null, new Guid("01a2340d-0c00-72c6-b27f-930f601b026f") },
                    { new Guid("01a2340d-0c00-7367-b297-e24ba8ec3f68"), null, "TIME_ZONE", null, null, null, "fr", "Tell City [Indiana]", null, null, new Guid("01a2340d-0c00-7a4b-aa69-d10b9cfe58cc") },
                    { new Guid("01a2340d-0c00-7367-b697-329453c1c60c"), null, "TIME_ZONE", null, null, null, "fr", "Kwajalein Atoll", null, null, new Guid("01a2340d-0c00-74d0-9eb9-a6e0d0c4b306") },
                    { new Guid("01a2340d-0c00-736f-b1b8-a984a33f9a34"), null, "TIME_ZONE", null, null, null, "en", "Omsk", null, null, new Guid("01a2340d-0c00-7064-b2d9-9043b043962f") },
                    { new Guid("01a2340d-0c00-7381-b705-1f628875f3f6"), null, "TIME_ZONE", null, null, null, "en", "Darwin", null, null, new Guid("01a2340d-0c00-7d6b-8db4-a8c2cda8b05e") },
                    { new Guid("01a2340d-0c00-7383-89cc-e909c3f323b9"), null, "TIME_ZONE", null, null, null, "fr", "Tallinn", null, null, new Guid("01a2340d-0c00-7e8e-8c66-bff7649d508d") },
                    { new Guid("01a2340d-0c00-738a-ab03-b4a506a243ce"), null, "TIME_ZONE", null, null, null, "en", "Central European Time (Warsaw)", null, null, new Guid("01a2340d-0c00-7e0e-887d-6cf284a4c632") },
                    { new Guid("01a2340d-0c00-738f-b4f1-bad3718591a5"), null, "TIME_ZONE", null, null, null, "en", "Palmer Land", null, null, new Guid("01a2340d-0c00-7900-be2c-ae131d781a85") },
                    { new Guid("01a2340d-0c00-7390-bf23-07c200ccc88b"), null, "TIME_ZONE", null, null, null, "fr", "La Barbade", null, null, new Guid("01a2340d-0c00-707f-82bb-f3f9012aed08") },
                    { new Guid("01a2340d-0c00-7396-8878-f71146ac6b3f"), null, "TIME_ZONE", null, null, null, "fr", "Vevay [Indiana]", null, null, new Guid("01a2340d-0c00-7a24-a43d-396ebdffd450") },
                    { new Guid("01a2340d-0c00-73a5-af67-26750b6db63b"), null, "TIME_ZONE", null, null, null, "fr", "Caracas", null, null, new Guid("01a2340d-0c00-7b46-bead-d33ee4b3a550") },
                    { new Guid("01a2340d-0c00-73ab-bfa6-2552ddd4012c"), null, "LANGUAGE", null, null, null, "fr", "Espagnol", null, new Guid("01a2340d-0c00-7d22-91cf-fef66a0210c2"), null },
                    { new Guid("01a2340d-0c00-73b2-90c2-80dcd3ec0935"), null, "TIME_ZONE", null, null, null, "fr", "Yakutat", null, null, new Guid("01a2340d-0c00-72bb-868a-cd3b7bc5f5bd") },
                    { new Guid("01a2340d-0c00-73b4-a60e-746692207995"), null, "TIME_ZONE", null, null, null, "fr", "Matamoros", null, null, new Guid("01a2340d-0c00-77f5-98f5-c504c607df2c") },
                    { new Guid("01a2340d-0c00-73b6-beeb-d6e6e5f2026d"), null, "TIME_ZONE", null, null, null, "en", "New Salem", null, null, new Guid("01a2340d-0c00-7efb-a074-b199dc8fde0b") },
                    { new Guid("01a2340d-0c00-73d1-8542-229bcaaa81ff"), null, "TIME_ZONE", null, null, null, "fr", "Sao Paulo", null, null, new Guid("01a2340d-0c00-7460-b49a-dc1e5b094952") },
                    { new Guid("01a2340d-0c00-73d8-8dec-a206607586e9"), null, "TIME_ZONE", null, null, null, "en", "Apia", null, null, new Guid("01a2340d-0c00-75c5-8a3a-2e8a0a88764c") },
                    { new Guid("01a2340d-0c00-73d8-9ac2-919c1c316583"), null, "TIME_ZONE", null, null, null, "fr", "Heure des Rocheuses (Chihuahua)", null, null, new Guid("01a2340d-0c00-7b0f-8243-74cb339a05c1") },
                    { new Guid("01a2340d-0c00-73db-b53a-e6c2463005de"), null, "TIME_ZONE", null, null, null, "fr", "Novossibirsk", null, null, new Guid("01a2340d-0c00-74ae-b3ab-7fc35dc6346e") },
                    { new Guid("01a2340d-0c00-73e8-b4b4-00e904cb7a7b"), null, "LANGUAGE", null, null, null, "fr", "Français", null, new Guid("01a2340d-0c00-72f2-9d65-46d11946da3e"), null },
                    { new Guid("01a2340d-0c00-73f4-9323-0aa563138625"), null, "TIME_ZONE", null, null, null, "en", "Tunis", null, null, new Guid("01a2340d-0c00-75e2-a5a4-7557bba1fe0f") },
                    { new Guid("01a2340d-0c00-73fb-8fee-1b804ec67ab6"), null, "DATE_FORMAT", null, new Guid("01a2340d-0c00-77c8-acb8-a940c8e289df"), null, "fr", "2026-11-03, format 12 heures", null, null, null },
                    { new Guid("01a2340d-0c00-73fb-ae01-8cef73c3deb9"), null, "TIME_ZONE", null, null, null, "en", "Pago Pago", null, null, new Guid("01a2340d-0c00-7db7-911b-5515ef23e5c3") },
                    { new Guid("01a2340d-0c00-73ff-9c37-60f87b9a075b"), null, "TIME_ZONE", null, null, null, "en", "Central European Time (Stockholm)", null, null, new Guid("01a2340d-0c00-7718-8aec-f258ad008ba3") },
                    { new Guid("01a2340d-0c00-7408-b967-e1e3cef6fc55"), null, "TIME_ZONE", null, null, null, "fr", "Tripoli (Libye)", null, null, new Guid("01a2340d-0c00-7177-9cab-8878cfee87d1") },
                    { new Guid("01a2340d-0c00-7410-8e14-9c160319b9a4"), null, "TIME_ZONE", null, null, null, "en", "Casey Station", null, null, new Guid("01a2340d-0c00-73ad-a585-f5bd54326ee6") },
                    { new Guid("01a2340d-0c00-741d-b671-79cc5607a49f"), null, "TIME_ZONE", null, null, null, "fr", "Sitka", null, null, new Guid("01a2340d-0c00-788a-b091-2039e85d7cfa") },
                    { new Guid("01a2340d-0c00-742e-9aa3-12512fcdb1fd"), null, "TIME_ZONE", null, null, null, "fr", "Montevideo", null, null, new Guid("01a2340d-0c00-7fe0-9cd4-ce4058a90e5c") },
                    { new Guid("01a2340d-0c00-742e-aeff-62212dbf3378"), null, "TIME_ZONE", null, null, null, "en", "Goose Bay", null, null, new Guid("01a2340d-0c00-78c5-999b-2892b820ae87") },
                    { new Guid("01a2340d-0c00-7431-a17a-5a7a8ff0080d"), null, "NUMBER_FORMAT", null, null, null, "fr", "1,234.56 (États-Unis)", new Guid("01a2340d-0c00-7565-8a50-247337557082"), null, null },
                    { new Guid("01a2340d-0c00-7437-8bed-cd54d2e24094"), null, "TIME_ZONE", null, null, null, "en", "Minsk", null, null, new Guid("01a2340d-0c00-7594-8b38-2a4dc11aa195") },
                    { new Guid("01a2340d-0c00-7438-884b-dd11d3921b13"), null, "TIME_ZONE", null, null, null, "en", "Thule", null, null, new Guid("01a2340d-0c00-78b8-835b-bb23ce358d31") },
                    { new Guid("01a2340d-0c00-743e-9152-0fc5a7bc2e9e"), null, "TIME_ZONE", null, null, null, "fr", "Thimphu", null, null, new Guid("01a2340d-0c00-7908-9dfc-c3ac7ab563bb") },
                    { new Guid("01a2340d-0c00-7440-b7d2-7be941834513"), null, "TIME_ZONE", null, null, null, "fr", "Nuuk", null, null, new Guid("01a2340d-0c00-7dad-9524-4cabba0583a0") },
                    { new Guid("01a2340d-0c00-7444-9a6a-9f4004e2f38f"), null, "TIME_ZONE", null, null, null, "fr", "Prague", null, null, new Guid("01a2340d-0c00-7e5a-a471-6580619443ad") },
                    { new Guid("01a2340d-0c00-7445-a31e-df91bb004d2b"), null, "TIME_ZONE", null, null, null, "fr", "Darwin", null, null, new Guid("01a2340d-0c00-7d6b-8db4-a8c2cda8b05e") },
                    { new Guid("01a2340d-0c00-7447-b2e4-77153c96df67"), null, "TIME_ZONE", null, null, null, "en", "Cordoba", null, null, new Guid("01a2340d-0c00-7f11-9985-58de400cd5b5") },
                    { new Guid("01a2340d-0c00-745b-8b5d-e428430a46c2"), null, "TIME_ZONE", null, null, null, "en", "Pacific Time (Tijuana)", null, null, new Guid("01a2340d-0c00-773e-8141-daff02f5b0b9") },
                    { new Guid("01a2340d-0c00-7460-b22f-a8c59923d08e"), null, "TIME_ZONE", null, null, null, "en", "Melbourne", null, null, new Guid("01a2340d-0c00-7350-9dd4-370be2d952fe") },
                    { new Guid("01a2340d-0c00-7462-99bc-e604715d00ea"), null, "TIME_ZONE", null, null, null, "en", "Guadalcanal", null, null, new Guid("01a2340d-0c00-7960-a8e2-398bb7ffc44b") },
                    { new Guid("01a2340d-0c00-7466-9fc4-aa7325c9128a"), null, "TIME_ZONE", null, null, null, "fr", "Fortaleza", null, null, new Guid("01a2340d-0c00-7828-b427-4e45dd266cb8") },
                    { new Guid("01a2340d-0c00-7468-af14-2486bbdd8d40"), null, "TIME_ZONE", null, null, null, "fr", "Temps universel coordonné (UTC)", null, null, new Guid("01a2340d-0c00-7b14-9e52-4835b426663e") },
                    { new Guid("01a2340d-0c00-746b-bb7e-2b914e2a8d3d"), null, "TIME_ZONE", null, null, null, "en", "Easter Island", null, null, new Guid("01a2340d-0c00-7ee2-9723-764e1d50b069") },
                    { new Guid("01a2340d-0c00-7479-96c6-aae75314e584"), null, "TIME_ZONE", null, null, null, "fr", "Riyad", null, null, new Guid("01a2340d-0c00-7ccf-aadd-756571fbe887") },
                    { new Guid("01a2340d-0c00-747d-9f0e-652cfd77ff40"), null, "TIME_ZONE", null, null, null, "fr", "Marengo [Indiana]", null, null, new Guid("01a2340d-0c00-7a64-9137-e298db5a1375") },
                    { new Guid("01a2340d-0c00-747e-805e-4d2adef617d3"), null, "TIME_ZONE", null, null, null, "en", "Dawson Creek", null, null, new Guid("01a2340d-0c00-7bb7-9741-bed4a0ffe8f8") },
                    { new Guid("01a2340d-0c00-7483-9254-b7476352bef5"), null, "TIME_ZONE", null, null, null, "fr", "Catamarca", null, null, new Guid("01a2340d-0c00-74cd-9f2d-22acd1905528") },
                    { new Guid("01a2340d-0c00-7483-ac56-60c9cad2cdfe"), null, "TIME_ZONE", null, null, null, "en", "Budapest", null, null, new Guid("01a2340d-0c00-7357-ac01-e801bbbef386") },
                    { new Guid("01a2340d-0c00-7484-bd97-eb200f0e84d1"), null, "TIME_ZONE", null, null, null, "fr", "Détroit", null, null, new Guid("01a2340d-0c00-76ed-88a6-a520e86f6d6d") },
                    { new Guid("01a2340d-0c00-74a1-ab95-01f6d6643b61"), null, "TIME_ZONE", null, null, null, "fr", "Costa Rica", null, null, new Guid("01a2340d-0c00-7724-8dd5-4dac4383a9d2") },
                    { new Guid("01a2340d-0c00-74a4-86b3-ec92a2bc1cd9"), null, "TIME_ZONE", null, null, null, "fr", "Monticello [Kentucky]", null, null, new Guid("01a2340d-0c00-7feb-ba11-1f31ca8ba4aa") },
                    { new Guid("01a2340d-0c00-74a7-8cc1-6f7c41695fda"), null, "TIME_ZONE", null, null, null, "en", "Makassar", null, null, new Guid("01a2340d-0c00-76a1-bc62-ac4ecb466e58") },
                    { new Guid("01a2340d-0c00-74b1-bb8f-6e40b958521a"), null, "TIME_ZONE", null, null, null, "en", "Hobart", null, null, new Guid("01a2340d-0c00-7c1b-b619-b99c7de5d509") },
                    { new Guid("01a2340d-0c00-74b2-bbc7-e550779ecf65"), null, "TIME_ZONE", null, null, null, "fr", "Sydney", null, null, new Guid("01a2340d-0c00-7be6-a159-e79e7a7a7c5a") },
                    { new Guid("01a2340d-0c00-74c1-bc0c-34aaed345a59"), null, "TIME_ZONE", null, null, null, "fr", "Khartoum", null, null, new Guid("01a2340d-0c00-7b0d-8301-bf1c8f9d78ed") },
                    { new Guid("01a2340d-0c00-74c4-b495-97a2ad95504d"), null, "TIME_ZONE", null, null, null, "en", "Eastern Time (New York)", null, null, new Guid("01a2340d-0c00-715b-8eca-97ffc6a3e642") },
                    { new Guid("01a2340d-0c00-74ca-961f-2404c58178ea"), null, "TIME_ZONE", null, null, null, "fr", "Campo Grande", null, null, new Guid("01a2340d-0c00-7271-99ae-45037c58b2a6") },
                    { new Guid("01a2340d-0c00-74cc-94d1-4dbf3e9f23ea"), null, "TIME_ZONE", null, null, null, "fr", "Tokyo", null, null, new Guid("01a2340d-0c00-767d-9a2f-80f2664f0fbc") },
                    { new Guid("01a2340d-0c00-74ce-9600-f3617610fab0"), null, "TIME_ZONE", null, null, null, "en", "Scoresbysund", null, null, new Guid("01a2340d-0c00-79c8-b0dc-5c71699816d4") },
                    { new Guid("01a2340d-0c00-74d3-9211-591ada2b3865"), null, "TIME_ZONE", null, null, null, "en", "Sakhalin", null, null, new Guid("01a2340d-0c00-7dca-8ebc-a6b35c9b0834") },
                    { new Guid("01a2340d-0c00-74e8-9ccd-cb97cea64460"), null, "TIME_ZONE", null, null, null, "fr", "Rothera Station", null, null, new Guid("01a2340d-0c00-7606-a379-6d7c86812f9b") },
                    { new Guid("01a2340d-0c00-74e9-ad00-d07c8a348edb"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Europe centrale (Berlin)", null, null, new Guid("01a2340d-0c00-7add-8a17-9897835f69db") },
                    { new Guid("01a2340d-0c00-74f1-98ab-2beef1a62f0a"), null, "TIME_ZONE", null, null, null, "en", "Bermuda", null, null, new Guid("01a2340d-0c00-711a-b1c7-d60198400806") },
                    { new Guid("01a2340d-0c00-74fe-afa0-f33c9971fc01"), null, "TIME_ZONE", null, null, null, "fr", "Rankin Inlet", null, null, new Guid("01a2340d-0c00-7b55-b1c6-d487dcf0e4a0") },
                    { new Guid("01a2340d-0c00-7509-b8d2-040388f13ca5"), null, "TIME_ZONE", null, null, null, "en", "Tashkent", null, null, new Guid("01a2340d-0c00-7b17-b26c-86398971e01d") },
                    { new Guid("01a2340d-0c00-750e-81df-763f4d48e934"), null, "TIME_ZONE", null, null, null, "fr", "Dili", null, null, new Guid("01a2340d-0c00-7a93-a1cf-5c5d11738389") },
                    { new Guid("01a2340d-0c00-750e-9460-1873957e4bc5"), null, "TIME_ZONE", null, null, null, "fr", "Maurice", null, null, new Guid("01a2340d-0c00-77b3-8f01-8e946f95f4f0") },
                    { new Guid("01a2340d-0c00-7511-9e5c-31faef35a855"), null, "TIME_ZONE", null, null, null, "fr", "Beulah (Dakota du Nord)", null, null, new Guid("01a2340d-0c00-7ab3-a343-83172e264dc4") },
                    { new Guid("01a2340d-0c00-751a-be81-53661bdb3eb3"), null, "TIME_ZONE", null, null, null, "fr", "Kuching", null, null, new Guid("01a2340d-0c00-7c28-a42f-13db80e6e5e2") },
                    { new Guid("01a2340d-0c00-751c-b45c-659aae37cb28"), null, "TIME_ZONE", null, null, null, "en", "Rankin Inlet", null, null, new Guid("01a2340d-0c00-7b55-b1c6-d487dcf0e4a0") },
                    { new Guid("01a2340d-0c00-751d-bce8-28bf363cfa3e"), null, "TIME_ZONE", null, null, null, "en", "Broken Hill", null, null, new Guid("01a2340d-0c00-73d3-9e1a-d957180b4a33") },
                    { new Guid("01a2340d-0c00-751e-a34c-d14ab9e12357"), null, "TIME_ZONE", null, null, null, "en", "Marquesas Islands", null, null, new Guid("01a2340d-0c00-7804-9de2-cdcb35991517") },
                    { new Guid("01a2340d-0c00-7524-8fde-fb523def920c"), null, "TIME_ZONE", null, null, null, "fr", "Nairobi", null, null, new Guid("01a2340d-0c00-7316-8219-74dcf4f562b8") },
                    { new Guid("01a2340d-0c00-752a-8c02-b58919e20972"), null, "TIME_ZONE", null, null, null, "fr", "Saint-Domingue", null, null, new Guid("01a2340d-0c00-7554-81a1-9fe875977150") },
                    { new Guid("01a2340d-0c00-752c-97ee-cb9db1aa9bd3"), null, "LANGUAGE", null, null, null, "fr", "Allemand", null, new Guid("01a2340d-0c00-7777-bf20-349b18a46f38"), null },
                    { new Guid("01a2340d-0c00-7532-b73b-8334b1dd5f26"), null, "TIME_ZONE", null, null, null, "fr", "Îles Canaries", null, null, new Guid("01a2340d-0c00-758c-affa-b71bac728fb9") },
                    { new Guid("01a2340d-0c00-7536-b373-ff6b27941a94"), null, "TIME_ZONE", null, null, null, "fr", "Tachkent", null, null, new Guid("01a2340d-0c00-7b17-b26c-86398971e01d") },
                    { new Guid("01a2340d-0c00-7537-b0e6-2eca8a54bd13"), null, "TIME_ZONE", null, null, null, "en", "Oral", null, null, new Guid("01a2340d-0c00-7c12-b0b5-661e77b1c713") },
                    { new Guid("01a2340d-0c00-753b-94da-ba17a015b737"), null, "TIME_ZONE", null, null, null, "en", "Mountain Standard Time (Phoenix)", null, null, new Guid("01a2340d-0c00-7708-8a66-88f11f99a6ae") },
                    { new Guid("01a2340d-0c00-753e-b417-30e02ed6ee0d"), null, "TIME_ZONE", null, null, null, "fr", "Ust-Nera", null, null, new Guid("01a2340d-0c00-7b78-92f2-567815a1a28c") },
                    { new Guid("01a2340d-0c00-7545-a085-ecfbb34749f7"), null, "TIME_ZONE", null, null, null, "en", "Kyiv", null, null, new Guid("01a2340d-0c00-7455-bf6e-52021cfc5e7e") },
                    { new Guid("01a2340d-0c00-754f-946d-b1e7213f8c5a"), null, "TIME_ZONE", null, null, null, "en", "Port Moresby", null, null, new Guid("01a2340d-0c00-7cdc-92d0-96424ba83bc0") },
                    { new Guid("01a2340d-0c00-7550-9fa5-411cb10842a8"), null, "TIME_ZONE", null, null, null, "en", "Louisville", null, null, new Guid("01a2340d-0c00-7e5a-93c8-c05bf84d5809") },
                    { new Guid("01a2340d-0c00-755c-bba5-d1501aaa3c21"), null, "TIME_ZONE", null, null, null, "en", "Belgrade", null, null, new Guid("01a2340d-0c00-7bce-b806-93fc56d86d46") },
                    { new Guid("01a2340d-0c00-7562-8737-224b26fa6f4c"), null, "TIME_ZONE", null, null, null, "en", "Macquarie Island", null, null, new Guid("01a2340d-0c00-73a8-92ef-1dfbebf5126d") },
                    { new Guid("01a2340d-0c00-7562-b9ad-4e5bf0c895d6"), null, "TIME_ZONE", null, null, null, "fr", "Blanc-Sablon", null, null, new Guid("01a2340d-0c00-72b5-b1c7-24ef968f6d3b") },
                    { new Guid("01a2340d-0c00-7563-a6ba-c8fc4c7db88c"), null, "TIME_ZONE", null, null, null, "fr", "Porto Velho", null, null, new Guid("01a2340d-0c00-7fd4-a0d3-49a988c2c90e") },
                    { new Guid("01a2340d-0c00-7566-b8ad-fdff7bc1fda2"), null, "TIME_ZONE", null, null, null, "fr", "Casey Station", null, null, new Guid("01a2340d-0c00-73ad-a585-f5bd54326ee6") },
                    { new Guid("01a2340d-0c00-756a-829a-39669ac8b7d9"), null, "TIME_ZONE", null, null, null, "en", "Ust-Nera", null, null, new Guid("01a2340d-0c00-7b78-92f2-567815a1a28c") },
                    { new Guid("01a2340d-0c00-756f-9338-7dd443257fa8"), null, "TIME_ZONE", null, null, null, "fr", "Davis", null, null, new Guid("01a2340d-0c00-7807-99bb-282763ce447b") },
                    { new Guid("01a2340d-0c00-757a-9c38-83a6a7b05ec6"), null, "TIME_ZONE", null, null, null, "fr", "Macassar", null, null, new Guid("01a2340d-0c00-76a1-bc62-ac4ecb466e58") },
                    { new Guid("01a2340d-0c00-757b-92ad-e3ef1948bdc5"), null, "TIME_ZONE", null, null, null, "fr", "New Salem (Dakota du Nord)", null, null, new Guid("01a2340d-0c00-7efb-a074-b199dc8fde0b") },
                    { new Guid("01a2340d-0c00-757c-ba5f-ef41c25c340e"), null, "TIME_ZONE", null, null, null, "fr", "Chisinau", null, null, new Guid("01a2340d-0c00-7e80-8516-65a8a9108bcd") },
                    { new Guid("01a2340d-0c00-757d-95ad-d2d08bfcce45"), null, "TIME_ZONE", null, null, null, "en", "Malta", null, null, new Guid("01a2340d-0c00-7ac6-9f66-3b37e5056313") },
                    { new Guid("01a2340d-0c00-7585-9181-ccae1869f1c4"), null, "TIME_ZONE", null, null, null, "fr", "Alger", null, null, new Guid("01a2340d-0c00-74fc-bbc1-3a159310fe5b") },
                    { new Guid("01a2340d-0c00-758b-a43d-11393df3be23"), null, "TIME_ZONE", null, null, null, "en", "Qatar", null, null, new Guid("01a2340d-0c00-77db-9edf-c2d196260c16") },
                    { new Guid("01a2340d-0c00-758b-af82-f22be2eeae5a"), null, "TIME_ZONE", null, null, null, "en", "Aqtobe", null, null, new Guid("01a2340d-0c00-76f1-b60d-ee08c4c6dc4d") },
                    { new Guid("01a2340d-0c00-7590-bf25-998bc0ade3bf"), null, "TIME_ZONE", null, null, null, "fr", "Center (Dakota du Nord)", null, null, new Guid("01a2340d-0c00-7c0c-bbb0-53b5eb968f01") },
                    { new Guid("01a2340d-0c00-7595-868f-f02d2897b655"), null, "TIME_ZONE", null, null, null, "fr", "Vostok Station", null, null, new Guid("01a2340d-0c00-7223-be34-1768beab29da") },
                    { new Guid("01a2340d-0c00-75a1-aed9-f87d7872fe23"), null, "TIME_ZONE", null, null, null, "fr", "Astrakhan", null, null, new Guid("01a2340d-0c00-740f-b6ec-a8549c1f017b") },
                    { new Guid("01a2340d-0c00-75b4-a20d-ce0e04570075"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Europe de l'Est (Helsinki)", null, null, new Guid("01a2340d-0c00-7eb3-98c1-8e7138797586") },
                    { new Guid("01a2340d-0c00-75b9-a1db-4c29e3b1eeff"), null, "TIME_ZONE", null, null, null, "en", "Noumea", null, null, new Guid("01a2340d-0c00-76a7-84ea-d99082e155d4") },
                    { new Guid("01a2340d-0c00-75c1-9938-a6631ab721fb"), null, "TIME_ZONE", null, null, null, "fr", "Rio Gallegos", null, null, new Guid("01a2340d-0c00-7c30-beb8-3c544c7347be") },
                    { new Guid("01a2340d-0c00-75c1-b60c-fb37cbd32773"), null, "TIME_ZONE", null, null, null, "fr", "Martinique", null, null, new Guid("01a2340d-0c00-741d-9138-03c5f17cc476") },
                    { new Guid("01a2340d-0c00-75c6-97f6-4598a2c02fa2"), null, "TIME_ZONE", null, null, null, "en", "Guyana", null, null, new Guid("01a2340d-0c00-7b6b-8636-0c018b3ed399") },
                    { new Guid("01a2340d-0c00-75d6-b640-b67e9f14c200"), null, "TIME_ZONE", null, null, null, "en", "Thimphu", null, null, new Guid("01a2340d-0c00-7908-9dfc-c3ac7ab563bb") },
                    { new Guid("01a2340d-0c00-75dd-9919-87377a894a3a"), null, "TIME_ZONE", null, null, null, "en", "Mawson Station", null, null, new Guid("01a2340d-0c00-7a3e-8265-1c8bc66b80a9") },
                    { new Guid("01a2340d-0c00-75dd-b93c-6d2241a32a4c"), null, "TIME_ZONE", null, null, null, "en", "Merida", null, null, new Guid("01a2340d-0c00-70e7-97ff-1af2891f4f6c") },
                    { new Guid("01a2340d-0c00-75f7-bde0-7ee099d56722"), null, "TIME_ZONE", null, null, null, "fr", "Coyhaique", null, null, new Guid("01a2340d-0c00-7703-ac01-023681fb3ab0") },
                    { new Guid("01a2340d-0c00-75f8-ac7a-45807cf1bcf1"), null, "TIME_ZONE", null, null, null, "en", "Central European Time (Berlin)", null, null, new Guid("01a2340d-0c00-7add-8a17-9897835f69db") },
                    { new Guid("01a2340d-0c00-75fb-8528-c07e468d1e09"), null, "NUMBER_FORMAT", null, null, null, "en", "1 234,56 (Canada, French)", new Guid("01a2340d-0c00-710d-8533-d64c5c4f8e83"), null, null },
                    { new Guid("01a2340d-0c00-75fc-bedb-5f6d24b17134"), null, "TIME_ZONE", null, null, null, "en", "Tahiti", null, null, new Guid("01a2340d-0c00-7328-a9be-e542a8b30854") },
                    { new Guid("01a2340d-0c00-7601-91c0-c1de5a1ab1ac"), null, "TIME_ZONE", null, null, null, "en", "Lima", null, null, new Guid("01a2340d-0c00-7196-b7ee-fe7b0f410f8d") },
                    { new Guid("01a2340d-0c00-760a-bab3-f517098ad9f1"), null, "TIME_ZONE", null, null, null, "en", "Fakaofo", null, null, new Guid("01a2340d-0c00-74b4-a065-150181714326") },
                    { new Guid("01a2340d-0c00-7610-bb90-109d98e45d2d"), null, "TIME_ZONE", null, null, null, "fr", "Maceio", null, null, new Guid("01a2340d-0c00-703c-925b-6bdf66238cc8") },
                    { new Guid("01a2340d-0c00-7617-9950-2fdb91a52866"), null, "TIME_ZONE", null, null, null, "en", "El Salvador", null, null, new Guid("01a2340d-0c00-7572-892e-17fe3fe6c1d2") },
                    { new Guid("01a2340d-0c00-7629-bee7-f6700c5d948a"), null, "TIME_ZONE", null, null, null, "fr", "Bermudes", null, null, new Guid("01a2340d-0c00-711a-b1c7-d60198400806") },
                    { new Guid("01a2340d-0c00-762a-b89f-ab22fb8fa6aa"), null, "TIME_ZONE", null, null, null, "en", "Nome", null, null, new Guid("01a2340d-0c00-7ae5-a3ca-24daaec02a4f") },
                    { new Guid("01a2340d-0c00-762c-9c0c-1ba3a16f7382"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Europe centrale (Amsterdam)", null, null, new Guid("01a2340d-0c00-7a0f-a9d2-209a151519c1") },
                    { new Guid("01a2340d-0c00-763b-8a8d-c685c9a5a6bb"), null, "TIME_ZONE", null, null, null, "en", "Khartoum", null, null, new Guid("01a2340d-0c00-7b0d-8301-bf1c8f9d78ed") },
                    { new Guid("01a2340d-0c00-7642-bd23-48688684c6b2"), null, "TIME_ZONE", null, null, null, "fr", "Macau", null, null, new Guid("01a2340d-0c00-7e3c-a188-64258b5bb3ed") },
                    { new Guid("01a2340d-0c00-7650-8465-62634dc51c64"), null, "TIME_ZONE", null, null, null, "en", "Samara", null, null, new Guid("01a2340d-0c00-7f82-9fb4-f5eb64a29066") },
                    { new Guid("01a2340d-0c00-7654-b71d-3eb59d1e12fe"), null, "TIME_ZONE", null, null, null, "fr", "Damas", null, null, new Guid("01a2340d-0c00-72ca-bf6a-2bc33153c583") },
                    { new Guid("01a2340d-0c00-7661-8c66-0ddacc15229b"), null, "TIME_ZONE", null, null, null, "en", "Central Time (Monterrey)", null, null, new Guid("01a2340d-0c00-7d1a-bfce-60b924d06181") },
                    { new Guid("01a2340d-0c00-7668-b57d-4b0fdc7e108d"), null, "TIME_ZONE", null, null, null, "fr", "Colombo", null, null, new Guid("01a2340d-0c00-7f46-a9d4-d1026e1fd1da") },
                    { new Guid("01a2340d-0c00-766a-8bb8-1e646e8b3659"), null, "TIME_ZONE", null, null, null, "fr", "Omsk", null, null, new Guid("01a2340d-0c00-7064-b2d9-9043b043962f") },
                    { new Guid("01a2340d-0c00-766a-b744-937c607a39a0"), null, "TIME_ZONE", null, null, null, "fr", "Adak", null, null, new Guid("01a2340d-0c00-787b-ad5f-5fd4e0b834fd") },
                    { new Guid("01a2340d-0c00-766c-80eb-873ca9474a5b"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Atlantique (Halifax)", null, null, new Guid("01a2340d-0c00-7bca-8c69-305381bcb6f6") },
                    { new Guid("01a2340d-0c00-7671-a275-f91b85822ef5"), null, "TIME_ZONE", null, null, null, "en", "Johannesburg", null, null, new Guid("01a2340d-0c00-7043-bebb-946d3e87aaf9") },
                    { new Guid("01a2340d-0c00-7678-a827-d82579483193"), null, "TIME_ZONE", null, null, null, "en", "Central European Time (Vienna)", null, null, new Guid("01a2340d-0c00-70fa-9864-fe71a2c15479") },
                    { new Guid("01a2340d-0c00-7680-b77f-62117ae6c57c"), null, "TIME_ZONE", null, null, null, "en", "Santo Domingo", null, null, new Guid("01a2340d-0c00-7554-81a1-9fe875977150") },
                    { new Guid("01a2340d-0c00-7681-ae9b-1408bf1bcbbc"), null, "TIME_ZONE", null, null, null, "fr", "Thulé", null, null, new Guid("01a2340d-0c00-78b8-835b-bb23ce358d31") },
                    { new Guid("01a2340d-0c00-768b-9933-0b731f89ac23"), null, "TIME_ZONE", null, null, null, "en", "Belize", null, null, new Guid("01a2340d-0c00-7b9c-8288-a82a42c955fb") },
                    { new Guid("01a2340d-0c00-769a-85d6-fb7ef18349ca"), null, "TIME_ZONE", null, null, null, "fr", "San Juan", null, null, new Guid("01a2340d-0c00-78bb-8ee4-6724b1d01c1a") },
                    { new Guid("01a2340d-0c00-769a-b02c-aa082b11cea4"), null, "TIME_ZONE", null, null, null, "en", "Bishkek", null, null, new Guid("01a2340d-0c00-75b3-8d82-d51298425ffa") },
                    { new Guid("01a2340d-0c00-76a9-8cf2-9ba018c00590"), null, "TIME_ZONE", null, null, null, "fr", "Boise", null, null, new Guid("01a2340d-0c00-742c-987c-6a07d31bc112") },
                    { new Guid("01a2340d-0c00-76af-8a80-72eb01503e0a"), null, "TIME_ZONE", null, null, null, "en", "Detroit", null, null, new Guid("01a2340d-0c00-76ed-88a6-a520e86f6d6d") },
                    { new Guid("01a2340d-0c00-76b5-ada8-4205ff8d5745"), null, "TIME_ZONE", null, null, null, "fr", "La Paz", null, null, new Guid("01a2340d-0c00-73e5-aeb9-d0c7eeb7e312") },
                    { new Guid("01a2340d-0c00-76be-bd08-b34eeb9d5cda"), null, "TIME_ZONE", null, null, null, "en", "South Georgia", null, null, new Guid("01a2340d-0c00-7135-94ba-67184a76a8ca") },
                    { new Guid("01a2340d-0c00-76c0-ad99-fe9a4da1da5f"), null, "TIME_ZONE", null, null, null, "fr", "Salta", null, null, new Guid("01a2340d-0c00-7d14-ba16-24783e1d5c25") },
                    { new Guid("01a2340d-0c00-76c0-adfd-72eebab457bc"), null, "TIME_ZONE", null, null, null, "fr", "Mawson Station", null, null, new Guid("01a2340d-0c00-7a3e-8265-1c8bc66b80a9") },
                    { new Guid("01a2340d-0c00-76c3-833d-9968b94cfb9d"), null, "TIME_ZONE", null, null, null, "en", "Lord Howe Island", null, null, new Guid("01a2340d-0c00-7c61-961f-d66df1e4cf18") },
                    { new Guid("01a2340d-0c00-76c7-b8a3-064abdc50af3"), null, "TIME_ZONE", null, null, null, "en", "Barbados", null, null, new Guid("01a2340d-0c00-707f-82bb-f3f9012aed08") },
                    { new Guid("01a2340d-0c00-76c8-a2d7-5065f1f2956a"), null, "TIME_ZONE", null, null, null, "en", "Maldives", null, null, new Guid("01a2340d-0c00-726f-9ee8-f414a73999ff") },
                    { new Guid("01a2340d-0c00-76c9-8649-4152d79c3946"), null, "TIME_ZONE", null, null, null, "fr", "Manille", null, null, new Guid("01a2340d-0c00-74e2-af22-004a1b8968a9") },
                    { new Guid("01a2340d-0c00-76ce-8baf-00a23cd8e4cc"), null, "TIME_ZONE", null, null, null, "en", "Alaska Time (Anchorage)", null, null, new Guid("01a2340d-0c00-7433-a53d-c439ae72cb7b") },
                    { new Guid("01a2340d-0c00-76d7-ab80-e08fbbde21e4"), null, "TIME_ZONE", null, null, null, "fr", "Creston", null, null, new Guid("01a2340d-0c00-7953-a776-214e199200dd") },
                    { new Guid("01a2340d-0c00-76d8-a8a2-376ee7238892"), null, "TIME_ZONE", null, null, null, "en", "Windhoek", null, null, new Guid("01a2340d-0c00-71d1-8d71-369ad4e0696b") },
                    { new Guid("01a2340d-0c00-76d8-ab70-176ead226add"), null, "TIME_ZONE", null, null, null, "en", "Hermosillo", null, null, new Guid("01a2340d-0c00-721f-a5d4-061fb93f6ac6") },
                    { new Guid("01a2340d-0c00-76e1-99d9-c4227ca28be8"), null, "TIME_ZONE", null, null, null, "fr", "Achgabat", null, null, new Guid("01a2340d-0c00-7171-b928-786519f84f70") },
                    { new Guid("01a2340d-0c00-76e6-9935-287f56e1fadb"), null, "TIME_ZONE", null, null, null, "fr", "Ushuaïa", null, null, new Guid("01a2340d-0c00-7837-9fdc-85173aca0a03") },
                    { new Guid("01a2340d-0c00-76e8-9021-2ed37585654f"), null, "TIME_ZONE", null, null, null, "fr", "Chagos Archipelago", null, null, new Guid("01a2340d-0c00-7ac1-8cf9-9ee51ebba9fc") },
                    { new Guid("01a2340d-0c00-76f0-a9d6-b3467e82310f"), null, "TIME_ZONE", null, null, null, "en", "Vevay", null, null, new Guid("01a2340d-0c00-7a24-a43d-396ebdffd450") },
                    { new Guid("01a2340d-0c00-76f5-a3c1-76e7e05fed6b"), null, "TIME_ZONE", null, null, null, "en", "Hovd", null, null, new Guid("01a2340d-0c00-713f-a9a5-6339ed0c13ba") },
                    { new Guid("01a2340d-0c00-76f6-883c-e604e68394be"), null, "NUMBER_FORMAT", null, null, null, "fr", "1 234,56 (Canada, français)", new Guid("01a2340d-0c00-710d-8533-d64c5c4f8e83"), null, null },
                    { new Guid("01a2340d-0c00-76f9-8baf-7e10b6d14850"), null, "TIME_ZONE", null, null, null, "fr", "Hovd", null, null, new Guid("01a2340d-0c00-713f-a9a5-6339ed0c13ba") },
                    { new Guid("01a2340d-0c00-7712-8d27-c0623b01979c"), null, "TIME_ZONE", null, null, null, "en", "Marengo", null, null, new Guid("01a2340d-0c00-7a64-9137-e298db5a1375") },
                    { new Guid("01a2340d-0c00-7712-a84c-ff23e83cc134"), null, "TIME_ZONE", null, null, null, "en", "Karachi", null, null, new Guid("01a2340d-0c00-7e70-8086-d0fec635527a") },
                    { new Guid("01a2340d-0c00-7717-aa5a-e04e954491c8"), null, "TIME_ZONE", null, null, null, "en", "Nairobi", null, null, new Guid("01a2340d-0c00-7316-8219-74dcf4f562b8") },
                    { new Guid("01a2340d-0c00-771a-a525-c9927c5c3914"), null, "LANGUAGE", null, null, null, "en", "Simplified Chinese", null, new Guid("01a2340d-0c00-7009-a218-9e56a1cdea0b"), null },
                    { new Guid("01a2340d-0c00-771a-a7ab-faf21e48ee15"), null, "TIME_ZONE", null, null, null, "en", "Yekaterinburg", null, null, new Guid("01a2340d-0c00-71b9-b054-1f68665f81be") },
                    { new Guid("01a2340d-0c00-771c-96a9-42c2fe45f514"), null, "TIME_ZONE", null, null, null, "fr", "Heure du Pacifique (Vancouver)", null, null, new Guid("01a2340d-0c00-7889-81cb-5e716e862923") },
                    { new Guid("01a2340d-0c00-7721-9877-5edb045ceffd"), null, "REGION", null, null, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), "en", "Europe", null, null, null },
                    { new Guid("01a2340d-0c00-7725-9879-f45c79a3c79a"), null, "TIME_ZONE", null, null, null, "en", "Novokuznetsk", null, null, new Guid("01a2340d-0c00-72b5-9c64-dcdbf97709ce") },
                    { new Guid("01a2340d-0c00-7726-802e-2bdd658bd412"), null, "TIME_ZONE", null, null, null, "en", "Ojinaga", null, null, new Guid("01a2340d-0c00-70fc-b5e5-8927358e5ee8") },
                    { new Guid("01a2340d-0c00-7728-baff-b97438385555"), null, "TIME_ZONE", null, null, null, "fr", "Swift Current", null, null, new Guid("01a2340d-0c00-7f24-bb9c-5e8c22bc289a") },
                    { new Guid("01a2340d-0c00-773f-990b-b667e19400ba"), null, "TIME_ZONE", null, null, null, "fr", "Dhaka", null, null, new Guid("01a2340d-0c00-7dba-842d-5d3ff262a7af") },
                    { new Guid("01a2340d-0c00-7740-abdc-aac3ddf8abb4"), null, "TIME_ZONE", null, null, null, "en", "Troll Station", null, null, new Guid("01a2340d-0c00-7dab-b517-eb341e7564a2") },
                    { new Guid("01a2340d-0c00-7747-8a6b-1681c269f684"), null, "LANGUAGE", null, null, null, "en", "Russian", null, new Guid("01a2340d-0c00-78ab-a2b9-47721e7329e3"), null },
                    { new Guid("01a2340d-0c00-7749-a821-53d9f43baa56"), null, "TIME_ZONE", null, null, null, "en", "Jakarta", null, null, new Guid("01a2340d-0c00-7b81-bdac-9fbb33c389ae") },
                    { new Guid("01a2340d-0c00-774a-aeca-540d7b4d40bb"), null, "TIME_ZONE", null, null, null, "fr", "Singapour", null, null, new Guid("01a2340d-0c00-7900-823b-59277f70162a") },
                    { new Guid("01a2340d-0c00-774b-b22f-4e60b3175b4e"), null, "TIME_ZONE", null, null, null, "fr", "Gaza", null, null, new Guid("01a2340d-0c00-7c33-b6d3-1ce0f626d0f7") },
                    { new Guid("01a2340d-0c00-774c-af74-7b984ac3f18b"), null, "TIME_ZONE", null, null, null, "en", "El Aaiun", null, null, new Guid("01a2340d-0c00-774c-98ec-a1b0804adf49") },
                    { new Guid("01a2340d-0c00-774f-9389-c3293ce11f1f"), null, "TIME_ZONE", null, null, null, "en", "Algiers", null, null, new Guid("01a2340d-0c00-74fc-bbc1-3a159310fe5b") },
                    { new Guid("01a2340d-0c00-7754-bdae-a9a8b50a6307"), null, "TIME_ZONE", null, null, null, "en", "Creston", null, null, new Guid("01a2340d-0c00-7953-a776-214e199200dd") },
                    { new Guid("01a2340d-0c00-7757-a940-921d43894c80"), null, "TIME_ZONE", null, null, null, "fr", "Belem", null, null, new Guid("01a2340d-0c00-75e9-a493-93decc72fbab") },
                    { new Guid("01a2340d-0c00-7759-adf7-9a13fe2ac8a7"), null, "LANGUAGE", null, null, null, "fr", "Russe", null, new Guid("01a2340d-0c00-78ab-a2b9-47721e7329e3"), null },
                    { new Guid("01a2340d-0c00-775e-8940-83904ead7cb9"), null, "TIME_ZONE", null, null, null, "en", "Mountain Time (Chihuahua)", null, null, new Guid("01a2340d-0c00-7b0f-8243-74cb339a05c1") },
                    { new Guid("01a2340d-0c00-7762-9adb-3700d874c2e6"), null, "NUMBER_FORMAT", null, null, null, "en", "1 234,56 (France)", new Guid("01a2340d-0c00-73a8-a174-c92dd362bf06"), null, null },
                    { new Guid("01a2340d-0c00-776b-bc12-ab397c2ab527"), null, "TIME_ZONE", null, null, null, "fr", "Perth", null, null, new Guid("01a2340d-0c00-75fb-aee0-f7c4afe6160d") },
                    { new Guid("01a2340d-0c00-776d-b5ee-be256d7b7cf3"), null, "TIME_ZONE", null, null, null, "fr", "Buenos Aires", null, null, new Guid("01a2340d-0c00-7a09-a1df-59a773b83b5c") },
                    { new Guid("01a2340d-0c00-7776-959e-2262c95cd487"), null, "TIME_ZONE", null, null, null, "fr", "Jamaïque", null, null, new Guid("01a2340d-0c00-7db7-a1d6-b09f0cf795cd") },
                    { new Guid("01a2340d-0c00-777b-997e-911e7fde8207"), null, "TIME_ZONE", null, null, null, "fr", "Guatemala", null, null, new Guid("01a2340d-0c00-758e-af25-6b19c6f32886") },
                    { new Guid("01a2340d-0c00-777b-b3cf-54491815f7b4"), null, "TIME_ZONE", null, null, null, "fr", "Goose Bay", null, null, new Guid("01a2340d-0c00-78c5-999b-2892b820ae87") },
                    { new Guid("01a2340d-0c00-777f-877c-ced3c4b05d8d"), null, "TIME_ZONE", null, null, null, "en", "Center", null, null, new Guid("01a2340d-0c00-7c0c-bbb0-53b5eb968f01") },
                    { new Guid("01a2340d-0c00-778c-b720-b524a15ac05a"), null, "TIME_ZONE", null, null, null, "en", "Kanton", null, null, new Guid("01a2340d-0c00-787b-99bf-2aeb7944bfd8") },
                    { new Guid("01a2340d-0c00-7794-94f1-c88944c70545"), null, "TIME_ZONE", null, null, null, "fr", "Sao Tome", null, null, new Guid("01a2340d-0c00-79ac-9091-6ecc04f91350") },
                    { new Guid("01a2340d-0c00-77a2-a138-1fb641ec9e7e"), null, "TIME_ZONE", null, null, null, "en", "Bogota", null, null, new Guid("01a2340d-0c00-7e9b-8229-13a5a352ff7c") },
                    { new Guid("01a2340d-0c00-77a4-aa49-dcd5522aa7df"), null, "TIME_ZONE", null, null, null, "fr", "Urumqi", null, null, new Guid("01a2340d-0c00-7e14-96fe-ab3bcbf48245") },
                    { new Guid("01a2340d-0c00-77ab-bdb2-cbe3b1c5131d"), null, "TIME_ZONE", null, null, null, "en", "Porto Velho", null, null, new Guid("01a2340d-0c00-7fd4-a0d3-49a988c2c90e") },
                    { new Guid("01a2340d-0c00-77ac-a52a-db660cd9d4c4"), null, "TIME_ZONE", null, null, null, "en", "Juba", null, null, new Guid("01a2340d-0c00-7118-b20f-6531319ea862") },
                    { new Guid("01a2340d-0c00-77bc-84bd-84f55b862fff"), null, "TIME_ZONE", null, null, null, "fr", "Bagdad", null, null, new Guid("01a2340d-0c00-7b84-9bab-d9f424d9a939") },
                    { new Guid("01a2340d-0c00-77c1-b25b-425b518a9b02"), null, "TIME_ZONE", null, null, null, "fr", "Indianapolis", null, null, new Guid("01a2340d-0c00-7f1b-98bc-33f71a9bfc76") },
                    { new Guid("01a2340d-0c00-77c8-89c5-6e73b5b6efba"), null, "TIME_ZONE", null, null, null, "en", "Maputo", null, null, new Guid("01a2340d-0c00-7d84-86d5-d3343b54135d") },
                    { new Guid("01a2340d-0c00-77d0-a0f0-a0b9826b0b5b"), null, "TIME_ZONE", null, null, null, "fr", "Heure du Centre (Monterrey)", null, null, new Guid("01a2340d-0c00-7d1a-bfce-60b924d06181") },
                    { new Guid("01a2340d-0c00-77d3-8043-56cb513b293c"), null, "TIME_ZONE", null, null, null, "fr", "Gibraltar", null, null, new Guid("01a2340d-0c00-70af-b121-97de09b86604") },
                    { new Guid("01a2340d-0c00-77e9-9b74-11e8d220cdd8"), null, "TIME_ZONE", null, null, null, "en", "Bangkok", null, null, new Guid("01a2340d-0c00-786e-a5c9-e1c9af0eec5f") },
                    { new Guid("01a2340d-0c00-77f1-a9bb-671e2b006a8b"), null, "TIME_ZONE", null, null, null, "fr", "Porto Rico", null, null, new Guid("01a2340d-0c00-70eb-959b-5590da107510") },
                    { new Guid("01a2340d-0c00-77f2-9ace-7c61f8f5b566"), null, "TIME_ZONE", null, null, null, "en", "Macau", null, null, new Guid("01a2340d-0c00-7e3c-a188-64258b5bb3ed") },
                    { new Guid("01a2340d-0c00-77ff-8e53-d5c75eb1e681"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Europe centrale (Stockholm)", null, null, new Guid("01a2340d-0c00-7718-8aec-f258ad008ba3") },
                    { new Guid("01a2340d-0c00-7801-8ad4-d0f61ca58de9"), null, "DATE_FORMAT", null, new Guid("01a2340d-0c00-71c8-a519-e1fbe9a0f397"), null, "fr", "11/03/2026, format 12 heures", null, null, null },
                    { new Guid("01a2340d-0c00-7809-a213-706046eb72b6"), null, "TIME_ZONE", null, null, null, "en", "Efate", null, null, new Guid("01a2340d-0c00-73ea-921a-fcc5cbd3cb43") },
                    { new Guid("01a2340d-0c00-7812-ac7a-e9f74abfd176"), null, "TIME_ZONE", null, null, null, "fr", "Cayenne", null, null, new Guid("01a2340d-0c00-74b5-8549-c13201f80cc9") },
                    { new Guid("01a2340d-0c00-7814-be49-1fe4ef29a578"), null, "NUMBER_FORMAT", null, null, null, "fr", "1,234.56 (Canada, anglais)", new Guid("01a2340d-0c00-7979-ae4c-70ed9ca367b8"), null, null },
                    { new Guid("01a2340d-0c00-7818-8b8e-54ef84177f3b"), null, "TIME_ZONE", null, null, null, "fr", "Belgrade", null, null, new Guid("01a2340d-0c00-7bce-b806-93fc56d86d46") },
                    { new Guid("01a2340d-0c00-7819-9e2c-2b3da5d6375b"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Europe centrale (Zurich)", null, null, new Guid("01a2340d-0c00-7046-a8c7-5610e40c62cf") },
                    { new Guid("01a2340d-0c00-781d-83e5-31565910ed81"), null, "TIME_ZONE", null, null, null, "en", "Yakutsk", null, null, new Guid("01a2340d-0c00-76c9-aeb4-4f6b0f2bb5ce") },
                    { new Guid("01a2340d-0c00-781f-aaa2-b3dade649634"), null, "TIME_ZONE", null, null, null, "fr", "Ndjamena", null, null, new Guid("01a2340d-0c00-7b19-b863-f9aaa3f2c1c6") },
                    { new Guid("01a2340d-0c00-7825-8ef8-3972af16a413"), null, "TIME_ZONE", null, null, null, "fr", "Pyongyang", null, null, new Guid("01a2340d-0c00-7016-a7d7-cd037473926f") },
                    { new Guid("01a2340d-0c00-7825-a3ff-ecd3604d0be4"), null, "TIME_ZONE", null, null, null, "fr", "Maputo", null, null, new Guid("01a2340d-0c00-7d84-86d5-d3343b54135d") },
                    { new Guid("01a2340d-0c00-7827-9569-8e1777f81987"), null, "TIME_ZONE", null, null, null, "en", "Brisbane", null, null, new Guid("01a2340d-0c00-7064-a428-e5196bdccb92") },
                    { new Guid("01a2340d-0c00-782a-a0f4-e13be7417284"), null, "TIME_ZONE", null, null, null, "en", "Barnaul", null, null, new Guid("01a2340d-0c00-772e-b456-9ae5987c5332") },
                    { new Guid("01a2340d-0c00-782b-90ff-3bf504db5182"), null, "TIME_ZONE", null, null, null, "en", "Hong Kong", null, null, new Guid("01a2340d-0c00-72ca-964d-fbc742ff0d5f") },
                    { new Guid("01a2340d-0c00-782d-b165-07677a31467a"), null, "TIME_ZONE", null, null, null, "en", "Adelaide", null, null, new Guid("01a2340d-0c00-7f1c-b72e-9c7eb0f69641") },
                    { new Guid("01a2340d-0c00-7835-84df-55e1186d8ca9"), null, "TIME_ZONE", null, null, null, "en", "Anadyr", null, null, new Guid("01a2340d-0c00-7161-922c-9b487bc3b009") },
                    { new Guid("01a2340d-0c00-7851-a07a-c67423a1f3a6"), null, "TIME_ZONE", null, null, null, "en", "Davis", null, null, new Guid("01a2340d-0c00-7807-99bb-282763ce447b") },
                    { new Guid("01a2340d-0c00-7855-8098-625226083f84"), null, "TIME_ZONE", null, null, null, "en", "Pacific Time (Vancouver)", null, null, new Guid("01a2340d-0c00-7889-81cb-5e716e862923") },
                    { new Guid("01a2340d-0c00-7855-bfcd-f2d43ed03441"), null, "TIME_ZONE", null, null, null, "fr", "Scoresbysund", null, null, new Guid("01a2340d-0c00-79c8-b0dc-5c71699816d4") },
                    { new Guid("01a2340d-0c00-7859-af5d-66af891071b7"), null, "TIME_ZONE", null, null, null, "fr", "Stanley", null, null, new Guid("01a2340d-0c00-7abd-8446-ecbb5d55fec4") },
                    { new Guid("01a2340d-0c00-7869-b2ae-56920f9943f0"), null, "TIME_ZONE", null, null, null, "fr", "Alma Ata", null, null, new Guid("01a2340d-0c00-75e1-ae42-7670f471ee8f") },
                    { new Guid("01a2340d-0c00-7874-9c21-b45177e82738"), null, "TIME_ZONE", null, null, null, "en", "Ceuta", null, null, new Guid("01a2340d-0c00-7b6a-a7b3-765a495f52a8") },
                    { new Guid("01a2340d-0c00-7881-814b-1a8bd2f87b3f"), null, "TIME_ZONE", null, null, null, "fr", "Rarotonga", null, null, new Guid("01a2340d-0c00-7192-a654-3fe65aff283a") },
                    { new Guid("01a2340d-0c00-7883-a9c5-c4bbf5ce3079"), null, "TIME_ZONE", null, null, null, "en", "Chagos Archipelago", null, null, new Guid("01a2340d-0c00-7ac1-8cf9-9ee51ebba9fc") },
                    { new Guid("01a2340d-0c00-788a-8bfb-1635c4cbead7"), null, "TIME_ZONE", null, null, null, "fr", "Bahia", null, null, new Guid("01a2340d-0c00-7469-b937-f172429311b0") },
                    { new Guid("01a2340d-0c00-788a-8f4e-13ab28b722ee"), null, "TIME_ZONE", null, null, null, "en", "Athens", null, null, new Guid("01a2340d-0c00-756d-b7d8-c9753fc8a42e") },
                    { new Guid("01a2340d-0c00-788c-afd9-bc4327fa1e54"), null, "TIME_ZONE", null, null, null, "fr", "Paramaribo", null, null, new Guid("01a2340d-0c00-7dc9-9449-1f7089e745cc") },
                    { new Guid("01a2340d-0c00-7894-a1b1-5b518e9de9f3"), null, "TIME_ZONE", null, null, null, "en", "Irkutsk", null, null, new Guid("01a2340d-0c00-71b0-9a34-7f5d45c1a53c") },
                    { new Guid("01a2340d-0c00-7898-a32b-508b6bd74b20"), null, "TIME_ZONE", null, null, null, "en", "Ndjamena", null, null, new Guid("01a2340d-0c00-7b19-b863-f9aaa3f2c1c6") },
                    { new Guid("01a2340d-0c00-78ae-bf05-c1b4db1ef80a"), null, "TIME_ZONE", null, null, null, "fr", "Heure du Centre (Chicago)", null, null, new Guid("01a2340d-0c00-7098-9985-509c678d1c91") },
                    { new Guid("01a2340d-0c00-78b0-8b3f-68238f7ac60e"), null, "TIME_ZONE", null, null, null, "fr", "Hébron", null, null, new Guid("01a2340d-0c00-7d0c-a11e-605c6b4bb9b6") },
                    { new Guid("01a2340d-0c00-78b0-b6a8-c57787adc09b"), null, "TIME_ZONE", null, null, null, "fr", "Santiago", null, null, new Guid("01a2340d-0c00-7f42-b6a2-07a0ea2a9f69") },
                    { new Guid("01a2340d-0c00-78b4-bc28-710be91c2a23"), null, "TIME_ZONE", null, null, null, "fr", "Bangkok", null, null, new Guid("01a2340d-0c00-786e-a5c9-e1c9af0eec5f") },
                    { new Guid("01a2340d-0c00-78be-a3ca-5308fe0443b4"), null, "TIME_ZONE", null, null, null, "en", "Gambier", null, null, new Guid("01a2340d-0c00-76e9-b7e0-4b322b67b46d") },
                    { new Guid("01a2340d-0c00-78c3-a4db-19d730e642cc"), null, "TIME_ZONE", null, null, null, "en", "Stanley", null, null, new Guid("01a2340d-0c00-7abd-8446-ecbb5d55fec4") },
                    { new Guid("01a2340d-0c00-78c3-b638-700cd20c7d3d"), null, "TIME_ZONE", null, null, null, "fr", "Guadalcanal", null, null, new Guid("01a2340d-0c00-7960-a8e2-398bb7ffc44b") },
                    { new Guid("01a2340d-0c00-78db-b9a3-b260f9ec7a0d"), null, "TIME_ZONE", null, null, null, "fr", "Tomsk", null, null, new Guid("01a2340d-0c00-7785-94f2-679dd6ceffa0") },
                    { new Guid("01a2340d-0c00-78e2-80b0-613342f96427"), null, "TIME_ZONE", null, null, null, "fr", "Jayapura", null, null, new Guid("01a2340d-0c00-75f8-bc35-a61a7409e9b9") },
                    { new Guid("01a2340d-0c00-78ef-b5d6-42fdf88933d9"), null, "TIME_ZONE", null, null, null, "fr", "Riga", null, null, new Guid("01a2340d-0c00-7653-a233-fffaef22ac0d") },
                    { new Guid("01a2340d-0c00-78f2-a777-94b20a090813"), null, "TIME_ZONE", null, null, null, "en", "Jamaica", null, null, new Guid("01a2340d-0c00-7db7-a1d6-b09f0cf795cd") },
                    { new Guid("01a2340d-0c00-7902-bc3c-72f31e983856"), null, "TIME_ZONE", null, null, null, "en", "Mountain Time (Denver)", null, null, new Guid("01a2340d-0c00-7e59-9e3a-f35298014541") },
                    { new Guid("01a2340d-0c00-7903-b48c-962066cdb279"), null, "TIME_ZONE", null, null, null, "fr", "Louisville", null, null, new Guid("01a2340d-0c00-7e5a-93c8-c05bf84d5809") },
                    { new Guid("01a2340d-0c00-7905-83f6-e0378c2d5b0b"), null, "TIME_ZONE", null, null, null, "fr", "Dawson Creek", null, null, new Guid("01a2340d-0c00-7bb7-9741-bed4a0ffe8f8") },
                    { new Guid("01a2340d-0c00-7906-8b56-f73455e66c9d"), null, "TIME_ZONE", null, null, null, "fr", "Séoul", null, null, new Guid("01a2340d-0c00-7b20-8524-0cb8c7b07b3a") },
                    { new Guid("01a2340d-0c00-7907-b0e9-b47d1df7a509"), null, "TIME_ZONE", null, null, null, "en", "Dili", null, null, new Guid("01a2340d-0c00-7a93-a1cf-5c5d11738389") },
                    { new Guid("01a2340d-0c00-790b-8efc-ea585a7e712d"), null, "TIME_ZONE", null, null, null, "fr", "Auckland", null, null, new Guid("01a2340d-0c00-74c1-9202-0212a8bd29a0") },
                    { new Guid("01a2340d-0c00-7913-8e36-1718c51448bc"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Europe centrale (Rome)", null, null, new Guid("01a2340d-0c00-75a6-b3e5-729cf6a39452") },
                    { new Guid("01a2340d-0c00-7915-85bc-78339e061ac5"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Est (Toronto)", null, null, new Guid("01a2340d-0c00-75b2-a53a-cd32653db07d") },
                    { new Guid("01a2340d-0c00-7915-a2cd-6debf84beabc"), null, "TIME_ZONE", null, null, null, "fr", "Taipei", null, null, new Guid("01a2340d-0c00-77e5-9f31-56916814fdbf") },
                    { new Guid("01a2340d-0c00-791e-92e6-251231c1d01a"), null, "TIME_ZONE", null, null, null, "en", "Blanc-Sablon", null, null, new Guid("01a2340d-0c00-72b5-b1c7-24ef968f6d3b") },
                    { new Guid("01a2340d-0c00-7923-a137-79f7e07793d1"), null, "TIME_ZONE", null, null, null, "fr", "Novokuznetsk", null, null, new Guid("01a2340d-0c00-72b5-9c64-dcdbf97709ce") },
                    { new Guid("01a2340d-0c00-7929-8869-9e604e4fe5e2"), null, "TIME_ZONE", null, null, null, "en", "Catamarca", null, null, new Guid("01a2340d-0c00-74cd-9f2d-22acd1905528") },
                    { new Guid("01a2340d-0c00-792f-85f2-18f9f0d5b47d"), null, "TIME_ZONE", null, null, null, "en", "Dhaka", null, null, new Guid("01a2340d-0c00-7dba-842d-5d3ff262a7af") },
                    { new Guid("01a2340d-0c00-793c-9b69-510abfc0728a"), null, "TIME_ZONE", null, null, null, "fr", "Norfolk Island", null, null, new Guid("01a2340d-0c00-742c-a1bb-c9bffde3f6b3") },
                    { new Guid("01a2340d-0c00-793d-b8bb-58f8dae0cd16"), null, "TIME_ZONE", null, null, null, "en", "Bucharest", null, null, new Guid("01a2340d-0c00-7597-9861-8aaf7dd14a1a") },
                    { new Guid("01a2340d-0c00-794d-84cc-951215291929"), null, "TIME_ZONE", null, null, null, "en", "Damascus", null, null, new Guid("01a2340d-0c00-72ca-bf6a-2bc33153c583") },
                    { new Guid("01a2340d-0c00-7954-938f-1eaa87934a6e"), null, "TIME_ZONE", null, null, null, "fr", "Palaos", null, null, new Guid("01a2340d-0c00-72e3-9e40-d73d30a5984c") },
                    { new Guid("01a2340d-0c00-7954-b61f-620237d9abc7"), null, "TIME_ZONE", null, null, null, "fr", "Araguaina", null, null, new Guid("01a2340d-0c00-7fd0-9fbf-27b0d75caaa1") },
                    { new Guid("01a2340d-0c00-795a-91a5-f4be6696e54c"), null, "TIME_ZONE", null, null, null, "fr", "Tunis", null, null, new Guid("01a2340d-0c00-75e2-a5a4-7557bba1fe0f") },
                    { new Guid("01a2340d-0c00-795e-8ad6-f9245d8b728e"), null, "TIME_ZONE", null, null, null, "en", "Santarem", null, null, new Guid("01a2340d-0c00-72cb-a797-25a8f5b7c3f3") },
                    { new Guid("01a2340d-0c00-7967-a6a9-a9de2c3bf055"), null, "TIME_ZONE", null, null, null, "en", "Pyongyang", null, null, new Guid("01a2340d-0c00-7016-a7d7-cd037473926f") },
                    { new Guid("01a2340d-0c00-796a-9a0a-cfb52cf771a1"), null, "TIME_ZONE", null, null, null, "en", "Hawaii Time (Honolulu)", null, null, new Guid("01a2340d-0c00-75fc-80e4-34cac504b462") },
                    { new Guid("01a2340d-0c00-796b-9bcd-2f05213a07c8"), null, "TIME_ZONE", null, null, null, "fr", "Niue", null, null, new Guid("01a2340d-0c00-741c-845b-3bca72336557") },
                    { new Guid("01a2340d-0c00-796e-a5ae-407800d0b5e2"), null, "TIME_ZONE", null, null, null, "fr", "Eirunepe", null, null, new Guid("01a2340d-0c00-7205-b0e9-68ef27becd1c") },
                    { new Guid("01a2340d-0c00-796f-95e9-2887e75dcff9"), null, "TIME_ZONE", null, null, null, "fr", "Cuiaba", null, null, new Guid("01a2340d-0c00-7421-885f-70cc794a3cdb") },
                    { new Guid("01a2340d-0c00-797c-aa02-3824f60c6a53"), null, "TIME_ZONE", null, null, null, "en", "Vincennes", null, null, new Guid("01a2340d-0c00-72ef-b780-65e2de51e68b") },
                    { new Guid("01a2340d-0c00-7982-9f9f-a055ee7a6aa4"), null, "TIME_ZONE", null, null, null, "en", "Atikokan", null, null, new Guid("01a2340d-0c00-7a4c-aed2-6f65523e4004") },
                    { new Guid("01a2340d-0c00-7987-9cc4-a8cdffcbc4c9"), null, "TIME_ZONE", null, null, null, "fr", "Pontianak", null, null, new Guid("01a2340d-0c00-759a-b6d4-369e5c1b2dc0") },
                    { new Guid("01a2340d-0c00-798c-964d-c6ec2a74e8d1"), null, "TIME_ZONE", null, null, null, "fr", "Glace Bay", null, null, new Guid("01a2340d-0c00-7515-b57a-5c9949574562") },
                    { new Guid("01a2340d-0c00-798d-b015-1ec64c7656b0"), null, "TIME_ZONE", null, null, null, "en", "Punta Arenas", null, null, new Guid("01a2340d-0c00-7630-8c2b-eae263c350a2") },
                    { new Guid("01a2340d-0c00-798e-afe7-96bf7223a874"), null, "TIME_ZONE", null, null, null, "en", "Beirut", null, null, new Guid("01a2340d-0c00-7866-a27a-f58c949e572d") },
                    { new Guid("01a2340d-0c00-7995-9b4d-62d533798078"), null, "TIME_ZONE", null, null, null, "fr", "Abidjan", null, null, new Guid("01a2340d-0c00-7122-a200-818027fd7202") },
                    { new Guid("01a2340d-0c00-7996-9956-22084b450160"), null, "TIME_ZONE", null, null, null, "en", "Kwajalein Atoll", null, null, new Guid("01a2340d-0c00-74d0-9eb9-a6e0d0c4b306") },
                    { new Guid("01a2340d-0c00-7998-8aab-5752c75e347d"), null, "NUMBER_FORMAT", null, null, null, "fr", "1 234,56 (France)", new Guid("01a2340d-0c00-73a8-a174-c92dd362bf06"), null, null },
                    { new Guid("01a2340d-0c00-79a7-9c47-f1ebdf4d4f26"), null, "TIME_ZONE", null, null, null, "fr", "Heure normale du Centre (Regina)", null, null, new Guid("01a2340d-0c00-7f89-94c7-7d04867ef96f") },
                    { new Guid("01a2340d-0c00-79a8-9c77-d65b1bd271d2"), null, "TIME_ZONE", null, null, null, "fr", "Nicosie", null, null, new Guid("01a2340d-0c00-75b4-9066-af5a6d806d7b") },
                    { new Guid("01a2340d-0c00-79b5-9e61-b6654edaf01f"), null, "TIME_ZONE", null, null, null, "fr", "Panama", null, null, new Guid("01a2340d-0c00-77d2-af2a-d55fa3dc7d7d") },
                    { new Guid("01a2340d-0c00-79b6-b83d-7b02f7a41bf7"), null, "TIME_ZONE", null, null, null, "en", "Newfoundland Time (St. John's)", null, null, new Guid("01a2340d-0c00-7646-a1c5-36e25520d5b8") },
                    { new Guid("01a2340d-0c00-79b8-8694-303c08b87636"), null, "TIME_ZONE", null, null, null, "fr", "Atyraou", null, null, new Guid("01a2340d-0c00-72df-b93f-7f380939ef15") },
                    { new Guid("01a2340d-0c00-79b8-8ecc-7f483d202c0e"), null, "TIME_ZONE", null, null, null, "fr", "Winamac [Indiana]", null, null, new Guid("01a2340d-0c00-7d0d-b996-9aa9a7766b8d") },
                    { new Guid("01a2340d-0c00-79b8-9078-0fd23f1ac605"), null, "TIME_ZONE", null, null, null, "en", "Tokyo", null, null, new Guid("01a2340d-0c00-767d-9a2f-80f2664f0fbc") },
                    { new Guid("01a2340d-0c00-79c3-9686-9df5f6ece276"), null, "TIME_ZONE", null, null, null, "en", "Jayapura", null, null, new Guid("01a2340d-0c00-75f8-bc35-a61a7409e9b9") },
                    { new Guid("01a2340d-0c00-79c6-bb46-9b2cabcff947"), null, "TIME_ZONE", null, null, null, "en", "Pontianak", null, null, new Guid("01a2340d-0c00-759a-b6d4-369e5c1b2dc0") },
                    { new Guid("01a2340d-0c00-79c9-9dff-4a4533514522"), null, "TIME_ZONE", null, null, null, "en", "Sao Tome", null, null, new Guid("01a2340d-0c00-79ac-9091-6ecc04f91350") },
                    { new Guid("01a2340d-0c00-79c9-b22b-81ec5786f900"), null, "TIME_ZONE", null, null, null, "en", "Cambridge Bay", null, null, new Guid("01a2340d-0c00-7763-872c-49683854e164") },
                    { new Guid("01a2340d-0c00-79cf-8b74-802b45f39bcd"), null, "TIME_ZONE", null, null, null, "en", "Lagos", null, null, new Guid("01a2340d-0c00-7be5-b0e5-f677d9562d74") },
                    { new Guid("01a2340d-0c00-79d0-b830-455a1950b1e2"), null, "TIME_ZONE", null, null, null, "fr", "Kamtchatka", null, null, new Guid("01a2340d-0c00-7ea7-b559-c43d5fa60c26") },
                    { new Guid("01a2340d-0c00-79d1-bb91-8282922f7613"), null, "TIME_ZONE", null, null, null, "en", "Astrakhan", null, null, new Guid("01a2340d-0c00-740f-b6ec-a8549c1f017b") },
                    { new Guid("01a2340d-0c00-79e2-873b-70c87ac32fcb"), null, "TIME_ZONE", null, null, null, "en", "Martinique", null, null, new Guid("01a2340d-0c00-741d-9138-03c5f17cc476") },
                    { new Guid("01a2340d-0c00-79f3-8277-563d349aa10d"), null, "TIME_ZONE", null, null, null, "en", "Central European Time (Paris)", null, null, new Guid("01a2340d-0c00-7780-8721-5f06f58e57a0") },
                    { new Guid("01a2340d-0c00-79f6-8e95-b74e50644cab"), null, "TIME_ZONE", null, null, null, "en", "Adak", null, null, new Guid("01a2340d-0c00-787b-ad5f-5fd4e0b834fd") },
                    { new Guid("01a2340d-0c00-79f6-b0f0-55e7cbd6571b"), null, "TIME_ZONE", null, null, null, "en", "Inuvik", null, null, new Guid("01a2340d-0c00-7879-89f2-a4c9667619c9") },
                    { new Guid("01a2340d-0c00-79f8-a236-bc6422517aa7"), null, "TIME_ZONE", null, null, null, "en", "Araguaina", null, null, new Guid("01a2340d-0c00-7fd0-9fbf-27b0d75caaa1") },
                    { new Guid("01a2340d-0c00-79fc-8cd8-8a94d2cf0bba"), null, "NUMBER_FORMAT", null, null, null, "en", "1,234.56 (United States)", new Guid("01a2340d-0c00-7565-8a50-247337557082"), null, null },
                    { new Guid("01a2340d-0c00-7a02-aad0-0e2ebe029d10"), null, "TIME_ZONE", null, null, null, "en", "Rio Gallegos", null, null, new Guid("01a2340d-0c00-7c30-beb8-3c544c7347be") },
                    { new Guid("01a2340d-0c00-7a05-8d0f-59f53b3c7b6a"), null, "TIME_ZONE", null, null, null, "fr", "Jérusalem", null, null, new Guid("01a2340d-0c00-7a8b-9b29-9406b2ba1b3c") },
                    { new Guid("01a2340d-0c00-7a08-958a-771dfa898c92"), null, "TIME_ZONE", null, null, null, "fr", "Belize", null, null, new Guid("01a2340d-0c00-7b9c-8288-a82a42c955fb") },
                    { new Guid("01a2340d-0c00-7a15-baeb-95519629b55e"), null, "TIME_ZONE", null, null, null, "en", "Kamchatka", null, null, new Guid("01a2340d-0c00-7ea7-b559-c43d5fa60c26") },
                    { new Guid("01a2340d-0c00-7a18-8234-bcba04feefa2"), null, "TIME_ZONE", null, null, null, "fr", "Palmer Land", null, null, new Guid("01a2340d-0c00-7900-be2c-ae131d781a85") },
                    { new Guid("01a2340d-0c00-7a1a-9938-dcca0e2c2504"), null, "TIME_ZONE", null, null, null, "en", "Taipei", null, null, new Guid("01a2340d-0c00-77e5-9f31-56916814fdbf") },
                    { new Guid("01a2340d-0c00-7a1a-b9f3-f79d3fd95f55"), null, "TIME_ZONE", null, null, null, "en", "Kaliningrad", null, null, new Guid("01a2340d-0c00-7a3a-a2c1-357ece2626d1") },
                    { new Guid("01a2340d-0c00-7a1c-a0da-90d891ddcf58"), null, "TIME_ZONE", null, null, null, "fr", "Hong Kong", null, null, new Guid("01a2340d-0c00-72ca-964d-fbc742ff0d5f") },
                    { new Guid("01a2340d-0c00-7a1d-b785-8cde41cf6052"), null, "TIME_ZONE", null, null, null, "en", "Guam", null, null, new Guid("01a2340d-0c00-7f26-867f-49532c8b61eb") },
                    { new Guid("01a2340d-0c00-7a1f-9b71-fd59e19677fd"), null, "TIME_ZONE", null, null, null, "fr", "Sakhaline", null, null, new Guid("01a2340d-0c00-7dca-8ebc-a6b35c9b0834") },
                    { new Guid("01a2340d-0c00-7a2c-a70c-6ca4a2b963bd"), null, "TIME_ZONE", null, null, null, "fr", "Le Caire", null, null, new Guid("01a2340d-0c00-7287-9fbb-598a19f9ea91") },
                    { new Guid("01a2340d-0c00-7a2e-86ac-9c162280e97f"), null, "TIME_ZONE", null, null, null, "en", "Lindeman", null, null, new Guid("01a2340d-0c00-7676-9adc-b6a489677116") },
                    { new Guid("01a2340d-0c00-7a2e-8c38-76daab43987c"), null, "TIME_ZONE", null, null, null, "en", "Havana", null, null, new Guid("01a2340d-0c00-7139-a4dd-29d535396db3") },
                    { new Guid("01a2340d-0c00-7a31-aaee-e6efc5996a16"), null, "TIME_ZONE", null, null, null, "en", "Tongatapu", null, null, new Guid("01a2340d-0c00-79a8-ac1f-ccae33fb41e9") },
                    { new Guid("01a2340d-0c00-7a32-aff5-21e5c8c857f0"), null, "TIME_ZONE", null, null, null, "en", "Western European Time (Lisbon)", null, null, new Guid("01a2340d-0c00-7528-b7bf-14d0502fdb21") },
                    { new Guid("01a2340d-0c00-7a40-9492-a2d38356b798"), null, "TIME_ZONE", null, null, null, "fr", "Bichkek", null, null, new Guid("01a2340d-0c00-75b3-8d82-d51298425ffa") },
                    { new Guid("01a2340d-0c00-7a42-8cfa-3bd5e12ea5dd"), null, "TIME_ZONE", null, null, null, "fr", "Géorgie du Sud", null, null, new Guid("01a2340d-0c00-7135-94ba-67184a76a8ca") },
                    { new Guid("01a2340d-0c00-7a44-a7d9-723ce4e4d926"), null, "TIME_ZONE", null, null, null, "fr", "Ho Chi Minh", null, null, new Guid("01a2340d-0c00-7a70-9e51-ed4b93d6295b") },
                    { new Guid("01a2340d-0c00-7a54-9df0-5d8b2b520cf8"), null, "TIME_ZONE", null, null, null, "en", "Eirunepe", null, null, new Guid("01a2340d-0c00-7205-b0e9-68ef27becd1c") },
                    { new Guid("01a2340d-0c00-7a58-9fd3-bcbb0ad4a33f"), null, "DATE_FORMAT", null, new Guid("01a2340d-0c00-7fad-99ab-87e5c2957171"), null, "fr", "3 nov. 2026, format 12 heures", null, null, null },
                    { new Guid("01a2340d-0c00-7a62-97bd-1e8a73f22def"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Est (Iqaluit)", null, null, new Guid("01a2340d-0c00-75d1-9b5d-3cc5b1eba92c") },
                    { new Guid("01a2340d-0c00-7a64-bc31-a52c76e3f243"), null, "TIME_ZONE", null, null, null, "fr", "Manaos", null, null, new Guid("01a2340d-0c00-714d-880f-9cd4e7c4b6fa") },
                    { new Guid("01a2340d-0c00-7a69-ac94-12eb20b2d986"), null, "TIME_ZONE", null, null, null, "fr", "Rio Branco", null, null, new Guid("01a2340d-0c00-7867-b1e9-20a81592fd3c") },
                    { new Guid("01a2340d-0c00-7a6b-9945-aa8781465be5"), null, "TIME_ZONE", null, null, null, "en", "Matamoros", null, null, new Guid("01a2340d-0c00-77f5-98f5-c504c607df2c") },
                    { new Guid("01a2340d-0c00-7a7f-94ca-60e87ea19c0b"), null, "REGION", null, null, new Guid("01a2340d-0c00-7be6-98c5-da854b1ebd21"), "fr", "Europe", null, null, null },
                    { new Guid("01a2340d-0c00-7a83-beef-13cc03529439"), null, "LANGUAGE", null, null, null, "en", "Hindi", null, new Guid("01a2340d-0c00-77be-be60-3ce9e929605c"), null },
                    { new Guid("01a2340d-0c00-7a89-9f63-4254b9ce2f7a"), null, "TIME_ZONE", null, null, null, "fr", "Kanton", null, null, new Guid("01a2340d-0c00-787b-99bf-2aeb7944bfd8") },
                    { new Guid("01a2340d-0c00-7a8f-a505-0202323e18d7"), null, "TIME_ZONE", null, null, null, "fr", "Kathmandu", null, null, new Guid("01a2340d-0c00-7daf-8d60-b8f79372ff07") },
                    { new Guid("01a2340d-0c00-7a91-a6ad-cb491f7effd2"), null, "TIME_ZONE", null, null, null, "en", "Sitka", null, null, new Guid("01a2340d-0c00-788a-b091-2039e85d7cfa") },
                    { new Guid("01a2340d-0c00-7a95-b265-ff07812c19c7"), null, "TIME_ZONE", null, null, null, "en", "La Paz", null, null, new Guid("01a2340d-0c00-73e5-aeb9-d0c7eeb7e312") },
                    { new Guid("01a2340d-0c00-7aa4-adc0-aa9bc6efcc69"), null, "TIME_ZONE", null, null, null, "fr", "Miquelon", null, null, new Guid("01a2340d-0c00-7b05-84b9-d4a89bc7373b") },
                    { new Guid("01a2340d-0c00-7aa9-be58-350009a5c0a1"), null, "TIME_ZONE", null, null, null, "en", "Cape Verde", null, null, new Guid("01a2340d-0c00-79fa-b20a-74c76ff9f74d") },
                    { new Guid("01a2340d-0c00-7aaa-af2d-c1e2b9753426"), null, "TIME_ZONE", null, null, null, "fr", "Heure du Centre (Mexico)", null, null, new Guid("01a2340d-0c00-7417-8ad7-0ea23004565b") },
                    { new Guid("01a2340d-0c00-7ab9-8c66-2defd1acb364"), null, "TIME_ZONE", null, null, null, "fr", "Inuvik", null, null, new Guid("01a2340d-0c00-7879-89f2-a4c9667619c9") },
                    { new Guid("01a2340d-0c00-7abe-bd33-b07fc6511e89"), null, "TIME_ZONE", null, null, null, "en", "Sofia", null, null, new Guid("01a2340d-0c00-786d-84c7-2bab3c35d90e") },
                    { new Guid("01a2340d-0c00-7ac2-9b20-026f0dc8d2d1"), null, "TIME_ZONE", null, null, null, "en", "Menominee", null, null, new Guid("01a2340d-0c00-7289-8e7a-68f42efa4c97") },
                    { new Guid("01a2340d-0c00-7ac7-8b8e-34ade4efdbd6"), null, "TIME_ZONE", null, null, null, "en", "Tbilisi", null, null, new Guid("01a2340d-0c00-7e57-a971-46b6e955806d") },
                    { new Guid("01a2340d-0c00-7ac7-aa1f-80defc1e07fb"), null, "TIME_ZONE", null, null, null, "fr", "Bakou", null, null, new Guid("01a2340d-0c00-7bf7-93da-fab92dadb634") },
                    { new Guid("01a2340d-0c00-7ace-b0ff-5b902e0103ee"), null, "TIME_ZONE", null, null, null, "fr", "Kaliningrad", null, null, new Guid("01a2340d-0c00-7a3a-a2c1-357ece2626d1") },
                    { new Guid("01a2340d-0c00-7acf-8c31-b57a8059c2b3"), null, "DATE_FORMAT", null, new Guid("01a2340d-0c00-71c8-a519-e1fbe9a0f397"), null, "en", "11/03/2026, 12-hour clock", null, null, null },
                    { new Guid("01a2340d-0c00-7ad3-9cb5-844a6b162248"), null, "TIME_ZONE", null, null, null, "en", "Central European Time (Brussels)", null, null, new Guid("01a2340d-0c00-772b-831f-0f42189afcc1") },
                    { new Guid("01a2340d-0c00-7ad6-b6a8-27a71783eb37"), null, "TIME_ZONE", null, null, null, "fr", "Kaboul", null, null, new Guid("01a2340d-0c00-7865-8e17-9cf714e2e523") },
                    { new Guid("01a2340d-0c00-7afc-8328-9d0f08322462"), null, "TIME_ZONE", null, null, null, "en", "Monticello", null, null, new Guid("01a2340d-0c00-7feb-ba11-1f31ca8ba4aa") },
                    { new Guid("01a2340d-0c00-7b05-9fc8-1878ce6dc950"), null, "TIME_ZONE", null, null, null, "en", "Madeira", null, null, new Guid("01a2340d-0c00-748d-9c80-df42d143332e") },
                    { new Guid("01a2340d-0c00-7b08-ae68-bbc6b2353408"), null, "TIME_ZONE", null, null, null, "en", "Ushuaia", null, null, new Guid("01a2340d-0c00-7837-9fdc-85173aca0a03") },
                    { new Guid("01a2340d-0c00-7b0c-81c8-54295b521015"), null, "TIME_ZONE", null, null, null, "en", "La Rioja", null, null, new Guid("01a2340d-0c00-7f4b-81be-408b5119389d") },
                    { new Guid("01a2340d-0c00-7b0e-9d37-85e94717fd90"), null, "TIME_ZONE", null, null, null, "fr", "Tongatapu", null, null, new Guid("01a2340d-0c00-79a8-ac1f-ccae33fb41e9") },
                    { new Guid("01a2340d-0c00-7b10-927e-d94f8019cce1"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Europe de l'Ouest (Lisbonne)", null, null, new Guid("01a2340d-0c00-7528-b7bf-14d0502fdb21") },
                    { new Guid("01a2340d-0c00-7b28-9490-5747441629aa"), null, "TIME_ZONE", null, null, null, "fr", "Troll Station", null, null, new Guid("01a2340d-0c00-7dab-b517-eb341e7564a2") },
                    { new Guid("01a2340d-0c00-7b2c-8fe8-cab1beeec2c0"), null, "TIME_ZONE", null, null, null, "en", "Resolute", null, null, new Guid("01a2340d-0c00-7178-96e6-1f2db054dfff") },
                    { new Guid("01a2340d-0c00-7b2d-94dd-a035f5311a7b"), null, "TIME_ZONE", null, null, null, "en", "Guatemala", null, null, new Guid("01a2340d-0c00-758e-af25-6b19c6f32886") },
                    { new Guid("01a2340d-0c00-7b35-85d3-519bb6dcc8c0"), null, "TIME_ZONE", null, null, null, "en", "Palau", null, null, new Guid("01a2340d-0c00-72e3-9e40-d73d30a5984c") },
                    { new Guid("01a2340d-0c00-7b38-b4b1-cea42377a04b"), null, "TIME_ZONE", null, null, null, "en", "Manila", null, null, new Guid("01a2340d-0c00-74e2-af22-004a1b8968a9") },
                    { new Guid("01a2340d-0c00-7b39-84a9-5f28c40f6a34"), null, "TIME_ZONE", null, null, null, "fr", "Istanbul", null, null, new Guid("01a2340d-0c00-7824-841c-67768af92fd3") },
                    { new Guid("01a2340d-0c00-7b3b-92ce-4c25a71e5ad4"), null, "TIME_ZONE", null, null, null, "en", "Shanghai", null, null, new Guid("01a2340d-0c00-7f9b-9840-3e3b1cfa0c98") },
                    { new Guid("01a2340d-0c00-7b4d-b6a3-fa586f758fb1"), null, "NUMBER_FORMAT", null, null, null, "fr", "1,23,456.78 (groupement indien)", new Guid("01a2340d-0c00-7b1e-ae41-dfe1200ee8b7"), null, null },
                    { new Guid("01a2340d-0c00-7b50-8f87-be7a106013d2"), null, "TIME_ZONE", null, null, null, "en", "Chisinau", null, null, new Guid("01a2340d-0c00-7e80-8516-65a8a9108bcd") },
                    { new Guid("01a2340d-0c00-7b51-8606-e3d1bb83ced0"), null, "TIME_ZONE", null, null, null, "fr", "Téhéran", null, null, new Guid("01a2340d-0c00-7998-94bc-be43bebdda94") },
                    { new Guid("01a2340d-0c00-7b53-a857-87ff980ff024"), null, "TIME_ZONE", null, null, null, "en", "Ciudad Juarez", null, null, new Guid("01a2340d-0c00-7edf-828b-5e8e79fd9571") },
                    { new Guid("01a2340d-0c00-7b54-bb91-6d2a17209c50"), null, "TIME_ZONE", null, null, null, "en", "Tomsk", null, null, new Guid("01a2340d-0c00-7785-94f2-679dd6ceffa0") },
                    { new Guid("01a2340d-0c00-7b55-bf44-570d3639a056"), null, "TIME_ZONE", null, null, null, "en", "Kostanay", null, null, new Guid("01a2340d-0c00-7324-9d71-00115add6ba2") },
                    { new Guid("01a2340d-0c00-7b56-8d86-1f6a0e35cf74"), null, "TIME_ZONE", null, null, null, "en", "Galápagos Islands", null, null, new Guid("01a2340d-0c00-758a-8181-66212c96f733") },
                    { new Guid("01a2340d-0c00-7b5d-ab0f-4363ce87bc41"), null, "TIME_ZONE", null, null, null, "fr", "Shanghai", null, null, new Guid("01a2340d-0c00-7f9b-9840-3e3b1cfa0c98") },
                    { new Guid("01a2340d-0c00-7b74-b4e7-77923adb2f7a"), null, "TIME_ZONE", null, null, null, "fr", "Bucarest", null, null, new Guid("01a2340d-0c00-7597-9861-8aaf7dd14a1a") },
                    { new Guid("01a2340d-0c00-7b77-a2e9-2afe67676348"), null, "TIME_ZONE", null, null, null, "en", "Ashgabat", null, null, new Guid("01a2340d-0c00-7171-b928-786519f84f70") },
                    { new Guid("01a2340d-0c00-7b85-ab38-9fa225c70568"), null, "TIME_ZONE", null, null, null, "en", "Moscow", null, null, new Guid("01a2340d-0c00-70a1-9a76-a2286ba4527c") },
                    { new Guid("01a2340d-0c00-7b86-82b6-67996b27d18c"), null, "TIME_ZONE", null, null, null, "en", "Fort Nelson", null, null, new Guid("01a2340d-0c00-7fac-a3eb-b36d5a1a29b6") },
                    { new Guid("01a2340d-0c00-7ba9-8434-8daff9cfcd1f"), null, "DATE_FORMAT", null, new Guid("01a2340d-0c00-7667-9ec4-dac1733c4e1c"), null, "fr", "2026-11-03, format 24 heures", null, null, null },
                    { new Guid("01a2340d-0c00-7baf-9a94-261bc2840712"), null, "TIME_ZONE", null, null, null, "fr", "Hermosillo", null, null, new Guid("01a2340d-0c00-721f-a5d4-061fb93f6ac6") },
                    { new Guid("01a2340d-0c00-7baf-b7c6-2e20adef6ccf"), null, "TIME_ZONE", null, null, null, "en", "Bahia Banderas", null, null, new Guid("01a2340d-0c00-78ad-be9e-fd8ef52745ec") },
                    { new Guid("01a2340d-0c00-7bb2-bec6-64c136295f80"), null, "TIME_ZONE", null, null, null, "en", "Port-au-Prince", null, null, new Guid("01a2340d-0c00-7d0e-af63-04298d51946d") },
                    { new Guid("01a2340d-0c00-7bb6-a227-d6937a5dadd1"), null, "LANGUAGE", null, null, null, "fr", "Arabe", null, new Guid("01a2340d-0c00-7fc7-acc1-6dd67a2e031f"), null },
                    { new Guid("01a2340d-0c00-7bb7-a7ba-b4545c0633e7"), null, "TIME_ZONE", null, null, null, "fr", "Cap-Vert", null, null, new Guid("01a2340d-0c00-79fa-b20a-74c76ff9f74d") },
                    { new Guid("01a2340d-0c00-7bb8-8007-0907202798a8"), null, "TIME_ZONE", null, null, null, "fr", "Île de Pâques", null, null, new Guid("01a2340d-0c00-7ee2-9723-764e1d50b069") },
                    { new Guid("01a2340d-0c00-7bbe-9dae-cae5c3d9a822"), null, "TIME_ZONE", null, null, null, "en", "Grand Turk", null, null, new Guid("01a2340d-0c00-739e-9681-790dd27f6805") },
                    { new Guid("01a2340d-0c00-7bc1-a6d0-4ba3806c045e"), null, "TIME_ZONE", null, null, null, "fr", "Cambridge Bay", null, null, new Guid("01a2340d-0c00-7763-872c-49683854e164") },
                    { new Guid("01a2340d-0c00-7bc1-b29d-13139e39ae8b"), null, "TIME_ZONE", null, null, null, "en", "Mendoza", null, null, new Guid("01a2340d-0c00-78ec-a0f9-6bfa0548a327") },
                    { new Guid("01a2340d-0c00-7bc4-9b6d-062627adcd58"), null, "TIME_ZONE", null, null, null, "fr", "Kosrae", null, null, new Guid("01a2340d-0c00-77d2-9921-ee00525407be") },
                    { new Guid("01a2340d-0c00-7be1-a6d1-4c3740c50689"), null, "TIME_ZONE", null, null, null, "en", "Boise", null, null, new Guid("01a2340d-0c00-742c-987c-6a07d31bc112") },
                    { new Guid("01a2340d-0c00-7bef-8beb-111439676500"), null, "TIME_ZONE", null, null, null, "fr", "Recife", null, null, new Guid("01a2340d-0c00-7fc8-a8bf-f6c19e70cf8c") },
                    { new Guid("01a2340d-0c00-7bf3-86f9-99009ee7a73b"), null, "TIME_ZONE", null, null, null, "en", "Yukon Time (Whitehorse)", null, null, new Guid("01a2340d-0c00-782d-a148-82e90a357999") },
                    { new Guid("01a2340d-0c00-7bfd-bebe-8bd21991ea8c"), null, "TIME_ZONE", null, null, null, "en", "Glace Bay", null, null, new Guid("01a2340d-0c00-7515-b57a-5c9949574562") },
                    { new Guid("01a2340d-0c00-7bfe-9d3d-481041e135f4"), null, "TIME_ZONE", null, null, null, "en", "Krasnoyarsk", null, null, new Guid("01a2340d-0c00-7050-8c27-8a773a384d15") },
                    { new Guid("01a2340d-0c00-7bff-9316-3f8be3b508b5"), null, "TIME_ZONE", null, null, null, "en", "Tegucigalpa", null, null, new Guid("01a2340d-0c00-76e5-899b-a24ff6f1ebdb") },
                    { new Guid("01a2340d-0c00-7c05-8b10-de8519d8d224"), null, "TIME_ZONE", null, null, null, "fr", "Metlakatla", null, null, new Guid("01a2340d-0c00-7309-8370-90ee1033005b") },
                    { new Guid("01a2340d-0c00-7c06-9f96-4b3e5e7e4a8d"), null, "TIME_ZONE", null, null, null, "en", "Danmarkshavn", null, null, new Guid("01a2340d-0c00-7692-87a8-2ed17210293e") },
                    { new Guid("01a2340d-0c00-7c12-b233-e72a8cab5163"), null, "TIME_ZONE", null, null, null, "en", "Petersburg", null, null, new Guid("01a2340d-0c00-7957-9fd9-1b02406404ba") },
                    { new Guid("01a2340d-0c00-7c12-b523-da54f3cdc75c"), null, "TIME_ZONE", null, null, null, "fr", "Tirane", null, null, new Guid("01a2340d-0c00-76e2-91e9-810c606e5233") },
                    { new Guid("01a2340d-0c00-7c12-bb9b-b864bb6bb394"), null, "TIME_ZONE", null, null, null, "en", "Aktau", null, null, new Guid("01a2340d-0c00-70c0-9e78-9afb69ac4a57") },
                    { new Guid("01a2340d-0c00-7c14-8d6d-83760d3e37f8"), null, "TIME_ZONE", null, null, null, "en", "Gaza", null, null, new Guid("01a2340d-0c00-7c33-b6d3-1ce0f626d0f7") },
                    { new Guid("01a2340d-0c00-7c23-8f0d-015839a7d4b0"), null, "TIME_ZONE", null, null, null, "fr", "Nauru", null, null, new Guid("01a2340d-0c00-79d9-a63b-5e3ee32304da") },
                    { new Guid("01a2340d-0c00-7c28-9c0d-cd54af5e6b63"), null, "LANGUAGE", null, null, null, "en", "French", null, new Guid("01a2340d-0c00-72f2-9d65-46d11946da3e"), null },
                    { new Guid("01a2340d-0c00-7c2d-91a4-93c38527a65b"), null, "TIME_ZONE", null, null, null, "en", "Boa Vista", null, null, new Guid("01a2340d-0c00-7a37-b1b8-27f8edfbf1f0") },
                    { new Guid("01a2340d-0c00-7c47-944c-17fca2dac219"), null, "TIME_ZONE", null, null, null, "fr", "Athènes", null, null, new Guid("01a2340d-0c00-756d-b7d8-c9753fc8a42e") },
                    { new Guid("01a2340d-0c00-7c47-b83c-c994d61b5eee"), null, "TIME_ZONE", null, null, null, "fr", "Dawson", null, null, new Guid("01a2340d-0c00-7f46-b92a-f76bf6b186c0") },
                    { new Guid("01a2340d-0c00-7c56-bfb8-91c414d5fb21"), null, "TIME_ZONE", null, null, null, "en", "Chatham Islands", null, null, new Guid("01a2340d-0c00-76f9-a3d9-c9412b18860a") },
                    { new Guid("01a2340d-0c00-7c5b-9a48-c46346d340cd"), null, "TIME_ZONE", null, null, null, "fr", "Merida", null, null, new Guid("01a2340d-0c00-70e7-97ff-1af2891f4f6c") },
                    { new Guid("01a2340d-0c00-7c5f-8463-7085efad293f"), null, "TIME_ZONE", null, null, null, "fr", "Santarem", null, null, new Guid("01a2340d-0c00-72cb-a797-25a8f5b7c3f3") },
                    { new Guid("01a2340d-0c00-7c62-aee5-cedde6c3e13b"), null, "TIME_ZONE", null, null, null, "fr", "Fort Nelson", null, null, new Guid("01a2340d-0c00-7fac-a3eb-b36d5a1a29b6") },
                    { new Guid("01a2340d-0c00-7c63-a2ef-c55ed8ed2a94"), null, "TIME_ZONE", null, null, null, "en", "Jerusalem", null, null, new Guid("01a2340d-0c00-7a8b-9b29-9406b2ba1b3c") },
                    { new Guid("01a2340d-0c00-7c6d-a4e5-f1f7262ca378"), null, "TIME_ZONE", null, null, null, "fr", "Kostanaï", null, null, new Guid("01a2340d-0c00-7324-9d71-00115add6ba2") },
                    { new Guid("01a2340d-0c00-7c74-93b2-884d9ac5a87a"), null, "TIME_ZONE", null, null, null, "fr", "Jujuy", null, null, new Guid("01a2340d-0c00-7902-ade8-fbe22f4056fa") },
                    { new Guid("01a2340d-0c00-7c76-8143-67728d685a59"), null, "TIME_ZONE", null, null, null, "en", "Samarkand", null, null, new Guid("01a2340d-0c00-7190-b96e-7a9822c61966") },
                    { new Guid("01a2340d-0c00-7c79-bb1a-255b7a2af57f"), null, "LANGUAGE", null, null, null, "fr", "Italien", null, new Guid("01a2340d-0c00-7dfc-9ec9-33a269f71b8a"), null },
                    { new Guid("01a2340d-0c00-7c90-abc1-b872de9e732c"), null, "TIME_ZONE", null, null, null, "fr", "Moncton", null, null, new Guid("01a2340d-0c00-7e59-aaad-caefe66366b5") },
                    { new Guid("01a2340d-0c00-7c9d-a33e-4b96095f2a53"), null, "TIME_ZONE", null, null, null, "en", "Eucla", null, null, new Guid("01a2340d-0c00-7f11-832d-d736b8c58441") },
                    { new Guid("01a2340d-0c00-7ca0-a7fb-73f36c172377"), null, "TIME_ZONE", null, null, null, "fr", "Éfaté", null, null, new Guid("01a2340d-0c00-73ea-921a-fcc5cbd3cb43") },
                    { new Guid("01a2340d-0c00-7ca8-8d14-79e48da99393"), null, "REGION", null, null, new Guid("01a2340d-0c00-7929-b187-182443a8d948"), "en", "North America", null, null, null },
                    { new Guid("01a2340d-0c00-7cac-a9d2-87f9582b1464"), null, "TIME_ZONE", null, null, null, "fr", "Bissau", null, null, new Guid("01a2340d-0c00-7451-8740-80f932be9545") },
                    { new Guid("01a2340d-0c00-7cb2-be82-250376e133a3"), null, "TIME_ZONE", null, null, null, "en", "Sao Paulo", null, null, new Guid("01a2340d-0c00-7460-b49a-dc1e5b094952") },
                    { new Guid("01a2340d-0c00-7cbb-9601-7784fa43877e"), null, "TIME_ZONE", null, null, null, "fr", "Laâyoune", null, null, new Guid("01a2340d-0c00-774c-98ec-a1b0804adf49") },
                    { new Guid("01a2340d-0c00-7cbc-b6d5-a617aadba3a5"), null, "TIME_ZONE", null, null, null, "fr", "Johannesburg", null, null, new Guid("01a2340d-0c00-7043-bebb-946d3e87aaf9") },
                    { new Guid("01a2340d-0c00-7cbe-b4b3-bf8f5209bb84"), null, "TIME_ZONE", null, null, null, "en", "Vostok Station", null, null, new Guid("01a2340d-0c00-7223-be34-1768beab29da") },
                    { new Guid("01a2340d-0c00-7cbf-9cbd-941c2efa4c3f"), null, "TIME_ZONE", null, null, null, "fr", "El Salvador", null, null, new Guid("01a2340d-0c00-7572-892e-17fe3fe6c1d2") },
                    { new Guid("01a2340d-0c00-7cc4-a4b6-6168ef3a3c50"), null, "TIME_ZONE", null, null, null, "fr", "Hobart", null, null, new Guid("01a2340d-0c00-7c1b-b619-b99c7de5d509") },
                    { new Guid("01a2340d-0c00-7cce-98c2-66196382aeb8"), null, "TIME_ZONE", null, null, null, "en", "Buenos Aires", null, null, new Guid("01a2340d-0c00-7a09-a1df-59a773b83b5c") },
                    { new Guid("01a2340d-0c00-7ccf-9a42-60b583273f5c"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Europe centrale (Varsovie)", null, null, new Guid("01a2340d-0c00-7e0e-887d-6cf284a4c632") },
                    { new Guid("01a2340d-0c00-7cd0-bd7e-647598745b55"), null, "TIME_ZONE", null, null, null, "fr", "Casablanca", null, null, new Guid("01a2340d-0c00-7a93-a04d-87e8354e3fb0") },
                    { new Guid("01a2340d-0c00-7cdb-b2ea-9e0384ec86ef"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Europe centrale (Oslo)", null, null, new Guid("01a2340d-0c00-7ac8-b6b3-fe0833c33900") },
                    { new Guid("01a2340d-0c00-7cdd-b377-f59685c491ad"), null, "TIME_ZONE", null, null, null, "en", "Singapore", null, null, new Guid("01a2340d-0c00-7900-823b-59277f70162a") },
                    { new Guid("01a2340d-0c00-7cdf-b683-dfeaa2643fd7"), null, "TIME_ZONE", null, null, null, "en", "Coyhaique", null, null, new Guid("01a2340d-0c00-7703-ac01-023681fb3ab0") },
                    { new Guid("01a2340d-0c00-7ceb-a488-2054fbd16c95"), null, "TIME_ZONE", null, null, null, "en", "Yangon", null, null, new Guid("01a2340d-0c00-7d0d-995d-f56791cae816") },
                    { new Guid("01a2340d-0c00-7cf3-adca-ac487d787528"), null, "TIME_ZONE", null, null, null, "en", "Riga", null, null, new Guid("01a2340d-0c00-7653-a233-fffaef22ac0d") },
                    { new Guid("01a2340d-0c00-7cf4-bb55-8312e0b1e393"), null, "TIME_ZONE", null, null, null, "fr", "Noronha", null, null, new Guid("01a2340d-0c00-71d9-815f-71fc6c101b6f") },
                    { new Guid("01a2340d-0c00-7d03-9a08-20cb018bb7e1"), null, "TIME_ZONE", null, null, null, "en", "San Juan", null, null, new Guid("01a2340d-0c00-78bb-8ee4-6724b1d01c1a") },
                    { new Guid("01a2340d-0c00-7d09-8d51-62fce421da14"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Europe centrale (Vienne)", null, null, new Guid("01a2340d-0c00-70fa-9864-fe71a2c15479") },
                    { new Guid("01a2340d-0c00-7d13-9814-de1f184254aa"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Est (New York)", null, null, new Guid("01a2340d-0c00-715b-8eca-97ffc6a3e642") },
                    { new Guid("01a2340d-0c00-7d23-aad2-1d06a8bcc5c6"), null, "TIME_ZONE", null, null, null, "en", "Salta", null, null, new Guid("01a2340d-0c00-7d14-ba16-24783e1d5c25") },
                    { new Guid("01a2340d-0c00-7d25-996c-f47aa55320a7"), null, "DATE_FORMAT", null, new Guid("01a2340d-0c00-771a-a4b6-ac475ccbe2dc"), null, "en", "03 Nov 2026, 24-hour clock", null, null, null },
                    { new Guid("01a2340d-0c00-7d26-83c8-2ccd4392cbd7"), null, "TIME_ZONE", null, null, null, "fr", "Juba", null, null, new Guid("01a2340d-0c00-7118-b20f-6531319ea862") },
                    { new Guid("01a2340d-0c00-7d2d-8a0f-286499a05b78"), null, "TIME_ZONE", null, null, null, "en", "Puerto Rico", null, null, new Guid("01a2340d-0c00-70eb-959b-5590da107510") },
                    { new Guid("01a2340d-0c00-7d2f-b6fc-c9f0af9c0360"), null, "TIME_ZONE", null, null, null, "fr", "Vladivostok", null, null, new Guid("01a2340d-0c00-714a-a426-c49f63c72b00") },
                    { new Guid("01a2340d-0c00-7d39-9e04-0346ad306b63"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Europe centrale (Bruxelles)", null, null, new Guid("01a2340d-0c00-772b-831f-0f42189afcc1") },
                    { new Guid("01a2340d-0c00-7d41-b231-05446afbf6c3"), null, "TIME_ZONE", null, null, null, "en", "Bahia", null, null, new Guid("01a2340d-0c00-7469-b937-f172429311b0") },
                    { new Guid("01a2340d-0c00-7d4a-b87e-1d3ac0633ec8"), null, "TIME_ZONE", null, null, null, "fr", "Juneau", null, null, new Guid("01a2340d-0c00-7827-bf2f-df2d2822a5ed") },
                    { new Guid("01a2340d-0c00-7d4d-9e91-42cadcb6e75f"), null, "TIME_ZONE", null, null, null, "en", "Atlantic Time (Halifax)", null, null, new Guid("01a2340d-0c00-7bca-8c69-305381bcb6f6") },
                    { new Guid("01a2340d-0c00-7d59-8ffc-76992abab15c"), null, "TIME_ZONE", null, null, null, "en", "Dubai", null, null, new Guid("01a2340d-0c00-74bd-98dd-e972164b9902") },
                    { new Guid("01a2340d-0c00-7d62-9636-4b6d9af1ee94"), null, "TIME_ZONE", null, null, null, "en", "Vladivostok", null, null, new Guid("01a2340d-0c00-714a-a426-c49f63c72b00") },
                    { new Guid("01a2340d-0c00-7d6a-be13-1412359cfd19"), null, "TIME_ZONE", null, null, null, "en", "Caracas", null, null, new Guid("01a2340d-0c00-7b46-bead-d33ee4b3a550") },
                    { new Guid("01a2340d-0c00-7d6e-b921-850e74831e83"), null, "TIME_ZONE", null, null, null, "en", "Bougainville", null, null, new Guid("01a2340d-0c00-76d6-8599-3868c39ec10a") },
                    { new Guid("01a2340d-0c00-7d71-9082-7de944f2a44d"), null, "TIME_ZONE", null, null, null, "fr", "Sofia", null, null, new Guid("01a2340d-0c00-786d-84c7-2bab3c35d90e") },
                    { new Guid("01a2340d-0c00-7d76-a0b5-3512d75e00cf"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Europe centrale (Copenhague)", null, null, new Guid("01a2340d-0c00-78d4-b984-d4f2418dfed0") },
                    { new Guid("01a2340d-0c00-7d7c-9534-5bbb3e7b5c89"), null, "TIME_ZONE", null, null, null, "fr", "Jakarta", null, null, new Guid("01a2340d-0c00-7b81-bdac-9fbb33c389ae") },
                    { new Guid("01a2340d-0c00-7d7e-a2c5-3240f8980eda"), null, "TIME_ZONE", null, null, null, "fr", "Knox [Indiana]", null, null, new Guid("01a2340d-0c00-7f2b-85cc-57f15745601b") },
                    { new Guid("01a2340d-0c00-7d7f-932d-b11a58d4a4e5"), null, "TIME_ZONE", null, null, null, "en", "Magadan", null, null, new Guid("01a2340d-0c00-7d1f-9284-0a66824cd4c8") },
                    { new Guid("01a2340d-0c00-7d7f-b729-8d06515aec84"), null, "TIME_ZONE", null, null, null, "en", "Moncton", null, null, new Guid("01a2340d-0c00-7e59-aaad-caefe66366b5") },
                    { new Guid("01a2340d-0c00-7d82-9795-b2cbbc679c6a"), null, "TIME_ZONE", null, null, null, "en", "Perth", null, null, new Guid("01a2340d-0c00-75fb-aee0-f7c4afe6160d") },
                    { new Guid("01a2340d-0c00-7d84-93e1-1577355bbe17"), null, "TIME_ZONE", null, null, null, "en", "Busingen", null, null, new Guid("01a2340d-0c00-7446-ae8c-d7fcc64f5625") },
                    { new Guid("01a2340d-0c00-7d87-bc78-914800ac494b"), null, "TIME_ZONE", null, null, null, "en", "Central European Time (Amsterdam)", null, null, new Guid("01a2340d-0c00-7a0f-a9d2-209a151519c1") },
                    { new Guid("01a2340d-0c00-7d8b-9dca-c743fd70b4ce"), null, "TIME_ZONE", null, null, null, "fr", "Maldives", null, null, new Guid("01a2340d-0c00-726f-9ee8-f414a73999ff") },
                    { new Guid("01a2340d-0c00-7d8e-bfce-3b6ea1b7212d"), null, "TIME_ZONE", null, null, null, "fr", "Marquises", null, null, new Guid("01a2340d-0c00-7804-9de2-cdcb35991517") },
                    { new Guid("01a2340d-0c00-7d98-9d6b-ef4b0e12c4ea"), null, "TIME_ZONE", null, null, null, "fr", "Famagouste", null, null, new Guid("01a2340d-0c00-7a43-8cb7-294f16938c14") },
                    { new Guid("01a2340d-0c00-7d9d-a3f5-70b17e392b73"), null, "TIME_ZONE", null, null, null, "en", "Cuiaba", null, null, new Guid("01a2340d-0c00-7421-885f-70cc794a3cdb") },
                    { new Guid("01a2340d-0c00-7dba-82f0-d89ab443b59c"), null, "TIME_ZONE", null, null, null, "fr", "Heure du Pacifique (Tijuana)", null, null, new Guid("01a2340d-0c00-773e-8141-daff02f5b0b9") },
                    { new Guid("01a2340d-0c00-7dbb-b5ec-bd8bcd8ff35c"), null, "TIME_ZONE", null, null, null, "en", "Panama", null, null, new Guid("01a2340d-0c00-77d2-af2a-d55fa3dc7d7d") },
                    { new Guid("01a2340d-0c00-7dc1-90a2-c7e2c2489f8d"), null, "TIME_ZONE", null, null, null, "fr", "Irkoutsk", null, null, new Guid("01a2340d-0c00-71b0-9a34-7f5d45c1a53c") },
                    { new Guid("01a2340d-0c00-7dc3-8be0-625faa2760a0"), null, "TIME_ZONE", null, null, null, "en", "Tripoli", null, null, new Guid("01a2340d-0c00-7177-9cab-8878cfee87d1") },
                    { new Guid("01a2340d-0c00-7dd0-b0bb-7cb9de2a1f78"), null, "TIME_ZONE", null, null, null, "en", "Recife", null, null, new Guid("01a2340d-0c00-7fc8-a8bf-f6c19e70cf8c") },
                    { new Guid("01a2340d-0c00-7dd0-bb25-8dae3f09bd56"), null, "TIME_ZONE", null, null, null, "en", "Srednekolymsk", null, null, new Guid("01a2340d-0c00-7c99-9a74-18b7c1c5eec8") },
                    { new Guid("01a2340d-0c00-7dd5-876a-7a745d3487b4"), null, "TIME_ZONE", null, null, null, "fr", "Heure de l'Europe centrale (Madrid)", null, null, new Guid("01a2340d-0c00-7cf5-8b72-fae5946f7985") },
                    { new Guid("01a2340d-0c00-7de4-a7f6-723a36652b1a"), null, "TIME_ZONE", null, null, null, "fr", "Oulan-Bator", null, null, new Guid("01a2340d-0c00-7c27-99eb-ebb80c93b155") },
                    { new Guid("01a2340d-0c00-7de6-ae10-75370e0ec7ba"), null, "TIME_ZONE", null, null, null, "fr", "Ekaterinbourg", null, null, new Guid("01a2340d-0c00-71b9-b054-1f68665f81be") },
                    { new Guid("01a2340d-0c00-7df3-aeec-e351c1787f98"), null, "TIME_ZONE", null, null, null, "en", "Rarotonga", null, null, new Guid("01a2340d-0c00-7192-a654-3fe65aff283a") },
                    { new Guid("01a2340d-0c00-7df3-b2db-32b6553c3bd7"), null, "TIME_ZONE", null, null, null, "en", "Niue", null, null, new Guid("01a2340d-0c00-741c-845b-3bca72336557") },
                    { new Guid("01a2340d-0c00-7df4-af93-e2d095155c38"), null, "TIME_ZONE", null, null, null, "en", "Central Standard Time (Regina)", null, null, new Guid("01a2340d-0c00-7f89-94c7-7d04867ef96f") },
                    { new Guid("01a2340d-0c00-7e03-9b4c-3a1a92602b3f"), null, "TIME_ZONE", null, null, null, "en", "Monrovia", null, null, new Guid("01a2340d-0c00-7714-ae9f-eac3786e6387") },
                    { new Guid("01a2340d-0c00-7e0e-8311-d4132265cd10"), null, "TIME_ZONE", null, null, null, "en", "Indianapolis", null, null, new Guid("01a2340d-0c00-7f1b-98bc-33f71a9bfc76") },
                    { new Guid("01a2340d-0c00-7e19-a37c-bda0c28ea420"), null, "TIME_ZONE", null, null, null, "en", "Paramaribo", null, null, new Guid("01a2340d-0c00-7dc9-9449-1f7089e745cc") },
                    { new Guid("01a2340d-0c00-7e19-bddc-9100a10df1f9"), null, "TIME_ZONE", null, null, null, "fr", "Pitcairn Islands", null, null, new Guid("01a2340d-0c00-7c19-8a05-ec2276dba85a") },
                    { new Guid("01a2340d-0c00-7e21-8892-0feb0cddd91b"), null, "TIME_ZONE", null, null, null, "fr", "Port-au-Prince", null, null, new Guid("01a2340d-0c00-7d0e-af63-04298d51946d") },
                    { new Guid("01a2340d-0c00-7e27-9fa3-e9277cac37ba"), null, "TIME_ZONE", null, null, null, "fr", "Anadyr", null, null, new Guid("01a2340d-0c00-7161-922c-9b487bc3b009") },
                    { new Guid("01a2340d-0c00-7e28-9256-1b4fb04c5fa5"), null, "TIME_ZONE", null, null, null, "fr", "La Havane", null, null, new Guid("01a2340d-0c00-7139-a4dd-29d535396db3") },
                    { new Guid("01a2340d-0c00-7e2d-8698-51ea53c3162b"), null, "TIME_ZONE", null, null, null, "fr", "Budapest", null, null, new Guid("01a2340d-0c00-7357-ac01-e801bbbef386") },
                    { new Guid("01a2340d-0c00-7e31-bdc4-064bee89069f"), null, "TIME_ZONE", null, null, null, "fr", "Mendoza", null, null, new Guid("01a2340d-0c00-78ec-a0f9-6bfa0548a327") },
                    { new Guid("01a2340d-0c00-7e32-af8e-ea2761f0583e"), null, "TIME_ZONE", null, null, null, "fr", "Lindeman", null, null, new Guid("01a2340d-0c00-7676-9adc-b6a489677116") },
                    { new Guid("01a2340d-0c00-7e33-8463-4e0a23822455"), null, "TIME_ZONE", null, null, null, "en", "Jujuy", null, null, new Guid("01a2340d-0c00-7902-ade8-fbe22f4056fa") },
                    { new Guid("01a2340d-0c00-7e3f-9427-1f56b6c7b838"), null, "TIME_ZONE", null, null, null, "fr", "Yangon", null, null, new Guid("01a2340d-0c00-7d0d-995d-f56791cae816") },
                    { new Guid("01a2340d-0c00-7e48-b7de-54278905732d"), null, "TIME_ZONE", null, null, null, "en", "Winamac", null, null, new Guid("01a2340d-0c00-7d0d-b996-9aa9a7766b8d") },
                    { new Guid("01a2340d-0c00-7e4a-863c-dbd506b16305"), null, "TIME_ZONE", null, null, null, "fr", "Heure de Terre-Neuve (St. John's)", null, null, new Guid("01a2340d-0c00-7646-a1c5-36e25520d5b8") },
                    { new Guid("01a2340d-0c00-7e4c-81ef-e9847d0d7e4d"), null, "TIME_ZONE", null, null, null, "fr", "Guayaquil", null, null, new Guid("01a2340d-0c00-7b49-9f82-3c0fbdde8fd6") },
                    { new Guid("01a2340d-0c00-7e4e-a51e-747888c9293e"), null, "TIME_ZONE", null, null, null, "fr", "Lord Howe Island", null, null, new Guid("01a2340d-0c00-7c61-961f-d66df1e4cf18") },
                    { new Guid("01a2340d-0c00-7e73-9203-3180058567d9"), null, "TIME_ZONE", null, null, null, "fr", "Adélaïde", null, null, new Guid("01a2340d-0c00-7f1c-b72e-9c7eb0f69641") },
                    { new Guid("01a2340d-0c00-7e7e-8146-ee21eafd837e"), null, "TIME_ZONE", null, null, null, "en", "Tarawa", null, null, new Guid("01a2340d-0c00-7e31-8970-b857037d3c75") },
                    { new Guid("01a2340d-0c00-7e80-8b10-0ba0265a2fd1"), null, "TIME_ZONE", null, null, null, "fr", "Punta Arenas", null, null, new Guid("01a2340d-0c00-7630-8c2b-eae263c350a2") },
                    { new Guid("01a2340d-0c00-7e80-a378-697d8db9b0a1"), null, "TIME_ZONE", null, null, null, "en", "Mountain Time (Edmonton)", null, null, new Guid("01a2340d-0c00-7bd3-978f-1074eef52536") },
                    { new Guid("01a2340d-0c00-7e84-beba-dd961e4a6349"), null, "TIME_ZONE", null, null, null, "fr", "Boa Vista", null, null, new Guid("01a2340d-0c00-7a37-b1b8-27f8edfbf1f0") },
                    { new Guid("01a2340d-0c00-7e8b-8c02-bbed1c1111f8"), null, "TIME_ZONE", null, null, null, "en", "Fiji", null, null, new Guid("01a2340d-0c00-705c-972e-e2d151cb0b9d") },
                    { new Guid("01a2340d-0c00-7e8b-939b-fe4243f7ef2b"), null, "TIME_ZONE", null, null, null, "fr", "Magadan", null, null, new Guid("01a2340d-0c00-7d1f-9284-0a66824cd4c8") },
                    { new Guid("01a2340d-0c00-7e8f-8bdf-a6059f6a6fd4"), null, "TIME_ZONE", null, null, null, "fr", "Ciudad Juarez", null, null, new Guid("01a2340d-0c00-7edf-828b-5e8e79fd9571") },
                    { new Guid("01a2340d-0c00-7e8f-9711-8ad3794c0000"), null, "TIME_ZONE", null, null, null, "en", "Abidjan", null, null, new Guid("01a2340d-0c00-7122-a200-818027fd7202") },
                    { new Guid("01a2340d-0c00-7e94-8e58-24485003ca86"), null, "TIME_ZONE", null, null, null, "en", "Chita", null, null, new Guid("01a2340d-0c00-781b-9fa8-b48ede950aa5") },
                    { new Guid("01a2340d-0c00-7e98-a409-d91f69be2e44"), null, "TIME_ZONE", null, null, null, "fr", "Ceuta", null, null, new Guid("01a2340d-0c00-7b6a-a7b3-765a495f52a8") },
                    { new Guid("01a2340d-0c00-7e9f-a112-6906a0c36946"), null, "LANGUAGE", null, null, null, "en", "German", null, new Guid("01a2340d-0c00-7777-bf20-349b18a46f38"), null },
                    { new Guid("01a2340d-0c00-7ea2-966b-431282b18de9"), null, "TIME_ZONE", null, null, null, "en", "Casablanca", null, null, new Guid("01a2340d-0c00-7a93-a04d-87e8354e3fb0") },
                    { new Guid("01a2340d-0c00-7eab-8706-e20b5ee40bb4"), null, "TIME_ZONE", null, null, null, "en", "Nuuk", null, null, new Guid("01a2340d-0c00-7dad-9524-4cabba0583a0") },
                    { new Guid("01a2340d-0c00-7eaf-8477-22fe1dff7b4e"), null, "TIME_ZONE", null, null, null, "fr", "Douchanbé", null, null, new Guid("01a2340d-0c00-7dce-965b-4282db47fbed") },
                    { new Guid("01a2340d-0c00-7eb0-a81d-a13fce2ffce1"), null, "LANGUAGE", null, null, null, "fr", "Portugais", null, new Guid("01a2340d-0c00-7209-8911-a66d8bf21082"), null },
                    { new Guid("01a2340d-0c00-7eb3-8998-f7ba94895ee1"), null, "LANGUAGE", null, null, null, "en", "Arabic", null, new Guid("01a2340d-0c00-7fc7-acc1-6dd67a2e031f"), null },
                    { new Guid("01a2340d-0c00-7eb8-8101-4e28284586fa"), null, "TIME_ZONE", null, null, null, "en", "Miquelon", null, null, new Guid("01a2340d-0c00-7b05-84b9-d4a89bc7373b") },
                    { new Guid("01a2340d-0c00-7ec1-890f-eff8dda40d50"), null, "TIME_ZONE", null, null, null, "en", "Swift Current", null, null, new Guid("01a2340d-0c00-7f24-bb9c-5e8c22bc289a") },
                    { new Guid("01a2340d-0c00-7ec6-b316-183124eed8b1"), null, "TIME_ZONE", null, null, null, "fr", "Samara", null, null, new Guid("01a2340d-0c00-7f82-9fb4-f5eb64a29066") },
                    { new Guid("01a2340d-0c00-7ec8-8113-56fff45f148e"), null, "TIME_ZONE", null, null, null, "fr", "Kyiv", null, null, new Guid("01a2340d-0c00-7455-bf6e-52021cfc5e7e") },
                    { new Guid("01a2340d-0c00-7ec8-a1f5-da09bb520ddf"), null, "NUMBER_FORMAT", null, null, null, "en", "1,23,456.78 (India grouping)", new Guid("01a2340d-0c00-7b1e-ae41-dfe1200ee8b7"), null, null },
                    { new Guid("01a2340d-0c00-7ec9-b816-9c5339621b35"), null, "DATE_FORMAT", null, new Guid("01a2340d-0c00-7c27-9d77-f216f4272c45"), null, "fr", "03/11/2026, format 24 heures", null, null, null },
                    { new Guid("01a2340d-0c00-7ed9-bd45-95ed3e9c9a0e"), null, "LANGUAGE", null, null, null, "fr", "Chinois simplifié", null, new Guid("01a2340d-0c00-7009-a218-9e56a1cdea0b"), null },
                    { new Guid("01a2340d-0c00-7eda-b58c-ed1dfdaecfa5"), null, "TIME_ZONE", null, null, null, "fr", "Bogota", null, null, new Guid("01a2340d-0c00-7e9b-8229-13a5a352ff7c") },
                    { new Guid("01a2340d-0c00-7edd-aa6a-12fa59f13e42"), null, "TIME_ZONE", null, null, null, "fr", "Aktioubinsk", null, null, new Guid("01a2340d-0c00-76f1-b60d-ee08c4c6dc4d") },
                    { new Guid("01a2340d-0c00-7eeb-9b8c-7bfca87006e4"), null, "TIME_ZONE", null, null, null, "fr", "Heure du Centre (Winnipeg)", null, null, new Guid("01a2340d-0c00-7390-b559-8a72e9f4c7a0") },
                    { new Guid("01a2340d-0c00-7eef-a556-57d23fb3de0b"), null, "DATE_FORMAT", null, new Guid("01a2340d-0c00-7667-9ec4-dac1733c4e1c"), null, "en", "2026-11-03, 24-hour clock", null, null, null },
                    { new Guid("01a2340d-0c00-7ef3-8832-d6527bf2590b"), null, "TIME_ZONE", null, null, null, "en", "Khandyga", null, null, new Guid("01a2340d-0c00-737b-a498-58d103e10468") },
                    { new Guid("01a2340d-0c00-7ef5-a72f-7f1bbf93a23c"), null, "TIME_ZONE", null, null, null, "fr", "Tbilissi", null, null, new Guid("01a2340d-0c00-7e57-a971-46b6e955806d") },
                    { new Guid("01a2340d-0c00-7ef7-9f33-e45c52786564"), null, "TIME_ZONE", null, null, null, "en", "Sydney", null, null, new Guid("01a2340d-0c00-7be6-a159-e79e7a7a7c5a") },
                    { new Guid("01a2340d-0c00-7eff-b6d3-b3dd5fae7423"), null, "DATE_FORMAT", null, new Guid("01a2340d-0c00-77c8-acb8-a940c8e289df"), null, "en", "2026-11-03, 12-hour clock", null, null, null },
                    { new Guid("01a2340d-0c00-7f06-a8fe-4e512d580a5a"), null, "TIME_ZONE", null, null, null, "fr", "Asuncion", null, null, new Guid("01a2340d-0c00-7062-aad8-ce0eb1c9974a") },
                    { new Guid("01a2340d-0c00-7f08-b247-d4f0bdf28482"), null, "TIME_ZONE", null, null, null, "en", "Kathmandu", null, null, new Guid("01a2340d-0c00-7daf-8d60-b8f79372ff07") },
                    { new Guid("01a2340d-0c00-7f16-927b-e94a0d50c36a"), null, "TIME_ZONE", null, null, null, "fr", "Minsk", null, null, new Guid("01a2340d-0c00-7594-8b38-2a4dc11aa195") },
                    { new Guid("01a2340d-0c00-7f19-a4c5-36940c507096"), null, "TIME_ZONE", null, null, null, "en", "Costa Rica", null, null, new Guid("01a2340d-0c00-7724-8dd5-4dac4383a9d2") },
                    { new Guid("01a2340d-0c00-7f21-bd03-3c42c3dde343"), null, "TIME_ZONE", null, null, null, "en", "Pacific Time (Los Angeles)", null, null, new Guid("01a2340d-0c00-79ee-bda0-59c7ad4c8ca3") },
                    { new Guid("01a2340d-0c00-7f22-aac1-65a2f75342fd"), null, "TIME_ZONE", null, null, null, "fr", "Heure normale des Rocheuses (Phoenix)", null, null, new Guid("01a2340d-0c00-7708-8a66-88f11f99a6ae") },
                    { new Guid("01a2340d-0c00-7f25-a73f-9a5ffb6e0b6a"), null, "TIME_ZONE", null, null, null, "fr", "Vincennes [Indiana]", null, null, new Guid("01a2340d-0c00-72ef-b780-65e2de51e68b") },
                    { new Guid("01a2340d-0c00-7f29-813f-eb791025431e"), null, "TIME_ZONE", null, null, null, "fr", "Tahiti", null, null, new Guid("01a2340d-0c00-7328-a9be-e542a8b30854") },
                    { new Guid("01a2340d-0c00-7f33-9d3d-6a90d59255e7"), null, "TIME_ZONE", null, null, null, "en", "Ulaanbaatar", null, null, new Guid("01a2340d-0c00-7c27-99eb-ebb80c93b155") },
                    { new Guid("01a2340d-0c00-7f3d-9a96-b2c6dbd4218a"), null, "TIME_ZONE", null, null, null, "fr", "Iakoutsk", null, null, new Guid("01a2340d-0c00-76c9-aeb4-4f6b0f2bb5ce") },
                    { new Guid("01a2340d-0c00-7f4b-ba2a-27f9121ccac3"), null, "TIME_ZONE", null, null, null, "en", "Bissau", null, null, new Guid("01a2340d-0c00-7451-8740-80f932be9545") },
                    { new Guid("01a2340d-0c00-7f50-b79f-1108dee6def4"), null, "TIME_ZONE", null, null, null, "fr", "Srednekolymsk", null, null, new Guid("01a2340d-0c00-7c99-9a74-18b7c1c5eec8") },
                    { new Guid("01a2340d-0c00-7f58-a888-08c7ecb33143"), null, "TIME_ZONE", null, null, null, "fr", "Tucuman", null, null, new Guid("01a2340d-0c00-7d4d-becc-a47acabed4c3") },
                    { new Guid("01a2340d-0c00-7f6a-aedd-698377f49f08"), null, "TIME_ZONE", null, null, null, "en", "Kiritimati", null, null, new Guid("01a2340d-0c00-78e5-ab90-2dd006a47d91") },
                    { new Guid("01a2340d-0c00-7f6b-9e42-7378134df7ab"), null, "TIME_ZONE", null, null, null, "en", "San Luis", null, null, new Guid("01a2340d-0c00-7e55-bb21-e728817c96c1") },
                    { new Guid("01a2340d-0c00-7f78-9e34-f12e393286d5"), null, "TIME_ZONE", null, null, null, "en", "Canaries", null, null, new Guid("01a2340d-0c00-758c-affa-b71bac728fb9") },
                    { new Guid("01a2340d-0c00-7f7f-85f5-2b02db3754f5"), null, "REGION", null, null, new Guid("01a2340d-0c00-7929-b187-182443a8d948"), "fr", "Amérique du Nord", null, null, null },
                    { new Guid("01a2340d-0c00-7f80-8a44-6bd8696acbc8"), null, "TIME_ZONE", null, null, null, "en", "Central Time (Winnipeg)", null, null, new Guid("01a2340d-0c00-7390-b559-8a72e9f4c7a0") },
                    { new Guid("01a2340d-0c00-7f84-bf8c-53656e80e73d"), null, "TIME_ZONE", null, null, null, "en", "Amman", null, null, new Guid("01a2340d-0c00-70d1-9c48-1662304e32b8") },
                    { new Guid("01a2340d-0c00-7f85-9e5b-8a7d37f63517"), null, "TIME_ZONE", null, null, null, "fr", "Andorre", null, null, new Guid("01a2340d-0c00-7788-9864-f1b2eea81639") },
                    { new Guid("01a2340d-0c00-7f8e-8cdc-80a9c2c88408"), null, "TIME_ZONE", null, null, null, "en", "Kirov", null, null, new Guid("01a2340d-0c00-791f-8547-5a91ea152f1f") },
                    { new Guid("01a2340d-0c00-7fa1-956e-f9d8ef3579b6"), null, "TIME_ZONE", null, null, null, "fr", "Mazatlan", null, null, new Guid("01a2340d-0c00-7763-8ce1-9c1a369393a3") },
                    { new Guid("01a2340d-0c00-7fa2-ac85-dfd6c6f0f20c"), null, "LANGUAGE", null, null, null, "fr", "Hindi", null, new Guid("01a2340d-0c00-77be-be60-3ce9e929605c"), null },
                    { new Guid("01a2340d-0c00-7fa6-b3d1-08433d1224ca"), null, "TIME_ZONE", null, null, null, "fr", "Faroe", null, null, new Guid("01a2340d-0c00-7976-8c47-54f88bd4a84e") },
                    { new Guid("01a2340d-0c00-7faf-a239-496520ade9c9"), null, "TIME_ZONE", null, null, null, "fr", "Simferopol", null, null, new Guid("01a2340d-0c00-73b3-bcc0-f09d5132c628") },
                    { new Guid("01a2340d-0c00-7fb4-96ce-3576749c0ddb"), null, "TIME_ZONE", null, null, null, "fr", "Windhoek", null, null, new Guid("01a2340d-0c00-71d1-8d71-369ad4e0696b") },
                    { new Guid("01a2340d-0c00-7fba-aaf4-ead2d9613dbe"), null, "TIME_ZONE", null, null, null, "fr", "Heure des Rocheuses (Edmonton)", null, null, new Guid("01a2340d-0c00-7bd3-978f-1074eef52536") },
                    { new Guid("01a2340d-0c00-7fba-b93b-18a66712f8ae"), null, "TIME_ZONE", null, null, null, "en", "Istanbul", null, null, new Guid("01a2340d-0c00-7824-841c-67768af92fd3") },
                    { new Guid("01a2340d-0c00-7fbe-897b-9b2e21d90626"), null, "TIME_ZONE", null, null, null, "fr", "Tegucigalpa", null, null, new Guid("01a2340d-0c00-76e5-899b-a24ff6f1ebdb") },
                    { new Guid("01a2340d-0c00-7fcc-aea8-c76989518078"), null, "TIME_ZONE", null, null, null, "en", "Andorra", null, null, new Guid("01a2340d-0c00-7788-9864-f1b2eea81639") },
                    { new Guid("01a2340d-0c00-7fd0-8430-e3dba1f7ac6f"), null, "TIME_ZONE", null, null, null, "en", "Ho Chi Minh", null, null, new Guid("01a2340d-0c00-7a70-9e51-ed4b93d6295b") },
                    { new Guid("01a2340d-0c00-7fd0-90f8-d2299feae89d"), null, "TIME_ZONE", null, null, null, "fr", "Grand Turk", null, null, new Guid("01a2340d-0c00-739e-9681-790dd27f6805") },
                    { new Guid("01a2340d-0c00-7fd2-bd90-18bb2fbd99a0"), null, "LANGUAGE", null, null, null, "fr", "Anglais", null, new Guid("01a2340d-0c00-7166-9c86-11060eff7df9"), null },
                    { new Guid("01a2340d-0c00-7fd4-8c05-ba54cde79e01"), null, "TIME_ZONE", null, null, null, "en", "Eastern European Time (Helsinki)", null, null, new Guid("01a2340d-0c00-7eb3-98c1-8e7138797586") },
                    { new Guid("01a2340d-0c00-7fd4-92fa-e58741a2f00b"), null, "TIME_ZONE", null, null, null, "fr", "Noumea", null, null, new Guid("01a2340d-0c00-76a7-84ea-d99082e155d4") },
                    { new Guid("01a2340d-0c00-7fd5-9ca6-1bd8a64f0168"), null, "TIME_ZONE", null, null, null, "en", "Urumqi", null, null, new Guid("01a2340d-0c00-7e14-96fe-ab3bcbf48245") },
                    { new Guid("01a2340d-0c00-7fe6-b173-e7a848a973cc"), null, "TIME_ZONE", null, null, null, "fr", "Gambier", null, null, new Guid("01a2340d-0c00-76e9-b7e0-4b322b67b46d") },
                    { new Guid("01a2340d-0c00-7fe9-b0ae-7d940b52e8b4"), null, "TIME_ZONE", null, null, null, "fr", "Dubaï", null, null, new Guid("01a2340d-0c00-74bd-98dd-e972164b9902") },
                    { new Guid("01a2340d-0c00-7ff0-ba1c-467014144722"), null, "TIME_ZONE", null, null, null, "en", "Knox", null, null, new Guid("01a2340d-0c00-7f2b-85cc-57f15745601b") },
                    { new Guid("01a2340d-0c00-7ff9-b3c4-6aefe3c495fb"), null, "TIME_ZONE", null, null, null, "en", "Hebron", null, null, new Guid("01a2340d-0c00-7d0c-a11e-605c6b4bb9b6") },
                    { new Guid("01a2340d-0c00-7ffe-b12e-dd79e7200645"), null, "TIME_ZONE", null, null, null, "fr", "Petersburg [Indiana]", null, null, new Guid("01a2340d-0c00-7957-9fd9-1b02406404ba") },
                    { new Guid("01a2340d-0c00-7fff-b000-4d55c5b89ff7"), null, "TIME_ZONE", null, null, null, "en", "UK Time (London)", null, null, new Guid("01a2340d-0c00-7a8a-bbb8-6c43ceac4b1f") }
                });

            migrationBuilder.InsertData(
                table: "administrative_divisions",
                columns: new[] { "administrative_division_id", "country_id", "display_sort_order", "division_code", "division_type_name", "is_division_active" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-702c-a5f4-0a50d0ac403c"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 37, "US-ND", "State", true },
                    { new Guid("01a2340d-0c00-7045-8828-e0cc3a8a7a89"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 6, "MX-CHH", "State", true },
                    { new Guid("01a2340d-0c00-7064-8423-42d624f4e0a7"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 13, "MX-JAL", "State", true },
                    { new Guid("01a2340d-0c00-708a-931b-99a2e13e23ba"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 41, "US-OR", "State", true },
                    { new Guid("01a2340d-0c00-70ab-a9b3-ecc6da7e02df"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 56, "US-WI", "State", true },
                    { new Guid("01a2340d-0c00-70df-9262-cee87c9557a9"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 13, "US-GU", "Territory", true },
                    { new Guid("01a2340d-0c00-711d-8960-6a6e91c0efbc"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 28, "US-MO", "State", true },
                    { new Guid("01a2340d-0c00-7121-81f4-e5247e4d4b1a"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 21, "MX-QUE", "State", true },
                    { new Guid("01a2340d-0c00-7139-901f-2e06fa308dff"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), 11, "CA-QC", "Province", true },
                    { new Guid("01a2340d-0c00-7141-a823-b2b5e93d7db4"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 30, "MX-VER", "State", true },
                    { new Guid("01a2340d-0c00-719a-9a82-5968d9192f3b"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 53, "US-VA", "State", true },
                    { new Guid("01a2340d-0c00-71a7-ac39-2dfc1a29baea"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 39, "US-OH", "State", true },
                    { new Guid("01a2340d-0c00-71e1-ad3c-dacdd70d8853"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 12, "MX-HID", "State", true },
                    { new Guid("01a2340d-0c00-721b-beac-14f7d1172517"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 57, "US-WY", "State", true },
                    { new Guid("01a2340d-0c00-7249-beba-2f912e91f9e6"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), 13, "CA-YT", "Territory", true },
                    { new Guid("01a2340d-0c00-7256-b94d-80355bb3aa29"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 1, "US-AL", "State", true },
                    { new Guid("01a2340d-0c00-726f-953d-3f0b867d99db"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 46, "US-SD", "State", true },
                    { new Guid("01a2340d-0c00-7274-9561-92d9233f5e33"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 47, "US-TN", "State", true },
                    { new Guid("01a2340d-0c00-727a-baba-fed191fee477"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 17, "MX-NAY", "State", true },
                    { new Guid("01a2340d-0c00-728b-99e4-44850748c10e"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), 2, "CA-BC", "Province", true },
                    { new Guid("01a2340d-0c00-729e-a454-adad31301c62"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 4, "MX-CAM", "State", true },
                    { new Guid("01a2340d-0c00-72ec-9df1-c4a846a0f593"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 17, "US-IN", "State", true },
                    { new Guid("01a2340d-0c00-7301-90b3-873854b1b2a2"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), 4, "CA-NB", "Province", true },
                    { new Guid("01a2340d-0c00-7322-bb2f-277d5a4c5c68"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 42, "US-PA", "State", true },
                    { new Guid("01a2340d-0c00-734d-981d-b2df301cbbaa"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), 8, "CA-NU", "Territory", true },
                    { new Guid("01a2340d-0c00-7383-bcd1-779f9d4e4053"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 11, "US-FL", "State", true },
                    { new Guid("01a2340d-0c00-7389-89dd-efe6dddfde7c"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), 9, "CA-ON", "Province", true },
                    { new Guid("01a2340d-0c00-739e-9d9c-e38c7d6230db"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 3, "US-AS", "Territory", true },
                    { new Guid("01a2340d-0c00-73f6-b05a-f15cd45d9d57"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 16, "US-IL", "State", true },
                    { new Guid("01a2340d-0c00-7416-a828-8f754a04f049"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 29, "MX-TLA", "State", true },
                    { new Guid("01a2340d-0c00-7431-bd3e-8273339ad85d"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 9, "US-DE", "State", true },
                    { new Guid("01a2340d-0c00-7433-b31d-c0613574a882"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 14, "US-HI", "State", true },
                    { new Guid("01a2340d-0c00-7449-acda-f61390531163"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 23, "MX-SLP", "State", true },
                    { new Guid("01a2340d-0c00-7455-9973-6249e8bf0129"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), 12, "CA-SK", "Province", true },
                    { new Guid("01a2340d-0c00-74a4-a809-385fad636420"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), 5, "CA-NL", "Province", true },
                    { new Guid("01a2340d-0c00-74b7-99e0-2bea167f9489"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 7, "US-CO", "State", true },
                    { new Guid("01a2340d-0c00-750b-94d2-a70bbada8c6f"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 6, "US-CA", "State", true },
                    { new Guid("01a2340d-0c00-753e-886d-9c0659531cc1"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 52, "US-VT", "State", true },
                    { new Guid("01a2340d-0c00-754d-b042-e1c977a2c74c"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 18, "US-IA", "State", true },
                    { new Guid("01a2340d-0c00-7565-9d18-af90578e07ad"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 2, "MX-BCN", "State", true },
                    { new Guid("01a2340d-0c00-7594-b01a-6d24dd6c169b"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 23, "US-MD", "State", true },
                    { new Guid("01a2340d-0c00-75a1-b54e-85f3d6adc90d"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 34, "US-NM", "State", true },
                    { new Guid("01a2340d-0c00-75af-bdc7-c96a278d0df0"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 31, "US-NV", "State", true },
                    { new Guid("01a2340d-0c00-75b9-a21c-88b9e1d8dcbe"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 33, "US-NJ", "State", true },
                    { new Guid("01a2340d-0c00-761c-a3aa-8cba4555c625"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 9, "MX-DUR", "State", true },
                    { new Guid("01a2340d-0c00-7689-a58e-a323b1037904"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 10, "US-DC", "FederalDistrict", true },
                    { new Guid("01a2340d-0c00-76c2-90ee-eb2b5c14c075"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), 10, "CA-PE", "Province", true },
                    { new Guid("01a2340d-0c00-76c5-a656-9d372db0e9f1"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 31, "MX-YUC", "State", true },
                    { new Guid("01a2340d-0c00-76d8-acfb-1bed0521b436"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 30, "US-NE", "State", true },
                    { new Guid("01a2340d-0c00-76f5-bdb4-4589f98aa4eb"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 36, "US-NC", "State", true },
                    { new Guid("01a2340d-0c00-772e-9416-99378d33c803"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 32, "MX-ZAC", "State", true },
                    { new Guid("01a2340d-0c00-7760-90d1-9d03c5dde75d"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 4, "US-AZ", "State", true },
                    { new Guid("01a2340d-0c00-77a6-bba0-4f0a052665a6"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 2, "US-AK", "State", true },
                    { new Guid("01a2340d-0c00-77ce-b83f-1f8b95ae6375"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 8, "US-CT", "State", true },
                    { new Guid("01a2340d-0c00-77e5-967c-da28dfee6216"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 38, "US-MP", "Territory", true },
                    { new Guid("01a2340d-0c00-77f6-94b0-43910967d17a"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 19, "MX-OAX", "State", true },
                    { new Guid("01a2340d-0c00-780c-8aea-d9e2ea134c76"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 12, "US-GA", "State", true },
                    { new Guid("01a2340d-0c00-781e-a87a-cf7d0cfe98f8"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 24, "MX-SIN", "State", true },
                    { new Guid("01a2340d-0c00-7820-86cc-4a0256e52d6a"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 25, "MX-SON", "State", true },
                    { new Guid("01a2340d-0c00-7821-9f04-c031511cc16e"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 28, "MX-TAM", "State", true },
                    { new Guid("01a2340d-0c00-78ab-b71f-7d0d4dd5b77d"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 20, "MX-PUE", "State", true },
                    { new Guid("01a2340d-0c00-78c7-ae3b-7c2f099f41d1"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), 3, "CA-MB", "Province", true },
                    { new Guid("01a2340d-0c00-78f3-8e81-b74a2f87e7a1"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 10, "MX-GUA", "State", true },
                    { new Guid("01a2340d-0c00-792b-a337-fec55eb757a0"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 29, "US-MT", "State", true },
                    { new Guid("01a2340d-0c00-7936-abe7-291967d2819e"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 3, "MX-BCS", "State", true },
                    { new Guid("01a2340d-0c00-7976-87ed-d031f9d7239d"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 44, "US-RI", "State", true },
                    { new Guid("01a2340d-0c00-799a-aa6b-f7d47ca390ea"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 7, "MX-COA", "State", true },
                    { new Guid("01a2340d-0c00-79ae-9e26-b7f32dc1f3d3"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 24, "US-MA", "State", true },
                    { new Guid("01a2340d-0c00-79e4-8158-3c712e46157e"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 22, "MX-ROO", "State", true },
                    { new Guid("01a2340d-0c00-7a15-9a0f-e4502c982f4c"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 8, "MX-COL", "State", true },
                    { new Guid("01a2340d-0c00-7a21-bc44-896b2e033629"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 5, "MX-CHP", "State", true },
                    { new Guid("01a2340d-0c00-7b22-b89b-bbe7d0b669cf"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), 6, "CA-NT", "Territory", true },
                    { new Guid("01a2340d-0c00-7b5f-96d0-983738788805"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 15, "US-ID", "State", true },
                    { new Guid("01a2340d-0c00-7b94-9b85-de0c4e009b69"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 26, "US-MN", "State", true },
                    { new Guid("01a2340d-0c00-7bb3-aae2-5868f376c7fd"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 32, "US-NH", "State", true },
                    { new Guid("01a2340d-0c00-7bdc-b0c3-f21fdeb29ac9"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 15, "MX-MIC", "State", true },
                    { new Guid("01a2340d-0c00-7bf8-a302-dbbf94f10910"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 48, "US-TX", "State", true },
                    { new Guid("01a2340d-0c00-7c40-92e1-4e6ce2992f72"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 49, "US-VI", "Territory", true },
                    { new Guid("01a2340d-0c00-7c96-b5b9-456f4a16a849"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 16, "MX-MOR", "State", true },
                    { new Guid("01a2340d-0c00-7ca6-9670-166f910cff81"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 18, "MX-NLE", "State", true },
                    { new Guid("01a2340d-0c00-7cae-b029-a5cd5569b5e4"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 25, "US-MI", "State", true },
                    { new Guid("01a2340d-0c00-7cb0-b1db-c0f77120ab01"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 14, "MX-CMX", "FederalEntity", true },
                    { new Guid("01a2340d-0c00-7ce3-9a59-61a7c487516b"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), 7, "CA-NS", "Province", true },
                    { new Guid("01a2340d-0c00-7ceb-a136-97025dd80e88"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 11, "MX-GRO", "State", true },
                    { new Guid("01a2340d-0c00-7d11-9051-2a18701b96a7"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 54, "US-WA", "State", true },
                    { new Guid("01a2340d-0c00-7d13-a6c4-1d2b6112eaee"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 20, "US-KY", "State", true },
                    { new Guid("01a2340d-0c00-7d43-847c-94123b1e1572"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 51, "US-UT", "State", true },
                    { new Guid("01a2340d-0c00-7d4c-86c4-c5387958b84d"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 27, "MX-TAB", "State", true },
                    { new Guid("01a2340d-0c00-7d7c-9a44-43e50d60597a"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 50, "US-UM", "OutlyingArea", true },
                    { new Guid("01a2340d-0c00-7e40-becc-0d6e7de72dbc"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 40, "US-OK", "State", true },
                    { new Guid("01a2340d-0c00-7e70-8d8b-eab190371b46"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 27, "US-MS", "State", true },
                    { new Guid("01a2340d-0c00-7ea5-83cc-ba606ff9b908"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 5, "US-AR", "State", true },
                    { new Guid("01a2340d-0c00-7ea9-bed0-f95be95bb743"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 45, "US-SC", "State", true },
                    { new Guid("01a2340d-0c00-7eb0-9ba6-d752f5c93eab"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 1, "MX-AGU", "State", true },
                    { new Guid("01a2340d-0c00-7f2d-8eb7-7643494ea6ba"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 22, "US-ME", "State", true },
                    { new Guid("01a2340d-0c00-7f30-aebf-4892f49af3f0"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 55, "US-WV", "State", true },
                    { new Guid("01a2340d-0c00-7f83-846c-31c40aaf7183"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 35, "US-NY", "State", true },
                    { new Guid("01a2340d-0c00-7f95-824b-574ec9e4e659"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), 26, "MX-MEX", "State", true },
                    { new Guid("01a2340d-0c00-7fc8-abe2-19c39ade1676"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), 1, "CA-AB", "Province", true },
                    { new Guid("01a2340d-0c00-7fde-bd8a-79c18ebe2cdc"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 43, "US-PR", "Territory", true },
                    { new Guid("01a2340d-0c00-7fe9-b200-a8e0c9835a28"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 19, "US-KS", "State", true },
                    { new Guid("01a2340d-0c00-7fed-bb5c-d803e8009cd7"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), 21, "US-LA", "State", true }
                });

            migrationBuilder.InsertData(
                table: "option_geographic_affinities",
                columns: new[] { "option_geographic_affinity_id", "administrative_division_id", "affinity_basis_text", "affinity_country_id", "affinity_geographic_region_id", "affinity_priority", "affinity_revision", "catalog_type_key", "country_id", "date_format_preset_id", "geographic_region_id", "number_format_preset_id", "option_list_item_id", "retired_by_organization_catalog_change_id", "row_version_resolved_on", "row_version_state_name", "staged_by_organization_catalog_change_id", "supported_language_id", "tenant_id", "time_zone_catalog_id" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-7077-b6f7-f98c0683d480"), null, "intl_locale_tag fr-FR", new Guid("01a2340d-0c00-7bf0-9a90-7ce7e4e75a96"), null, 1, 1L, "NUMBER_FORMAT", null, null, null, new Guid("01a2340d-0c00-73a8-a174-c92dd362bf06"), null, null, null, "Effective", null, null, null, null },
                    { new Guid("01a2340d-0c00-7189-b94e-7284ef173967"), null, "intl_locale_tag fr-CA (Canadian French)", new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, 1L, "NUMBER_FORMAT", null, null, null, new Guid("01a2340d-0c00-710d-8533-d64c5c4f8e83"), null, null, null, "Effective", null, null, null, null },
                    { new Guid("01a2340d-0c00-71e5-8950-15315483ae56"), null, "intl_locale_tag es-MX", new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, 1, 1L, "NUMBER_FORMAT", null, null, null, new Guid("01a2340d-0c00-7b3c-b740-c5f6edc28487"), null, null, null, "Effective", null, null, null, null },
                    { new Guid("01a2340d-0c00-72a2-bf72-7b4a55dc41e0"), null, "intl_locale_tag de-DE", new Guid("01a2340d-0c00-726c-8707-b761510a6359"), null, 1, 1L, "NUMBER_FORMAT", null, null, null, new Guid("01a2340d-0c00-775f-a105-bf6622bb052c"), null, null, null, "Effective", null, null, null, null },
                    { new Guid("01a2340d-0c00-72e3-a6c7-ee7e85a9787b"), null, "intl_locale_tag en-GB", new Guid("01a2340d-0c00-75f3-90ad-bba11d1a222b"), null, 1, 1L, "DATE_FORMAT", null, new Guid("01a2340d-0c00-7c27-9d77-f216f4272c45"), null, null, null, null, null, "Effective", null, null, null, null },
                    { new Guid("01a2340d-0c00-736c-924d-636e999fffbc"), null, "intl_locale_tag en-US", new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, 1L, "DATE_FORMAT", null, new Guid("01a2340d-0c00-7fad-99ab-87e5c2957171"), null, null, null, null, null, "Effective", null, null, null, null },
                    { new Guid("01a2340d-0c00-7560-b880-e08d054bfc39"), null, "intl_locale_tag en-US", new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, 1L, "DATE_FORMAT", null, new Guid("01a2340d-0c00-71c8-a519-e1fbe9a0f397"), null, null, null, null, null, "Effective", null, null, null, null },
                    { new Guid("01a2340d-0c00-7872-81ad-e67c17de502f"), null, "intl_locale_tag en-CA", new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, 1L, "DATE_FORMAT", null, new Guid("01a2340d-0c00-7667-9ec4-dac1733c4e1c"), null, null, null, null, null, "Effective", null, null, null, null },
                    { new Guid("01a2340d-0c00-7877-b181-05ac90f23454"), null, "intl_locale_tag en-CA", new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, 1L, "NUMBER_FORMAT", null, null, null, new Guid("01a2340d-0c00-7979-ae4c-70ed9ca367b8"), null, null, null, "Effective", null, null, null, null },
                    { new Guid("01a2340d-0c00-7ce8-99f3-ff53fd3d64d4"), null, "intl_locale_tag en-GB", new Guid("01a2340d-0c00-75f3-90ad-bba11d1a222b"), null, 1, 1L, "DATE_FORMAT", null, new Guid("01a2340d-0c00-771a-a4b6-ac475ccbe2dc"), null, null, null, null, null, "Effective", null, null, null, null },
                    { new Guid("01a2340d-0c00-7d7f-ad2a-e56ba1d073f1"), null, "intl_locale_tag en-US", new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, 1L, "NUMBER_FORMAT", null, null, null, new Guid("01a2340d-0c00-7565-8a50-247337557082"), null, null, null, "Effective", null, null, null, null },
                    { new Guid("01a2340d-0c00-7fbe-b2c1-810610a09d8c"), null, "intl_locale_tag en-CA", new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, 1L, "DATE_FORMAT", null, new Guid("01a2340d-0c00-77c8-acb8-a940c8e289df"), null, null, null, null, null, "Effective", null, null, null, null }
                });

            migrationBuilder.InsertData(
                table: "option_list_items",
                columns: new[] { "option_list_item_id", "administrative_division_id", "country_id", "created_by_user_id", "created_on", "is_active", "modified_by_user_id", "modified_on", "option_display_text", "option_key", "option_list_id", "option_sort_order" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-714f-87bc-bfafa72b73ac"), null, new Guid("01a2340d-0c00-7ce2-8a55-7d04f7b7492d"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Spain", "es", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 9 },
                    { new Guid("01a2340d-0c00-735f-a837-15efaf262f44"), null, new Guid("01a2340d-0c00-7ced-a133-268441fe0b7a"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Netherlands", "nl", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 11 },
                    { new Guid("01a2340d-0c00-7607-a854-c1658089e13d"), null, new Guid("01a2340d-0c00-7b08-8db5-3b1837d4dad5"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Finland", "fi", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 18 },
                    { new Guid("01a2340d-0c00-7631-855c-8c412b60bb81"), null, new Guid("01a2340d-0c00-7bf0-9a90-7ce7e4e75a96"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "France", "fr", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 6 },
                    { new Guid("01a2340d-0c00-763f-bda7-f1a29e0816a4"), null, new Guid("01a2340d-0c00-7c77-96c5-55e56683f7a4"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Portugal", "pt", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 10 },
                    { new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"), null, new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Canada", "ca", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 1 },
                    { new Guid("01a2340d-0c00-7682-87f2-66dda27e0ac1"), null, new Guid("01a2340d-0c00-71e0-815f-8253fde0ce87"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Ireland", "ie", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 5 },
                    { new Guid("01a2340d-0c00-78e3-94a0-5233f6a5cc62"), null, new Guid("01a2340d-0c00-76e3-bbcb-4df3f6b0045b"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Denmark", "dk", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 17 },
                    { new Guid("01a2340d-0c00-79d8-b5b1-8185ee168bdc"), null, new Guid("01a2340d-0c00-7b47-9fc2-9e37f696ec0d"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Italy", "it", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 8 },
                    { new Guid("01a2340d-0c00-7a9e-a33b-a22f323a770f"), null, new Guid("01a2340d-0c00-75d4-b423-93eca8ecb031"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Norway", "no", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 16 },
                    { new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "United States", "us", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 2 },
                    { new Guid("01a2340d-0c00-7b33-858b-19a455a09d1e"), null, new Guid("01a2340d-0c00-75f3-90ad-bba11d1a222b"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "United Kingdom", "gb", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 4 },
                    { new Guid("01a2340d-0c00-7b49-bfcc-3f696e2088b6"), null, new Guid("01a2340d-0c00-748d-b515-ce5479299203"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Austria", "at", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 14 },
                    { new Guid("01a2340d-0c00-7c1a-8b98-595175644d9d"), null, new Guid("01a2340d-0c00-726c-8707-b761510a6359"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Germany", "de", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 7 },
                    { new Guid("01a2340d-0c00-7c4f-ad90-96caffaf09da"), null, new Guid("01a2340d-0c00-7fbb-a6fc-f0caa803db44"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Sweden", "se", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 15 },
                    { new Guid("01a2340d-0c00-7db6-86fe-115c377225ad"), null, new Guid("01a2340d-0c00-7fea-9eac-a76a965a1f80"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Poland", "pl", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 19 },
                    { new Guid("01a2340d-0c00-7e16-9970-a38eb252bfb2"), null, new Guid("01a2340d-0c00-76ae-8537-d102417e8abc"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Belgium", "be", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 12 },
                    { new Guid("01a2340d-0c00-7e8b-9b1f-32400d11dc9b"), null, new Guid("01a2340d-0c00-7ae3-b1cb-5b10c361559f"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Switzerland", "ch", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 13 },
                    { new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Mexico", "mx", new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"), 3 }
                });

            migrationBuilder.InsertData(
                table: "reference_catalog_names",
                columns: new[] { "reference_catalog_name_id", "administrative_division_id", "catalog_type_key", "country_id", "date_format_preset_id", "geographic_region_id", "language_code", "localized_display_name", "number_format_preset_id", "supported_language_id", "time_zone_catalog_id" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-7023-b69f-990ac79905c6"), null, "COUNTRY", new Guid("01a2340d-0c00-748d-b515-ce5479299203"), null, null, "en", "Austria", null, null, null },
                    { new Guid("01a2340d-0c00-70ce-ada0-e2a1a095e840"), null, "COUNTRY", new Guid("01a2340d-0c00-75d4-b423-93eca8ecb031"), null, null, "fr", "Norvège", null, null, null },
                    { new Guid("01a2340d-0c00-719d-b617-de46bcb5c9e9"), null, "COUNTRY", new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, null, "en", "Mexico", null, null, null },
                    { new Guid("01a2340d-0c00-71ac-b123-40a05e8892c6"), null, "COUNTRY", new Guid("01a2340d-0c00-7fbb-a6fc-f0caa803db44"), null, null, "fr", "Suède", null, null, null },
                    { new Guid("01a2340d-0c00-71b1-bc5e-8f78808e25cd"), null, "COUNTRY", new Guid("01a2340d-0c00-7fbb-a6fc-f0caa803db44"), null, null, "en", "Sweden", null, null, null },
                    { new Guid("01a2340d-0c00-71f4-a270-5b0e16699b9d"), null, "COUNTRY", new Guid("01a2340d-0c00-76ae-8537-d102417e8abc"), null, null, "fr", "Belgique", null, null, null },
                    { new Guid("01a2340d-0c00-7278-82be-34758b356876"), null, "COUNTRY", new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, null, "fr", "Mexique", null, null, null },
                    { new Guid("01a2340d-0c00-7361-8f5d-eaf88cbfe373"), null, "COUNTRY", new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, null, "fr", "États-Unis", null, null, null },
                    { new Guid("01a2340d-0c00-73a0-a999-04919c82f52b"), null, "COUNTRY", new Guid("01a2340d-0c00-7fea-9eac-a76a965a1f80"), null, null, "en", "Poland", null, null, null },
                    { new Guid("01a2340d-0c00-73b4-8bd5-aa1c0eeefb18"), null, "COUNTRY", new Guid("01a2340d-0c00-7bf0-9a90-7ce7e4e75a96"), null, null, "en", "France", null, null, null },
                    { new Guid("01a2340d-0c00-73cd-9f2a-a7bcd274dcfa"), null, "COUNTRY", new Guid("01a2340d-0c00-7ced-a133-268441fe0b7a"), null, null, "en", "Netherlands", null, null, null },
                    { new Guid("01a2340d-0c00-7466-b123-8d240bf9dc5a"), null, "COUNTRY", new Guid("01a2340d-0c00-76e3-bbcb-4df3f6b0045b"), null, null, "fr", "Danemark", null, null, null },
                    { new Guid("01a2340d-0c00-747b-82fb-4859f138d0cc"), null, "COUNTRY", new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, null, "en", "Canada", null, null, null },
                    { new Guid("01a2340d-0c00-7495-86a7-5edf7b61329c"), null, "COUNTRY", new Guid("01a2340d-0c00-7ce2-8a55-7d04f7b7492d"), null, null, "fr", "Espagne", null, null, null },
                    { new Guid("01a2340d-0c00-74f5-8c2a-f347e0499423"), null, "COUNTRY", new Guid("01a2340d-0c00-7ae3-b1cb-5b10c361559f"), null, null, "fr", "Suisse", null, null, null },
                    { new Guid("01a2340d-0c00-7606-8bf0-106c66d2842d"), null, "COUNTRY", new Guid("01a2340d-0c00-75d4-b423-93eca8ecb031"), null, null, "en", "Norway", null, null, null },
                    { new Guid("01a2340d-0c00-761c-99da-ae2181ef3591"), null, "COUNTRY", new Guid("01a2340d-0c00-7ce2-8a55-7d04f7b7492d"), null, null, "en", "Spain", null, null, null },
                    { new Guid("01a2340d-0c00-765b-93b5-3fcdf69a797a"), null, "COUNTRY", new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, null, "fr", "Canada", null, null, null },
                    { new Guid("01a2340d-0c00-769e-9c9b-6e4d41c5610c"), null, "COUNTRY", new Guid("01a2340d-0c00-7b08-8db5-3b1837d4dad5"), null, null, "en", "Finland", null, null, null },
                    { new Guid("01a2340d-0c00-76f1-8a3c-66bb425380bc"), null, "COUNTRY", new Guid("01a2340d-0c00-71e0-815f-8253fde0ce87"), null, null, "en", "Ireland", null, null, null },
                    { new Guid("01a2340d-0c00-770e-812e-ce05be425ec0"), null, "COUNTRY", new Guid("01a2340d-0c00-7bf0-9a90-7ce7e4e75a96"), null, null, "fr", "France", null, null, null },
                    { new Guid("01a2340d-0c00-7905-a89d-18b7b5703b24"), null, "COUNTRY", new Guid("01a2340d-0c00-76ae-8537-d102417e8abc"), null, null, "en", "Belgium", null, null, null },
                    { new Guid("01a2340d-0c00-7a7d-bf03-026859716695"), null, "COUNTRY", new Guid("01a2340d-0c00-76e3-bbcb-4df3f6b0045b"), null, null, "en", "Denmark", null, null, null },
                    { new Guid("01a2340d-0c00-7a86-b5b6-29f1a6312c4e"), null, "COUNTRY", new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, null, "en", "United States", null, null, null },
                    { new Guid("01a2340d-0c00-7c38-b546-a81e07a8d7b2"), null, "COUNTRY", new Guid("01a2340d-0c00-7b47-9fc2-9e37f696ec0d"), null, null, "en", "Italy", null, null, null },
                    { new Guid("01a2340d-0c00-7ca0-9bda-287cde9eeb38"), null, "COUNTRY", new Guid("01a2340d-0c00-7b47-9fc2-9e37f696ec0d"), null, null, "fr", "Italie", null, null, null },
                    { new Guid("01a2340d-0c00-7cfe-9a8a-f18fe2c582e1"), null, "COUNTRY", new Guid("01a2340d-0c00-7c77-96c5-55e56683f7a4"), null, null, "en", "Portugal", null, null, null },
                    { new Guid("01a2340d-0c00-7d2e-9954-3f90a5ff0090"), null, "COUNTRY", new Guid("01a2340d-0c00-71e0-815f-8253fde0ce87"), null, null, "fr", "Irlande", null, null, null },
                    { new Guid("01a2340d-0c00-7db6-aa1c-ee00eedd63f4"), null, "COUNTRY", new Guid("01a2340d-0c00-7ae3-b1cb-5b10c361559f"), null, null, "en", "Switzerland", null, null, null },
                    { new Guid("01a2340d-0c00-7de9-ac7c-e21e18126a89"), null, "COUNTRY", new Guid("01a2340d-0c00-726c-8707-b761510a6359"), null, null, "en", "Germany", null, null, null },
                    { new Guid("01a2340d-0c00-7e0f-8589-c80ac57590c7"), null, "COUNTRY", new Guid("01a2340d-0c00-7b08-8db5-3b1837d4dad5"), null, null, "fr", "Finlande", null, null, null },
                    { new Guid("01a2340d-0c00-7e37-82d8-b35a706eb79c"), null, "COUNTRY", new Guid("01a2340d-0c00-748d-b515-ce5479299203"), null, null, "fr", "Autriche", null, null, null },
                    { new Guid("01a2340d-0c00-7eb4-a851-af09047d3ab1"), null, "COUNTRY", new Guid("01a2340d-0c00-7fea-9eac-a76a965a1f80"), null, null, "fr", "Pologne", null, null, null },
                    { new Guid("01a2340d-0c00-7ed5-8727-45d2c8c931ea"), null, "COUNTRY", new Guid("01a2340d-0c00-75f3-90ad-bba11d1a222b"), null, null, "en", "United Kingdom", null, null, null },
                    { new Guid("01a2340d-0c00-7ef5-99e8-c0137f8af5ff"), null, "COUNTRY", new Guid("01a2340d-0c00-726c-8707-b761510a6359"), null, null, "fr", "Allemagne", null, null, null },
                    { new Guid("01a2340d-0c00-7f3b-85c2-2874d9019f42"), null, "COUNTRY", new Guid("01a2340d-0c00-75f3-90ad-bba11d1a222b"), null, null, "fr", "Royaume-Uni", null, null, null },
                    { new Guid("01a2340d-0c00-7fcb-88e6-b51fd720f612"), null, "COUNTRY", new Guid("01a2340d-0c00-7c77-96c5-55e56683f7a4"), null, null, "fr", "Portugal", null, null, null },
                    { new Guid("01a2340d-0c00-7fdd-a0c6-d63b609e2672"), null, "COUNTRY", new Guid("01a2340d-0c00-7ced-a133-268441fe0b7a"), null, null, "fr", "Pays-Bas", null, null, null }
                });

            migrationBuilder.InsertData(
                table: "time_zone_geographic_mappings",
                columns: new[] { "time_zone_geographic_mapping_id", "country_id", "geographic_region_id", "mapping_sort_order", "mapping_source_name", "time_zone_catalog_id" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-7014-9f1f-4a0495c309e8"), new Guid("01a2340d-0c00-748d-b515-ce5479299203"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-70fa-9864-fe71a2c15479") },
                    { new Guid("01a2340d-0c00-7016-87c5-57aa58e6b427"), new Guid("01a2340d-0c00-71e0-815f-8253fde0ce87"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7167-ba06-40a3b404a23b") },
                    { new Guid("01a2340d-0c00-7034-b9c5-91300b384b76"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-78ad-be9e-fd8ef52745ec") },
                    { new Guid("01a2340d-0c00-7056-8e1e-2b6d323c3a69"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7a24-a43d-396ebdffd450") },
                    { new Guid("01a2340d-0c00-70a1-923d-0bf054ff2064"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7b0f-8243-74cb339a05c1") },
                    { new Guid("01a2340d-0c00-70c9-81b1-99a2f2c301ba"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-75d1-9b5d-3cc5b1eba92c") },
                    { new Guid("01a2340d-0c00-716e-be19-05f6ad4a429e"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-79ee-bda0-59c7ad4c8ca3") },
                    { new Guid("01a2340d-0c00-7190-b031-7547c4b33741"), new Guid("01a2340d-0c00-7c77-96c5-55e56683f7a4"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7cdc-9bab-027defdbf6d3") },
                    { new Guid("01a2340d-0c00-7194-a8e7-b309fef08c89"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7f1b-98bc-33f71a9bfc76") },
                    { new Guid("01a2340d-0c00-71bc-aed9-d68e3b6b33c8"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 2, "zone1970.tab", new Guid("01a2340d-0c00-7708-8a66-88f11f99a6ae") },
                    { new Guid("01a2340d-0c00-71c8-b1a4-6fa4fecc9866"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7646-a1c5-36e25520d5b8") },
                    { new Guid("01a2340d-0c00-71c9-aaf6-e69f1d754068"), new Guid("01a2340d-0c00-7fbb-a6fc-f0caa803db44"), null, 4, "zone1970.tab", new Guid("01a2340d-0c00-7add-8a17-9897835f69db") },
                    { new Guid("01a2340d-0c00-71d8-9485-ec2f8ecbf463"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7f89-94c7-7d04867ef96f") },
                    { new Guid("01a2340d-0c00-71e2-a71c-58c5285a043f"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7a64-9137-e298db5a1375") },
                    { new Guid("01a2340d-0c00-71ea-9a80-e8cbcd55e1ae"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7763-872c-49683854e164") },
                    { new Guid("01a2340d-0c00-71ff-a8fa-bac0a9963d26"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7edf-828b-5e8e79fd9571") },
                    { new Guid("01a2340d-0c00-721d-b147-37b32cff3333"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7827-bf2f-df2d2822a5ed") },
                    { new Guid("01a2340d-0c00-727d-981c-a67d984fb67f"), new Guid("01a2340d-0c00-7ced-a133-268441fe0b7a"), null, 2, "zone1970.tab", new Guid("01a2340d-0c00-772b-831f-0f42189afcc1") },
                    { new Guid("01a2340d-0c00-727f-9e04-a098fc6a622d"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7e59-9e3a-f35298014541") },
                    { new Guid("01a2340d-0c00-7339-b632-ff0671a6854b"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab", new Guid("01a2340d-0c00-72b5-b1c7-24ef968f6d3b") },
                    { new Guid("01a2340d-0c00-733e-9361-4fb4344aaeb6"), new Guid("01a2340d-0c00-7ced-a133-268441fe0b7a"), null, 1, "zone.tab", new Guid("01a2340d-0c00-7a0f-a9d2-209a151519c1") },
                    { new Guid("01a2340d-0c00-7359-9d3c-102911265e06"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7957-9fd9-1b02406404ba") },
                    { new Guid("01a2340d-0c00-736c-8914-380912971faa"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-75fc-80e4-34cac504b462") },
                    { new Guid("01a2340d-0c00-7383-9cfe-f4d4e688cb71"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-75b2-a53a-cd32653db07d") },
                    { new Guid("01a2340d-0c00-73a2-9618-eb2a73afbd46"), new Guid("01a2340d-0c00-7b08-8db5-3b1837d4dad5"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7eb3-98c1-8e7138797586") },
                    { new Guid("01a2340d-0c00-73a6-99d0-bdc077add764"), new Guid("01a2340d-0c00-7ae3-b1cb-5b10c361559f"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7046-a8c7-5610e40c62cf") },
                    { new Guid("01a2340d-0c00-73e1-b9a8-7cc1be0a773a"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7fac-a3eb-b36d5a1a29b6") },
                    { new Guid("01a2340d-0c00-7419-83e6-35a74b983c93"), new Guid("01a2340d-0c00-76e3-bbcb-4df3f6b0045b"), null, 2, "zone1970.tab", new Guid("01a2340d-0c00-7add-8a17-9897835f69db") },
                    { new Guid("01a2340d-0c00-7452-a76b-74c1d61a0895"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7d0d-b996-9aa9a7766b8d") },
                    { new Guid("01a2340d-0c00-7470-a34d-50dff7697772"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7f24-bb9c-5e8c22bc289a") },
                    { new Guid("01a2340d-0c00-7474-aa4f-5740bd662a13"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7e5a-93c8-c05bf84d5809") },
                    { new Guid("01a2340d-0c00-748c-ac96-bea6f7bafbd5"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-70e7-97ff-1af2891f4f6c") },
                    { new Guid("01a2340d-0c00-74a9-9ff8-42b6fc38d2e8"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-79f8-a7c8-7cc00158017b") },
                    { new Guid("01a2340d-0c00-74d4-bc5e-7b3c5ff3219b"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7763-8ce1-9c1a369393a3") },
                    { new Guid("01a2340d-0c00-7523-9e3f-382686fee835"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7309-8370-90ee1033005b") },
                    { new Guid("01a2340d-0c00-7525-8a6c-83e1b2134630"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-715b-8eca-97ffc6a3e642") },
                    { new Guid("01a2340d-0c00-753c-8dd8-a2d69f018a75"), new Guid("01a2340d-0c00-7ce2-8a55-7d04f7b7492d"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7cf5-8b72-fae5946f7985") },
                    { new Guid("01a2340d-0c00-7576-a93d-8206ade0a961"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7708-8a66-88f11f99a6ae") },
                    { new Guid("01a2340d-0c00-75a3-b0d8-9e17c1698248"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab", new Guid("01a2340d-0c00-7a4c-aed2-6f65523e4004") },
                    { new Guid("01a2340d-0c00-75ac-94a5-4bac7593755a"), new Guid("01a2340d-0c00-7c77-96c5-55e56683f7a4"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7528-b7bf-14d0502fdb21") },
                    { new Guid("01a2340d-0c00-75ce-ba97-da5eae63c400"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7879-89f2-a4c9667619c9") },
                    { new Guid("01a2340d-0c00-7605-a065-daa96352ac8e"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7515-b57a-5c9949574562") },
                    { new Guid("01a2340d-0c00-7642-b464-2c751deb67ba"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7f2b-85cc-57f15745601b") },
                    { new Guid("01a2340d-0c00-7674-8cd7-3c6395684566"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7bb7-9741-bed4a0ffe8f8") },
                    { new Guid("01a2340d-0c00-76c0-8435-8790b2d9efde"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7b55-b1c6-d487dcf0e4a0") },
                    { new Guid("01a2340d-0c00-76c2-bae1-acc530aa48dc"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7098-9985-509c678d1c91") },
                    { new Guid("01a2340d-0c00-7728-9e13-acaca7c05231"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-773e-8141-daff02f5b0b9") },
                    { new Guid("01a2340d-0c00-7745-acbe-531e068d5e72"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-721f-a5d4-061fb93f6ac6") },
                    { new Guid("01a2340d-0c00-7756-a28e-24c450d0caf6"), new Guid("01a2340d-0c00-76ae-8537-d102417e8abc"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-772b-831f-0f42189afcc1") },
                    { new Guid("01a2340d-0c00-7795-9bf4-2972b4996442"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone1970.tab", new Guid("01a2340d-0c00-70eb-959b-5590da107510") },
                    { new Guid("01a2340d-0c00-7816-8804-fac31876b77d"), new Guid("01a2340d-0c00-726c-8707-b761510a6359"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7add-8a17-9897835f69db") },
                    { new Guid("01a2340d-0c00-788c-9214-f25ead0cd736"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7289-8e7a-68f42efa4c97") },
                    { new Guid("01a2340d-0c00-78e5-8405-161469ccecbb"), new Guid("01a2340d-0c00-75d4-b423-93eca8ecb031"), null, 3, "zone1970.tab", new Guid("01a2340d-0c00-7add-8a17-9897835f69db") },
                    { new Guid("01a2340d-0c00-7971-b0c0-dce579a36c1e"), new Guid("01a2340d-0c00-726c-8707-b761510a6359"), null, 1, "zone.tab", new Guid("01a2340d-0c00-7446-ae8c-d7fcc64f5625") },
                    { new Guid("01a2340d-0c00-79a8-a146-c68d674e52a5"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7e59-aaad-caefe66366b5") },
                    { new Guid("01a2340d-0c00-7a2f-989e-8a12876c353d"), new Guid("01a2340d-0c00-726c-8707-b761510a6359"), null, 2, "zone1970.tab", new Guid("01a2340d-0c00-7046-a8c7-5610e40c62cf") },
                    { new Guid("01a2340d-0c00-7a3a-8af3-e77c05de97db"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-70fc-b5e5-8927358e5ee8") },
                    { new Guid("01a2340d-0c00-7aa0-96ae-13d1631f44f1"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7bd3-978f-1074eef52536") },
                    { new Guid("01a2340d-0c00-7acb-8d73-67f41b8f7c7f"), new Guid("01a2340d-0c00-7ce2-8a55-7d04f7b7492d"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-758c-affa-b71bac728fb9") },
                    { new Guid("01a2340d-0c00-7ad7-8212-f6650cdc89e7"), new Guid("01a2340d-0c00-7bf0-9a90-7ce7e4e75a96"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7780-8721-5f06f58e57a0") },
                    { new Guid("01a2340d-0c00-7ad9-8172-f5b84de490eb"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7390-b559-8a72e9f4c7a0") },
                    { new Guid("01a2340d-0c00-7afd-b0bd-ffd3febd4a1f"), new Guid("01a2340d-0c00-76e3-bbcb-4df3f6b0045b"), null, 1, "zone.tab", new Guid("01a2340d-0c00-78d4-b984-d4f2418dfed0") },
                    { new Guid("01a2340d-0c00-7b38-a00e-4ea35521d470"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7ae5-a3ca-24daaec02a4f") },
                    { new Guid("01a2340d-0c00-7b3b-b68b-dac86622ca02"), new Guid("01a2340d-0c00-7c77-96c5-55e56683f7a4"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-748d-9c80-df42d143332e") },
                    { new Guid("01a2340d-0c00-7b5c-8877-f3237384b9a4"), new Guid("01a2340d-0c00-75d4-b423-93eca8ecb031"), null, 1, "zone.tab", new Guid("01a2340d-0c00-7ac8-b6b3-fe0833c33900") },
                    { new Guid("01a2340d-0c00-7b84-83f7-d0b61a7e192c"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone1970.tab", new Guid("01a2340d-0c00-77d2-af2a-d55fa3dc7d7d") },
                    { new Guid("01a2340d-0c00-7be5-8598-3ba40c0c3363"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7ab3-a343-83172e264dc4") },
                    { new Guid("01a2340d-0c00-7c0e-b5b9-8661faa20b5d"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7efb-a074-b199dc8fde0b") },
                    { new Guid("01a2340d-0c00-7c16-9bb5-17348e3cd068"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7417-8ad7-0ea23004565b") },
                    { new Guid("01a2340d-0c00-7c68-8832-92dab40f97f0"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-782d-a148-82e90a357999") },
                    { new Guid("01a2340d-0c00-7c73-ab95-15b89d963c87"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-742c-987c-6a07d31bc112") },
                    { new Guid("01a2340d-0c00-7c79-bd2d-596c52797fc7"), new Guid("01a2340d-0c00-7fbb-a6fc-f0caa803db44"), null, 1, "zone.tab", new Guid("01a2340d-0c00-7718-8aec-f258ad008ba3") },
                    { new Guid("01a2340d-0c00-7cd5-87ef-afea60742525"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-78c5-999b-2892b820ae87") },
                    { new Guid("01a2340d-0c00-7cef-bf5c-9e44c0e48ec7"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7feb-ba11-1f31ca8ba4aa") },
                    { new Guid("01a2340d-0c00-7d06-b8fe-37f2d9d060c2"), new Guid("01a2340d-0c00-7b47-9fc2-9e37f696ec0d"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-75a6-b3e5-729cf6a39452") },
                    { new Guid("01a2340d-0c00-7d2f-8ab1-77bda5de2d85"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7178-96e6-1f2db054dfff") },
                    { new Guid("01a2340d-0c00-7d83-beea-7336fb0f6251"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-788a-b091-2039e85d7cfa") },
                    { new Guid("01a2340d-0c00-7d85-b707-463827abe65c"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7433-a53d-c439ae72cb7b") },
                    { new Guid("01a2340d-0c00-7ded-8198-8fa562948885"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab", new Guid("01a2340d-0c00-7953-a776-214e199200dd") },
                    { new Guid("01a2340d-0c00-7e1c-8ad1-1e4ad0368ccb"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-76ed-88a6-a520e86f6d6d") },
                    { new Guid("01a2340d-0c00-7e3a-98c1-6ed38d8f07ae"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7d1a-bfce-60b924d06181") },
                    { new Guid("01a2340d-0c00-7e3a-9bce-a5f9ca22b93d"), new Guid("01a2340d-0c00-70ce-b40e-29953a2a0e32"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-77f5-98f5-c504c607df2c") },
                    { new Guid("01a2340d-0c00-7eb3-a5c5-eb49c1f0d0f7"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7f46-b92a-f76bf6b186c0") },
                    { new Guid("01a2340d-0c00-7ec0-9bd2-c9dbfd53cf55"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7bca-8c69-305381bcb6f6") },
                    { new Guid("01a2340d-0c00-7f29-a5b3-3ef6f3132e8e"), new Guid("01a2340d-0c00-7ce2-8a55-7d04f7b7492d"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7b6a-a7b3-765a495f52a8") },
                    { new Guid("01a2340d-0c00-7f33-bd96-4b2ea95df7b1"), new Guid("01a2340d-0c00-75f3-90ad-bba11d1a222b"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7a8a-bbb8-6c43ceac4b1f") },
                    { new Guid("01a2340d-0c00-7f6f-af1f-733c2bf09863"), new Guid("01a2340d-0c00-7d7d-bf6f-ab3bab23e445"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7889-81cb-5e716e862923") },
                    { new Guid("01a2340d-0c00-7f75-a3e1-586f7b5eec4d"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7a4b-aa69-d10b9cfe58cc") },
                    { new Guid("01a2340d-0c00-7f89-a0b1-9e1b0cdbefea"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-787b-ad5f-5fd4e0b834fd") },
                    { new Guid("01a2340d-0c00-7f8e-a73c-fe56e857cc3d"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-72ef-b780-65e2de51e68b") },
                    { new Guid("01a2340d-0c00-7fdf-a9c3-e54ec1b7b46f"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7c0c-bbb0-53b5eb968f01") },
                    { new Guid("01a2340d-0c00-7fe9-8b15-752ca074b7bf"), new Guid("01a2340d-0c00-72c9-8422-6b0d99fd7a35"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-72bb-868a-cd3b7bc5f5bd") },
                    { new Guid("01a2340d-0c00-7ff9-bfbb-dec74f5e739c"), new Guid("01a2340d-0c00-7fea-9eac-a76a965a1f80"), null, 1, "zone.tab+zone1970.tab", new Guid("01a2340d-0c00-7e0e-887d-6cf284a4c632") }
                });

            migrationBuilder.InsertData(
                table: "option_list_items",
                columns: new[] { "option_list_item_id", "administrative_division_id", "country_id", "created_by_user_id", "created_on", "is_active", "modified_by_user_id", "modified_on", "option_display_text", "option_key", "option_list_id", "option_sort_order" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-702d-b4a9-272258918f53"), new Guid("01a2340d-0c00-7d13-a6c4-1d2b6112eaee"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Kentucky", "us_ky", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 20 },
                    { new Guid("01a2340d-0c00-704d-93c5-cf835d26b3f6"), new Guid("01a2340d-0c00-7249-beba-2f912e91f9e6"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Yukon", "ca_yt", new Guid("01a2340d-0c00-7719-914d-c756b32e960d"), 13 },
                    { new Guid("01a2340d-0c00-70a6-995b-e51959c51615"), new Guid("01a2340d-0c00-7fed-bb5c-d803e8009cd7"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Louisiana", "us_la", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 21 },
                    { new Guid("01a2340d-0c00-70fa-96f1-1deb4f0434df"), new Guid("01a2340d-0c00-7389-89dd-efe6dddfde7c"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Ontario", "ca_on", new Guid("01a2340d-0c00-7719-914d-c756b32e960d"), 9 },
                    { new Guid("01a2340d-0c00-70fb-9513-7f0d335d5805"), new Guid("01a2340d-0c00-780c-8aea-d9e2ea134c76"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Georgia", "us_ga", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 12 },
                    { new Guid("01a2340d-0c00-7104-a5c1-7dbedddc9d72"), new Guid("01a2340d-0c00-7fc8-abe2-19c39ade1676"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Alberta", "ca_ab", new Guid("01a2340d-0c00-7719-914d-c756b32e960d"), 1 },
                    { new Guid("01a2340d-0c00-711c-98f8-13acd7c21150"), new Guid("01a2340d-0c00-7f30-aebf-4892f49af3f0"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "West Virginia", "us_wv", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 55 },
                    { new Guid("01a2340d-0c00-711d-aa34-88b0daac6e92"), new Guid("01a2340d-0c00-739e-9d9c-e38c7d6230db"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "American Samoa", "us_as", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 3 },
                    { new Guid("01a2340d-0c00-711e-a952-ab2f519fc9a7"), new Guid("01a2340d-0c00-7045-8828-e0cc3a8a7a89"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Chihuahua", "mx_chh", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 6 },
                    { new Guid("01a2340d-0c00-7191-8447-6c72d95f95bf"), new Guid("01a2340d-0c00-7139-901f-2e06fa308dff"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Quebec", "ca_qc", new Guid("01a2340d-0c00-7719-914d-c756b32e960d"), 11 },
                    { new Guid("01a2340d-0c00-71ac-9f9e-497e122c9985"), new Guid("01a2340d-0c00-7f2d-8eb7-7643494ea6ba"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Maine", "us_me", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 22 },
                    { new Guid("01a2340d-0c00-71e0-9332-6d6dbf7d668a"), new Guid("01a2340d-0c00-7433-b31d-c0613574a882"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Hawaii", "us_hi", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 14 },
                    { new Guid("01a2340d-0c00-71e0-9417-3726e17408cd"), new Guid("01a2340d-0c00-70ab-a9b3-ecc6da7e02df"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Wisconsin", "us_wi", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 56 },
                    { new Guid("01a2340d-0c00-71f5-875a-88134a9f818d"), new Guid("01a2340d-0c00-729e-a454-adad31301c62"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Campeche", "mx_cam", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 4 },
                    { new Guid("01a2340d-0c00-71f6-bdfc-ff1b851ece62"), new Guid("01a2340d-0c00-74a4-a809-385fad636420"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Newfoundland and Labrador", "ca_nl", new Guid("01a2340d-0c00-7719-914d-c756b32e960d"), 5 },
                    { new Guid("01a2340d-0c00-71ff-a8bf-af7dc7cf7df2"), new Guid("01a2340d-0c00-78f3-8e81-b74a2f87e7a1"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Guanajuato", "mx_gua", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 10 },
                    { new Guid("01a2340d-0c00-7219-a64a-d63806d937e0"), new Guid("01a2340d-0c00-702c-a5f4-0a50d0ac403c"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "North Dakota", "us_nd", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 37 },
                    { new Guid("01a2340d-0c00-7239-be0e-57a2e5471abb"), new Guid("01a2340d-0c00-753e-886d-9c0659531cc1"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Vermont", "us_vt", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 52 },
                    { new Guid("01a2340d-0c00-7251-b78a-98661580107a"), new Guid("01a2340d-0c00-7689-a58e-a323b1037904"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "District of Columbia", "us_dc", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 10 },
                    { new Guid("01a2340d-0c00-7283-afc8-4d758e1e2089"), new Guid("01a2340d-0c00-7d4c-86c4-c5387958b84d"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Tabasco", "mx_tab", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 27 },
                    { new Guid("01a2340d-0c00-72b4-97ed-006ab91e5556"), new Guid("01a2340d-0c00-799a-aa6b-f7d47ca390ea"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Coahuila", "mx_coa", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 7 },
                    { new Guid("01a2340d-0c00-72d0-ad01-5182723e8c36"), new Guid("01a2340d-0c00-7121-81f4-e5247e4d4b1a"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Querétaro", "mx_que", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 21 },
                    { new Guid("01a2340d-0c00-7319-9413-ef7e9de7b418"), new Guid("01a2340d-0c00-7431-bd3e-8273339ad85d"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Delaware", "us_de", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 9 },
                    { new Guid("01a2340d-0c00-732c-9f3b-23e65bc4daf2"), new Guid("01a2340d-0c00-7eb0-9ba6-d752f5c93eab"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Aguascalientes", "mx_agu", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 1 },
                    { new Guid("01a2340d-0c00-7354-a477-608821f0f4b4"), new Guid("01a2340d-0c00-7322-bb2f-277d5a4c5c68"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Pennsylvania", "us_pa", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 42 },
                    { new Guid("01a2340d-0c00-737d-913c-a237d7504e6d"), new Guid("01a2340d-0c00-7256-b94d-80355bb3aa29"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Alabama", "us_al", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 1 },
                    { new Guid("01a2340d-0c00-7391-b5bd-ea8c90aecb3b"), new Guid("01a2340d-0c00-708a-931b-99a2e13e23ba"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Oregon", "us_or", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 41 },
                    { new Guid("01a2340d-0c00-73b7-a98f-531fc77b3a27"), new Guid("01a2340d-0c00-7821-9f04-c031511cc16e"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Tamaulipas", "mx_tam", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 28 },
                    { new Guid("01a2340d-0c00-73c3-876e-d9569f543c44"), new Guid("01a2340d-0c00-7c96-b5b9-456f4a16a849"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Morelos", "mx_mor", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 16 },
                    { new Guid("01a2340d-0c00-73da-abe8-1e229f92bf53"), new Guid("01a2340d-0c00-7d11-9051-2a18701b96a7"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Washington", "us_wa", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 54 },
                    { new Guid("01a2340d-0c00-73e7-9970-c9c069440a67"), new Guid("01a2340d-0c00-70df-9262-cee87c9557a9"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Guam", "us_gu", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 13 },
                    { new Guid("01a2340d-0c00-73ff-9b3e-b96b8d38d01e"), new Guid("01a2340d-0c00-7cb0-b1db-c0f77120ab01"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Mexico City", "mx_cmx", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 14 },
                    { new Guid("01a2340d-0c00-7421-81f9-30792f2804ba"), new Guid("01a2340d-0c00-75b9-a21c-88b9e1d8dcbe"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "New Jersey", "us_nj", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 33 },
                    { new Guid("01a2340d-0c00-74bd-97ef-ef1f18f506a7"), new Guid("01a2340d-0c00-711d-8960-6a6e91c0efbc"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Missouri", "us_mo", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 28 },
                    { new Guid("01a2340d-0c00-74c1-831e-68209bc5960e"), new Guid("01a2340d-0c00-7936-abe7-291967d2819e"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Baja California Sur", "mx_bcs", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 3 },
                    { new Guid("01a2340d-0c00-74ed-9ca0-8fe1b0c99b03"), new Guid("01a2340d-0c00-73f6-b05a-f15cd45d9d57"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Illinois", "us_il", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 16 },
                    { new Guid("01a2340d-0c00-750e-a9bd-e717028b3614"), new Guid("01a2340d-0c00-719a-9a82-5968d9192f3b"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Virginia", "us_va", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 53 },
                    { new Guid("01a2340d-0c00-7526-a19b-281eba12c5d5"), new Guid("01a2340d-0c00-7594-b01a-6d24dd6c169b"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Maryland", "us_md", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 23 },
                    { new Guid("01a2340d-0c00-7531-854c-40a440328489"), new Guid("01a2340d-0c00-728b-99e4-44850748c10e"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "British Columbia", "ca_bc", new Guid("01a2340d-0c00-7719-914d-c756b32e960d"), 2 },
                    { new Guid("01a2340d-0c00-7557-83eb-f1d5251850be"), new Guid("01a2340d-0c00-721b-beac-14f7d1172517"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Wyoming", "us_wy", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 57 },
                    { new Guid("01a2340d-0c00-7575-8e2b-53f4d72029a0"), new Guid("01a2340d-0c00-7820-86cc-4a0256e52d6a"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Sonora", "mx_son", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 25 },
                    { new Guid("01a2340d-0c00-75ef-8a99-e42cb168c181"), new Guid("01a2340d-0c00-78ab-b71f-7d0d4dd5b77d"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Puebla", "mx_pue", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 20 },
                    { new Guid("01a2340d-0c00-7600-b275-e71a57509e0c"), new Guid("01a2340d-0c00-7b94-9b85-de0c4e009b69"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Minnesota", "us_mn", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 26 },
                    { new Guid("01a2340d-0c00-7607-9dc6-a9b25df8b1cb"), new Guid("01a2340d-0c00-7c40-92e1-4e6ce2992f72"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "U.S. Virgin Islands", "us_vi", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 49 },
                    { new Guid("01a2340d-0c00-7619-9ee7-7892bcad2603"), new Guid("01a2340d-0c00-7301-90b3-873854b1b2a2"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "New Brunswick", "ca_nb", new Guid("01a2340d-0c00-7719-914d-c756b32e960d"), 4 },
                    { new Guid("01a2340d-0c00-7654-9771-ad1c8a5d9590"), new Guid("01a2340d-0c00-7455-9973-6249e8bf0129"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Saskatchewan", "ca_sk", new Guid("01a2340d-0c00-7719-914d-c756b32e960d"), 12 },
                    { new Guid("01a2340d-0c00-7675-9e27-d3effad263fe"), new Guid("01a2340d-0c00-7ea9-bed0-f95be95bb743"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "South Carolina", "us_sc", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 45 },
                    { new Guid("01a2340d-0c00-7681-a228-e9eba9fbb8d0"), new Guid("01a2340d-0c00-726f-953d-3f0b867d99db"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "South Dakota", "us_sd", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 46 },
                    { new Guid("01a2340d-0c00-76bf-9fa6-2ba5cae6decf"), new Guid("01a2340d-0c00-7383-bcd1-779f9d4e4053"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Florida", "us_fl", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 11 },
                    { new Guid("01a2340d-0c00-76c8-8eb0-b3ddd589e61f"), new Guid("01a2340d-0c00-77ce-b83f-1f8b95ae6375"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Connecticut", "us_ct", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 8 },
                    { new Guid("01a2340d-0c00-76e7-8033-d01f5addde5f"), new Guid("01a2340d-0c00-7274-9561-92d9233f5e33"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Tennessee", "us_tn", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 47 },
                    { new Guid("01a2340d-0c00-77d1-8a3d-acaf327fa13e"), new Guid("01a2340d-0c00-7a21-bc44-896b2e033629"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Chiapas", "mx_chp", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 5 },
                    { new Guid("01a2340d-0c00-77e7-ad86-e42b4431bc64"), new Guid("01a2340d-0c00-750b-94d2-a70bbada8c6f"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "California", "us_ca", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 6 },
                    { new Guid("01a2340d-0c00-77fa-98a8-d8a567e2d482"), new Guid("01a2340d-0c00-7ceb-a136-97025dd80e88"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Guerrero", "mx_gro", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 11 },
                    { new Guid("01a2340d-0c00-7809-ac7f-7ed9966555a0"), new Guid("01a2340d-0c00-78c7-ae3b-7c2f099f41d1"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Manitoba", "ca_mb", new Guid("01a2340d-0c00-7719-914d-c756b32e960d"), 3 },
                    { new Guid("01a2340d-0c00-7827-9113-4ba95c457ff1"), new Guid("01a2340d-0c00-71e1-ad3c-dacdd70d8853"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Hidalgo", "mx_hid", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 12 },
                    { new Guid("01a2340d-0c00-786d-9307-6055049d979e"), new Guid("01a2340d-0c00-7bb3-aae2-5868f376c7fd"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "New Hampshire", "us_nh", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 32 },
                    { new Guid("01a2340d-0c00-78c1-9e61-dc839bd6bd1b"), new Guid("01a2340d-0c00-7fe9-b200-a8e0c9835a28"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Kansas", "us_ks", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 19 },
                    { new Guid("01a2340d-0c00-78d1-b1ef-21245558ea7b"), new Guid("01a2340d-0c00-772e-9416-99378d33c803"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Zacatecas", "mx_zac", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 32 },
                    { new Guid("01a2340d-0c00-78ef-bc4b-13a228d68a0b"), new Guid("01a2340d-0c00-75af-bdc7-c96a278d0df0"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Nevada", "us_nv", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 31 },
                    { new Guid("01a2340d-0c00-78fd-956f-8895664df992"), new Guid("01a2340d-0c00-754d-b042-e1c977a2c74c"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Iowa", "us_ia", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 18 },
                    { new Guid("01a2340d-0c00-7955-9a14-7cc5c07ea9e0"), new Guid("01a2340d-0c00-77e5-967c-da28dfee6216"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Northern Mariana Islands", "us_mp", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 38 },
                    { new Guid("01a2340d-0c00-799b-b87f-ee34cb4a0ba7"), new Guid("01a2340d-0c00-76c5-a656-9d372db0e9f1"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Yucatán", "mx_yuc", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 31 },
                    { new Guid("01a2340d-0c00-79c2-9979-46a7b107fd2b"), new Guid("01a2340d-0c00-7f95-824b-574ec9e4e659"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "State of Mexico", "mx_mex", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 26 },
                    { new Guid("01a2340d-0c00-79c4-9808-bd7d05b9cea9"), new Guid("01a2340d-0c00-7ce3-9a59-61a7c487516b"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Nova Scotia", "ca_ns", new Guid("01a2340d-0c00-7719-914d-c756b32e960d"), 7 },
                    { new Guid("01a2340d-0c00-7a12-95e4-f67df30a410c"), new Guid("01a2340d-0c00-76d8-acfb-1bed0521b436"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Nebraska", "us_ne", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 30 },
                    { new Guid("01a2340d-0c00-7a2f-a2d3-b0487d2caf05"), new Guid("01a2340d-0c00-75a1-b54e-85f3d6adc90d"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "New Mexico", "us_nm", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 34 },
                    { new Guid("01a2340d-0c00-7a3f-aa0a-f9a962a7deb1"), new Guid("01a2340d-0c00-76f5-bdb4-4589f98aa4eb"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "North Carolina", "us_nc", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 36 },
                    { new Guid("01a2340d-0c00-7a58-b07d-a0ee25d9c6e0"), new Guid("01a2340d-0c00-7449-acda-f61390531163"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "San Luis Potosí", "mx_slp", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 23 },
                    { new Guid("01a2340d-0c00-7a5b-bab6-068c997289ee"), new Guid("01a2340d-0c00-7f83-846c-31c40aaf7183"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "New York", "us_ny", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 35 },
                    { new Guid("01a2340d-0c00-7afe-badd-6229c42e7ca2"), new Guid("01a2340d-0c00-7cae-b029-a5cd5569b5e4"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Michigan", "us_mi", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 25 },
                    { new Guid("01a2340d-0c00-7bab-850b-97669b7f16c0"), new Guid("01a2340d-0c00-781e-a87a-cf7d0cfe98f8"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Sinaloa", "mx_sin", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 24 },
                    { new Guid("01a2340d-0c00-7baf-9d11-31608e28c94e"), new Guid("01a2340d-0c00-7760-90d1-9d03c5dde75d"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Arizona", "us_az", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 4 },
                    { new Guid("01a2340d-0c00-7baf-a915-932aefb6994e"), new Guid("01a2340d-0c00-734d-981d-b2df301cbbaa"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Nunavut", "ca_nu", new Guid("01a2340d-0c00-7719-914d-c756b32e960d"), 8 },
                    { new Guid("01a2340d-0c00-7be6-ba4b-2ad519618f8e"), new Guid("01a2340d-0c00-7fde-bd8a-79c18ebe2cdc"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Puerto Rico", "us_pr", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 43 },
                    { new Guid("01a2340d-0c00-7c72-b849-ddddfbb38f03"), new Guid("01a2340d-0c00-7b22-b89b-bbe7d0b669cf"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Northwest Territories", "ca_nt", new Guid("01a2340d-0c00-7719-914d-c756b32e960d"), 6 },
                    { new Guid("01a2340d-0c00-7c8a-9da2-e5f35f3c176d"), new Guid("01a2340d-0c00-7bf8-a302-dbbf94f10910"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Texas", "us_tx", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 48 },
                    { new Guid("01a2340d-0c00-7c97-b56d-d5706c7f61e7"), new Guid("01a2340d-0c00-7a15-9a0f-e4502c982f4c"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Colima", "mx_col", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 8 },
                    { new Guid("01a2340d-0c00-7ccb-a0ee-f48da7c45200"), new Guid("01a2340d-0c00-77f6-94b0-43910967d17a"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Oaxaca", "mx_oax", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 19 },
                    { new Guid("01a2340d-0c00-7d0d-827f-d16d33268987"), new Guid("01a2340d-0c00-79ae-9e26-b7f32dc1f3d3"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Massachusetts", "us_ma", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 24 },
                    { new Guid("01a2340d-0c00-7d2c-8845-1a527ef99fa9"), new Guid("01a2340d-0c00-7ca6-9670-166f910cff81"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Nuevo León", "mx_nle", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 18 },
                    { new Guid("01a2340d-0c00-7d35-bb77-d5f2d7d9af1e"), new Guid("01a2340d-0c00-7e70-8d8b-eab190371b46"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Mississippi", "us_ms", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 27 },
                    { new Guid("01a2340d-0c00-7d3c-8d3f-9152bb05852a"), new Guid("01a2340d-0c00-76c2-90ee-eb2b5c14c075"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Prince Edward Island", "ca_pe", new Guid("01a2340d-0c00-7719-914d-c756b32e960d"), 10 },
                    { new Guid("01a2340d-0c00-7d43-8c3b-21b645b88775"), new Guid("01a2340d-0c00-77a6-bba0-4f0a052665a6"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Alaska", "us_ak", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 2 },
                    { new Guid("01a2340d-0c00-7d76-b101-76c51005a033"), new Guid("01a2340d-0c00-7b5f-96d0-983738788805"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Idaho", "us_id", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 15 },
                    { new Guid("01a2340d-0c00-7d77-884b-871fbba96ccb"), new Guid("01a2340d-0c00-7064-8423-42d624f4e0a7"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Jalisco", "mx_jal", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 13 },
                    { new Guid("01a2340d-0c00-7d86-8574-398abfdef040"), new Guid("01a2340d-0c00-7ea5-83cc-ba606ff9b908"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Arkansas", "us_ar", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 5 },
                    { new Guid("01a2340d-0c00-7d9b-ad6f-be2b383adcf4"), new Guid("01a2340d-0c00-7bdc-b0c3-f21fdeb29ac9"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Michoacán", "mx_mic", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 15 },
                    { new Guid("01a2340d-0c00-7dff-952f-3d3428425e1a"), new Guid("01a2340d-0c00-7416-a828-8f754a04f049"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Tlaxcala", "mx_tla", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 29 },
                    { new Guid("01a2340d-0c00-7e10-bfc8-6ceb6536e98e"), new Guid("01a2340d-0c00-792b-a337-fec55eb757a0"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Montana", "us_mt", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 29 },
                    { new Guid("01a2340d-0c00-7e1d-aaa0-fabb837c8669"), new Guid("01a2340d-0c00-79e4-8158-3c712e46157e"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Quintana Roo", "mx_roo", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 22 },
                    { new Guid("01a2340d-0c00-7e63-b955-d243fbdf6f08"), new Guid("01a2340d-0c00-72ec-9df1-c4a846a0f593"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Indiana", "us_in", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 17 },
                    { new Guid("01a2340d-0c00-7ebd-92ae-5cb39fefac35"), new Guid("01a2340d-0c00-71a7-ac39-2dfc1a29baea"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Ohio", "us_oh", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 39 },
                    { new Guid("01a2340d-0c00-7ec9-b3ed-99323ade95f9"), new Guid("01a2340d-0c00-7141-a823-b2b5e93d7db4"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Veracruz", "mx_ver", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 30 },
                    { new Guid("01a2340d-0c00-7eda-a239-ceb59c59da73"), new Guid("01a2340d-0c00-761c-a3aa-8cba4555c625"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Durango", "mx_dur", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 9 },
                    { new Guid("01a2340d-0c00-7edc-8aca-da54fc153684"), new Guid("01a2340d-0c00-7d43-847c-94123b1e1572"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Utah", "us_ut", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 51 },
                    { new Guid("01a2340d-0c00-7f15-a24e-641cb9042b6b"), new Guid("01a2340d-0c00-7e40-becc-0d6e7de72dbc"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Oklahoma", "us_ok", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 40 },
                    { new Guid("01a2340d-0c00-7f16-b420-7f4eb6881b1e"), new Guid("01a2340d-0c00-727a-baba-fed191fee477"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Nayarit", "mx_nay", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 17 },
                    { new Guid("01a2340d-0c00-7f45-a546-e3e40f71eb31"), new Guid("01a2340d-0c00-7976-87ed-d031f9d7239d"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Rhode Island", "us_ri", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 44 },
                    { new Guid("01a2340d-0c00-7f50-a19c-bbc8362ed937"), new Guid("01a2340d-0c00-7d7c-9a44-43e50d60597a"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "United States Minor Outlying Islands", "us_um", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 50 },
                    { new Guid("01a2340d-0c00-7f75-b700-383af2cf731b"), new Guid("01a2340d-0c00-74b7-99e0-2bea167f9489"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Colorado", "us_co", new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"), 7 },
                    { new Guid("01a2340d-0c00-7fe6-a39f-fabb43ad023d"), new Guid("01a2340d-0c00-7565-9d18-af90578e07ad"), null, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), true, new Guid("00000000-0000-0000-0000-000000000000"), new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), "Baja California", "mx_bcn", new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"), 2 }
                });

            migrationBuilder.InsertData(
                table: "reference_catalog_names",
                columns: new[] { "reference_catalog_name_id", "administrative_division_id", "catalog_type_key", "country_id", "date_format_preset_id", "geographic_region_id", "language_code", "localized_display_name", "number_format_preset_id", "supported_language_id", "time_zone_catalog_id" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-7011-9c12-215fd6bbcabb"), new Guid("01a2340d-0c00-79e4-8158-3c712e46157e"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Quintana Roo", null, null, null },
                    { new Guid("01a2340d-0c00-701f-86b8-2b47ff708492"), new Guid("01a2340d-0c00-7b22-b89b-bbe7d0b669cf"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Territoires du Nord-Ouest", null, null, null },
                    { new Guid("01a2340d-0c00-705b-9d98-98c59325f09f"), new Guid("01a2340d-0c00-728b-99e4-44850748c10e"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Colombie-Britannique", null, null, null },
                    { new Guid("01a2340d-0c00-7075-8ae8-6cbc15ab89b7"), new Guid("01a2340d-0c00-7274-9561-92d9233f5e33"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Tennessee", null, null, null },
                    { new Guid("01a2340d-0c00-7083-af0b-f99c1e1097eb"), new Guid("01a2340d-0c00-7fc8-abe2-19c39ade1676"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Alberta", null, null, null },
                    { new Guid("01a2340d-0c00-7087-a7ed-e7cfbe67a68f"), new Guid("01a2340d-0c00-7cb0-b1db-c0f77120ab01"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Ville de Mexico", null, null, null },
                    { new Guid("01a2340d-0c00-70dd-8674-fa97758d1728"), new Guid("01a2340d-0c00-726f-953d-3f0b867d99db"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "South Dakota", null, null, null },
                    { new Guid("01a2340d-0c00-70f3-ae4c-5c99c49c3bb0"), new Guid("01a2340d-0c00-799a-aa6b-f7d47ca390ea"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Coahuila", null, null, null },
                    { new Guid("01a2340d-0c00-70f4-970c-98aa45b1aa3d"), new Guid("01a2340d-0c00-7ea9-bed0-f95be95bb743"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Caroline du Sud", null, null, null },
                    { new Guid("01a2340d-0c00-70fa-ba98-415b07afdf74"), new Guid("01a2340d-0c00-72ec-9df1-c4a846a0f593"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Indiana", null, null, null },
                    { new Guid("01a2340d-0c00-7120-8399-2f34a577b37e"), new Guid("01a2340d-0c00-70df-9262-cee87c9557a9"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Guam", null, null, null },
                    { new Guid("01a2340d-0c00-7121-8c16-ef1a5bb1c770"), new Guid("01a2340d-0c00-7d7c-9a44-43e50d60597a"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "United States Minor Outlying Islands", null, null, null },
                    { new Guid("01a2340d-0c00-7122-be76-cbb90a262eb4"), new Guid("01a2340d-0c00-7121-81f4-e5247e4d4b1a"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Querétaro", null, null, null },
                    { new Guid("01a2340d-0c00-7130-b6c5-79a90b6f1bba"), new Guid("01a2340d-0c00-76f5-bdb4-4589f98aa4eb"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "North Carolina", null, null, null },
                    { new Guid("01a2340d-0c00-7142-ba2e-12f24f6fe493"), new Guid("01a2340d-0c00-7c40-92e1-4e6ce2992f72"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Îles Vierges des États-Unis", null, null, null },
                    { new Guid("01a2340d-0c00-714a-af46-19a798831a95"), new Guid("01a2340d-0c00-719a-9a82-5968d9192f3b"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Virginie", null, null, null },
                    { new Guid("01a2340d-0c00-715f-b9f5-b4f002b251f9"), new Guid("01a2340d-0c00-7d4c-86c4-c5387958b84d"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Tabasco", null, null, null },
                    { new Guid("01a2340d-0c00-7186-804f-186ef71f4719"), new Guid("01a2340d-0c00-7ea5-83cc-ba606ff9b908"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Arkansas", null, null, null },
                    { new Guid("01a2340d-0c00-7189-9dd8-b4a4283f4de6"), new Guid("01a2340d-0c00-77f6-94b0-43910967d17a"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Oaxaca", null, null, null },
                    { new Guid("01a2340d-0c00-718d-8f57-b8759af14c69"), new Guid("01a2340d-0c00-78f3-8e81-b74a2f87e7a1"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Guanajuato", null, null, null },
                    { new Guid("01a2340d-0c00-7193-8662-c6c960068a34"), new Guid("01a2340d-0c00-721b-beac-14f7d1172517"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Wyoming", null, null, null },
                    { new Guid("01a2340d-0c00-7195-b051-db2759b35665"), new Guid("01a2340d-0c00-7064-8423-42d624f4e0a7"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Jalisco", null, null, null },
                    { new Guid("01a2340d-0c00-71a3-84fa-1af967fdaf1b"), new Guid("01a2340d-0c00-7139-901f-2e06fa308dff"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Québec", null, null, null },
                    { new Guid("01a2340d-0c00-71bc-a986-dafb4726fe93"), new Guid("01a2340d-0c00-7f30-aebf-4892f49af3f0"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "West Virginia", null, null, null },
                    { new Guid("01a2340d-0c00-71c3-850b-43002fe51a16"), new Guid("01a2340d-0c00-74b7-99e0-2bea167f9489"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Colorado", null, null, null },
                    { new Guid("01a2340d-0c00-7209-bc0b-ae4ee9a45d3c"), new Guid("01a2340d-0c00-7ea5-83cc-ba606ff9b908"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Arkansas", null, null, null },
                    { new Guid("01a2340d-0c00-7210-a848-36436a4464e1"), new Guid("01a2340d-0c00-78f3-8e81-b74a2f87e7a1"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Guanajuato", null, null, null },
                    { new Guid("01a2340d-0c00-7224-baac-3dca1ad04f36"), new Guid("01a2340d-0c00-7d7c-9a44-43e50d60597a"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Îles mineures éloignées des États-Unis", null, null, null },
                    { new Guid("01a2340d-0c00-723d-aa59-abb68035ed31"), new Guid("01a2340d-0c00-7fed-bb5c-d803e8009cd7"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Louisiana", null, null, null },
                    { new Guid("01a2340d-0c00-724a-a381-47dc5641ccdd"), new Guid("01a2340d-0c00-7b94-9b85-de0c4e009b69"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Minnesota", null, null, null },
                    { new Guid("01a2340d-0c00-7255-878e-301e59e3c297"), new Guid("01a2340d-0c00-7b5f-96d0-983738788805"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Idaho", null, null, null },
                    { new Guid("01a2340d-0c00-7260-a2fc-057dae45bc24"), new Guid("01a2340d-0c00-7ceb-a136-97025dd80e88"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Guerrero", null, null, null },
                    { new Guid("01a2340d-0c00-727a-8b11-765f52ea9c2d"), new Guid("01a2340d-0c00-75b9-a21c-88b9e1d8dcbe"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "New Jersey", null, null, null },
                    { new Guid("01a2340d-0c00-72a0-bafc-92bd6bf508d6"), new Guid("01a2340d-0c00-7f95-824b-574ec9e4e659"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "State of Mexico", null, null, null },
                    { new Guid("01a2340d-0c00-72b3-8fac-864757d92761"), new Guid("01a2340d-0c00-711d-8960-6a6e91c0efbc"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Missouri", null, null, null },
                    { new Guid("01a2340d-0c00-72c0-bc1b-9e0e40012dc3"), new Guid("01a2340d-0c00-71e1-ad3c-dacdd70d8853"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Hidalgo", null, null, null },
                    { new Guid("01a2340d-0c00-72c4-bfe8-bc4bdc7eecfc"), new Guid("01a2340d-0c00-727a-baba-fed191fee477"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Nayarit", null, null, null },
                    { new Guid("01a2340d-0c00-72cc-ae0f-3a94c5fe5268"), new Guid("01a2340d-0c00-792b-a337-fec55eb757a0"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Montana", null, null, null },
                    { new Guid("01a2340d-0c00-72d1-9279-957cfa873fad"), new Guid("01a2340d-0c00-781e-a87a-cf7d0cfe98f8"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Sinaloa", null, null, null },
                    { new Guid("01a2340d-0c00-72ef-9fd7-8467807d3d4f"), new Guid("01a2340d-0c00-7301-90b3-873854b1b2a2"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "New Brunswick", null, null, null },
                    { new Guid("01a2340d-0c00-72f2-9af7-0da667deed1f"), new Guid("01a2340d-0c00-7ca6-9670-166f910cff81"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Nuevo León", null, null, null },
                    { new Guid("01a2340d-0c00-731e-bab8-af56d5b418d5"), new Guid("01a2340d-0c00-7cb0-b1db-c0f77120ab01"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Mexico City", null, null, null },
                    { new Guid("01a2340d-0c00-7330-b7c1-0d49fcf1c258"), new Guid("01a2340d-0c00-75b9-a21c-88b9e1d8dcbe"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "New Jersey", null, null, null },
                    { new Guid("01a2340d-0c00-7343-a6ae-7ecf479e2cd9"), new Guid("01a2340d-0c00-7bf8-a302-dbbf94f10910"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Texas", null, null, null },
                    { new Guid("01a2340d-0c00-734a-a882-d52fba36590d"), new Guid("01a2340d-0c00-74b7-99e0-2bea167f9489"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Colorado", null, null, null },
                    { new Guid("01a2340d-0c00-7359-b7c2-35a181603f67"), new Guid("01a2340d-0c00-7936-abe7-291967d2819e"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Basse-Californie du Sud", null, null, null },
                    { new Guid("01a2340d-0c00-7360-9c21-47bfdbac6b47"), new Guid("01a2340d-0c00-7565-9d18-af90578e07ad"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Baja California", null, null, null },
                    { new Guid("01a2340d-0c00-7360-a6ef-3936b035b7e4"), new Guid("01a2340d-0c00-7383-bcd1-779f9d4e4053"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Florida", null, null, null },
                    { new Guid("01a2340d-0c00-73b6-8b8d-5d83d98a6d94"), new Guid("01a2340d-0c00-7431-bd3e-8273339ad85d"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Delaware", null, null, null },
                    { new Guid("01a2340d-0c00-73d6-bd81-d8dbdd23600b"), new Guid("01a2340d-0c00-7d11-9051-2a18701b96a7"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Washington", null, null, null },
                    { new Guid("01a2340d-0c00-73eb-976e-c280c278d1f9"), new Guid("01a2340d-0c00-7274-9561-92d9233f5e33"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Tennessee", null, null, null },
                    { new Guid("01a2340d-0c00-73fd-9658-a86136b75cea"), new Guid("01a2340d-0c00-7e70-8d8b-eab190371b46"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Mississippi", null, null, null },
                    { new Guid("01a2340d-0c00-7448-ad97-b320d708f73f"), new Guid("01a2340d-0c00-7ceb-a136-97025dd80e88"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Guerrero", null, null, null },
                    { new Guid("01a2340d-0c00-747d-a110-ecd4cf49c307"), new Guid("01a2340d-0c00-7d11-9051-2a18701b96a7"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "État de Washington", null, null, null },
                    { new Guid("01a2340d-0c00-7481-848a-60f60a4a1887"), new Guid("01a2340d-0c00-780c-8aea-d9e2ea134c76"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Georgia", null, null, null },
                    { new Guid("01a2340d-0c00-74a0-9476-f5c44fc25d90"), new Guid("01a2340d-0c00-7416-a828-8f754a04f049"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Tlaxcala", null, null, null },
                    { new Guid("01a2340d-0c00-74c6-9256-733475333b89"), new Guid("01a2340d-0c00-7fc8-abe2-19c39ade1676"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Alberta", null, null, null },
                    { new Guid("01a2340d-0c00-74df-8301-57bc6f411962"), new Guid("01a2340d-0c00-76c5-a656-9d372db0e9f1"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Yucatán", null, null, null },
                    { new Guid("01a2340d-0c00-74ea-9351-6e4e5bd521c6"), new Guid("01a2340d-0c00-7045-8828-e0cc3a8a7a89"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Chihuahua", null, null, null },
                    { new Guid("01a2340d-0c00-7507-8562-04399d2aad30"), new Guid("01a2340d-0c00-7433-b31d-c0613574a882"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Hawaii", null, null, null },
                    { new Guid("01a2340d-0c00-7521-83c1-9d65ded1139b"), new Guid("01a2340d-0c00-754d-b042-e1c977a2c74c"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Iowa", null, null, null },
                    { new Guid("01a2340d-0c00-752b-890e-757d8702fd94"), new Guid("01a2340d-0c00-7f30-aebf-4892f49af3f0"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Virginie-Occidentale", null, null, null },
                    { new Guid("01a2340d-0c00-753e-904d-944fc6103680"), new Guid("01a2340d-0c00-7f95-824b-574ec9e4e659"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "État de Mexico", null, null, null },
                    { new Guid("01a2340d-0c00-754d-90e0-4086f5a857de"), new Guid("01a2340d-0c00-7e70-8d8b-eab190371b46"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Mississippi", null, null, null },
                    { new Guid("01a2340d-0c00-7581-87ea-4560e8fce7f7"), new Guid("01a2340d-0c00-7820-86cc-4a0256e52d6a"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Sonora", null, null, null },
                    { new Guid("01a2340d-0c00-7598-bfca-93ff0d2104c6"), new Guid("01a2340d-0c00-79e4-8158-3c712e46157e"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Quintana Roo", null, null, null },
                    { new Guid("01a2340d-0c00-75a0-aa3b-12939119c367"), new Guid("01a2340d-0c00-729e-a454-adad31301c62"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Campeche", null, null, null },
                    { new Guid("01a2340d-0c00-75c6-8df5-50a2a08d2cba"), new Guid("01a2340d-0c00-76f5-bdb4-4589f98aa4eb"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Caroline du Nord", null, null, null },
                    { new Guid("01a2340d-0c00-75dc-9620-b7ae53c6bc73"), new Guid("01a2340d-0c00-7f2d-8eb7-7643494ea6ba"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Maine", null, null, null },
                    { new Guid("01a2340d-0c00-75dc-96cb-89a908635400"), new Guid("01a2340d-0c00-7fed-bb5c-d803e8009cd7"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Louisiane", null, null, null },
                    { new Guid("01a2340d-0c00-75e6-a65f-527861ecfa8a"), new Guid("01a2340d-0c00-7821-9f04-c031511cc16e"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Tamaulipas", null, null, null },
                    { new Guid("01a2340d-0c00-75f4-bd13-4b1d378326d3"), new Guid("01a2340d-0c00-7820-86cc-4a0256e52d6a"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Sonora", null, null, null },
                    { new Guid("01a2340d-0c00-75f6-ba6a-51161551e3bc"), new Guid("01a2340d-0c00-7cae-b029-a5cd5569b5e4"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Michigan", null, null, null },
                    { new Guid("01a2340d-0c00-762b-98ab-eb95827f47d2"), new Guid("01a2340d-0c00-7d43-847c-94123b1e1572"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Utah", null, null, null },
                    { new Guid("01a2340d-0c00-7652-bb60-7e3ac90fd47e"), new Guid("01a2340d-0c00-702c-a5f4-0a50d0ac403c"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Dakota du Nord", null, null, null },
                    { new Guid("01a2340d-0c00-767c-a328-68a607e02453"), new Guid("01a2340d-0c00-711d-8960-6a6e91c0efbc"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Missouri", null, null, null },
                    { new Guid("01a2340d-0c00-768e-8799-c447a9ad4b69"), new Guid("01a2340d-0c00-7433-b31d-c0613574a882"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Hawaï", null, null, null },
                    { new Guid("01a2340d-0c00-769a-93eb-eefa215f4078"), new Guid("01a2340d-0c00-77a6-bba0-4f0a052665a6"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Alaska", null, null, null },
                    { new Guid("01a2340d-0c00-76c5-8d7e-f205802d3cbd"), new Guid("01a2340d-0c00-76c2-90ee-eb2b5c14c075"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Prince Edward Island", null, null, null },
                    { new Guid("01a2340d-0c00-76ed-920a-e11f5cfde420"), new Guid("01a2340d-0c00-726f-953d-3f0b867d99db"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Dakota du Sud", null, null, null },
                    { new Guid("01a2340d-0c00-76f5-bda6-4f325e331b9a"), new Guid("01a2340d-0c00-7594-b01a-6d24dd6c169b"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Maryland", null, null, null },
                    { new Guid("01a2340d-0c00-7723-a977-1691e2dca19f"), new Guid("01a2340d-0c00-734d-981d-b2df301cbbaa"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Nunavut", null, null, null },
                    { new Guid("01a2340d-0c00-7756-9ef7-f801bd7ff0b9"), new Guid("01a2340d-0c00-7c40-92e1-4e6ce2992f72"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "U.S. Virgin Islands", null, null, null },
                    { new Guid("01a2340d-0c00-7784-b867-62a15ea93303"), new Guid("01a2340d-0c00-7322-bb2f-277d5a4c5c68"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Pennsylvania", null, null, null },
                    { new Guid("01a2340d-0c00-77a5-bb6e-6c245d270760"), new Guid("01a2340d-0c00-7eb0-9ba6-d752f5c93eab"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Aguascalientes", null, null, null },
                    { new Guid("01a2340d-0c00-77b6-a11c-9c30218cdb88"), new Guid("01a2340d-0c00-7e40-becc-0d6e7de72dbc"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Oklahoma", null, null, null },
                    { new Guid("01a2340d-0c00-77bf-a2d9-b24fc004f560"), new Guid("01a2340d-0c00-7bdc-b0c3-f21fdeb29ac9"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Michoacán", null, null, null },
                    { new Guid("01a2340d-0c00-77c0-a27d-063fbc89a547"), new Guid("01a2340d-0c00-7249-beba-2f912e91f9e6"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Yukon", null, null, null },
                    { new Guid("01a2340d-0c00-77c6-ade3-45b72f96c73e"), new Guid("01a2340d-0c00-719a-9a82-5968d9192f3b"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Virginia", null, null, null },
                    { new Guid("01a2340d-0c00-77ce-bdc7-368ddb2d2d3a"), new Guid("01a2340d-0c00-71a7-ac39-2dfc1a29baea"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Ohio", null, null, null },
                    { new Guid("01a2340d-0c00-77d5-affb-e7d798da6094"), new Guid("01a2340d-0c00-7ca6-9670-166f910cff81"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Nuevo León", null, null, null },
                    { new Guid("01a2340d-0c00-7800-ab4e-a370b9d867a0"), new Guid("01a2340d-0c00-73f6-b05a-f15cd45d9d57"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Illinois", null, null, null },
                    { new Guid("01a2340d-0c00-780e-9b42-58e0ae765a16"), new Guid("01a2340d-0c00-7cae-b029-a5cd5569b5e4"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Michigan", null, null, null },
                    { new Guid("01a2340d-0c00-7822-869a-fb7c3a24efc0"), new Guid("01a2340d-0c00-708a-931b-99a2e13e23ba"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Oregon", null, null, null },
                    { new Guid("01a2340d-0c00-7837-ab9c-ce3fea302b30"), new Guid("01a2340d-0c00-7bdc-b0c3-f21fdeb29ac9"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Michoacán", null, null, null },
                    { new Guid("01a2340d-0c00-783e-8100-7f9ef81a05cd"), new Guid("01a2340d-0c00-7fe9-b200-a8e0c9835a28"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Kansas", null, null, null },
                    { new Guid("01a2340d-0c00-787f-a083-f1cac5047bfc"), new Guid("01a2340d-0c00-772e-9416-99378d33c803"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Zacatecas", null, null, null },
                    { new Guid("01a2340d-0c00-78ac-88c0-35d1655ac946"), new Guid("01a2340d-0c00-7c96-b5b9-456f4a16a849"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Morelos", null, null, null },
                    { new Guid("01a2340d-0c00-78b0-8619-6842f735124a"), new Guid("01a2340d-0c00-728b-99e4-44850748c10e"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "British Columbia", null, null, null },
                    { new Guid("01a2340d-0c00-78b9-9407-fa2b1291f957"), new Guid("01a2340d-0c00-77e5-967c-da28dfee6216"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Northern Mariana Islands", null, null, null },
                    { new Guid("01a2340d-0c00-78cf-96b6-0613946c26d0"), new Guid("01a2340d-0c00-7c96-b5b9-456f4a16a849"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Morelos", null, null, null },
                    { new Guid("01a2340d-0c00-78d8-bf03-e0a371c772f5"), new Guid("01a2340d-0c00-799a-aa6b-f7d47ca390ea"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Coahuila", null, null, null },
                    { new Guid("01a2340d-0c00-7905-9f5f-ab3c8da86c47"), new Guid("01a2340d-0c00-7689-a58e-a323b1037904"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "District of Columbia", null, null, null },
                    { new Guid("01a2340d-0c00-7908-88fa-907450be6d7a"), new Guid("01a2340d-0c00-7121-81f4-e5247e4d4b1a"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Querétaro", null, null, null },
                    { new Guid("01a2340d-0c00-7913-a56d-3be4fe0fb9ec"), new Guid("01a2340d-0c00-772e-9416-99378d33c803"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Zacatecas", null, null, null },
                    { new Guid("01a2340d-0c00-791b-a91d-164f3e7568c9"), new Guid("01a2340d-0c00-7322-bb2f-277d5a4c5c68"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Pennsylvanie", null, null, null },
                    { new Guid("01a2340d-0c00-791c-af64-1c2a75044b0b"), new Guid("01a2340d-0c00-7bf8-a302-dbbf94f10910"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Texas", null, null, null },
                    { new Guid("01a2340d-0c00-792e-8587-ad0f8a4fb183"), new Guid("01a2340d-0c00-7249-beba-2f912e91f9e6"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Yukon", null, null, null },
                    { new Guid("01a2340d-0c00-7938-b068-8db079026689"), new Guid("01a2340d-0c00-79ae-9e26-b7f32dc1f3d3"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Massachusetts", null, null, null },
                    { new Guid("01a2340d-0c00-7940-8439-3a226e235fba"), new Guid("01a2340d-0c00-7b94-9b85-de0c4e009b69"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Minnesota", null, null, null },
                    { new Guid("01a2340d-0c00-7950-9363-ac8eca6b91a9"), new Guid("01a2340d-0c00-7f2d-8eb7-7643494ea6ba"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Maine", null, null, null },
                    { new Guid("01a2340d-0c00-7983-9bd7-e9dae09cfc07"), new Guid("01a2340d-0c00-7449-acda-f61390531163"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "San Luis Potosí", null, null, null },
                    { new Guid("01a2340d-0c00-798e-b8e0-b0cba24287bc"), new Guid("01a2340d-0c00-750b-94d2-a70bbada8c6f"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Californie", null, null, null },
                    { new Guid("01a2340d-0c00-79dc-9031-12c17b8695db"), new Guid("01a2340d-0c00-75af-bdc7-c96a278d0df0"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Nevada", null, null, null },
                    { new Guid("01a2340d-0c00-79e9-8271-be05f46d2849"), new Guid("01a2340d-0c00-77ce-b83f-1f8b95ae6375"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Connecticut", null, null, null },
                    { new Guid("01a2340d-0c00-7a07-a158-31eb2fbdcb78"), new Guid("01a2340d-0c00-7976-87ed-d031f9d7239d"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Rhode Island", null, null, null },
                    { new Guid("01a2340d-0c00-7a0c-a1ac-6f84ec99600a"), new Guid("01a2340d-0c00-7689-a58e-a323b1037904"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "District de Columbia", null, null, null },
                    { new Guid("01a2340d-0c00-7a14-aaa7-054944f638c0"), new Guid("01a2340d-0c00-7fde-bd8a-79c18ebe2cdc"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Porto Rico", null, null, null },
                    { new Guid("01a2340d-0c00-7a39-b2de-d811fe2e5bcc"), new Guid("01a2340d-0c00-7f83-846c-31c40aaf7183"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "New York", null, null, null },
                    { new Guid("01a2340d-0c00-7a49-930c-4e59515ba5a0"), new Guid("01a2340d-0c00-727a-baba-fed191fee477"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Nayarit", null, null, null },
                    { new Guid("01a2340d-0c00-7a4f-8ec5-0800e9021b5e"), new Guid("01a2340d-0c00-7455-9973-6249e8bf0129"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Saskatchewan", null, null, null },
                    { new Guid("01a2340d-0c00-7a55-9065-a4094dcf4cfa"), new Guid("01a2340d-0c00-7fde-bd8a-79c18ebe2cdc"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Puerto Rico", null, null, null },
                    { new Guid("01a2340d-0c00-7a5a-a7fa-736681974f01"), new Guid("01a2340d-0c00-754d-b042-e1c977a2c74c"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Iowa", null, null, null },
                    { new Guid("01a2340d-0c00-7a6b-995f-9e5eaeb97eed"), new Guid("01a2340d-0c00-7d13-a6c4-1d2b6112eaee"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Kentucky", null, null, null },
                    { new Guid("01a2340d-0c00-7aa4-adff-d24f41dbc04e"), new Guid("01a2340d-0c00-76c2-90ee-eb2b5c14c075"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Île-du-Prince-Édouard", null, null, null },
                    { new Guid("01a2340d-0c00-7ab1-ae79-24b9cc2b6d04"), new Guid("01a2340d-0c00-78ab-b71f-7d0d4dd5b77d"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Puebla", null, null, null },
                    { new Guid("01a2340d-0c00-7ac7-8b25-06ed28bbf812"), new Guid("01a2340d-0c00-7ce3-9a59-61a7c487516b"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Nouvelle-Écosse", null, null, null },
                    { new Guid("01a2340d-0c00-7ae1-b46b-73a76e433727"), new Guid("01a2340d-0c00-77a6-bba0-4f0a052665a6"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Alaska", null, null, null },
                    { new Guid("01a2340d-0c00-7ae4-a8dd-285a0def6619"), new Guid("01a2340d-0c00-7449-acda-f61390531163"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "San Luis Potosí", null, null, null },
                    { new Guid("01a2340d-0c00-7ae6-ac4c-9ce485bee226"), new Guid("01a2340d-0c00-7976-87ed-d031f9d7239d"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Rhode Island", null, null, null },
                    { new Guid("01a2340d-0c00-7aee-9b0f-66f5492d6070"), new Guid("01a2340d-0c00-7256-b94d-80355bb3aa29"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Alabama", null, null, null },
                    { new Guid("01a2340d-0c00-7af6-bb63-e00b79541e74"), new Guid("01a2340d-0c00-7936-abe7-291967d2819e"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Baja California Sur", null, null, null },
                    { new Guid("01a2340d-0c00-7af9-ae1b-cab243408bf1"), new Guid("01a2340d-0c00-729e-a454-adad31301c62"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Campeche", null, null, null },
                    { new Guid("01a2340d-0c00-7b16-b290-fa4e29513c6f"), new Guid("01a2340d-0c00-73f6-b05a-f15cd45d9d57"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Illinois", null, null, null },
                    { new Guid("01a2340d-0c00-7b1a-850d-555e21838161"), new Guid("01a2340d-0c00-734d-981d-b2df301cbbaa"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Nunavut", null, null, null },
                    { new Guid("01a2340d-0c00-7b2b-b13c-6267a9ebe355"), new Guid("01a2340d-0c00-7e40-becc-0d6e7de72dbc"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Oklahoma", null, null, null },
                    { new Guid("01a2340d-0c00-7b38-8507-f3934c515a8f"), new Guid("01a2340d-0c00-70ab-a9b3-ecc6da7e02df"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Wisconsin", null, null, null },
                    { new Guid("01a2340d-0c00-7b44-8832-66a36b8e02c8"), new Guid("01a2340d-0c00-7b22-b89b-bbe7d0b669cf"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Northwest Territories", null, null, null },
                    { new Guid("01a2340d-0c00-7b58-b05d-496b4ab9e816"), new Guid("01a2340d-0c00-77f6-94b0-43910967d17a"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Oaxaca", null, null, null },
                    { new Guid("01a2340d-0c00-7b5a-8d3b-08e083ad2852"), new Guid("01a2340d-0c00-753e-886d-9c0659531cc1"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Vermont", null, null, null },
                    { new Guid("01a2340d-0c00-7b7b-a2ff-5309c573fd4f"), new Guid("01a2340d-0c00-77ce-b83f-1f8b95ae6375"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Connecticut", null, null, null },
                    { new Guid("01a2340d-0c00-7b89-a218-c2c0ca833dc2"), new Guid("01a2340d-0c00-70ab-a9b3-ecc6da7e02df"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Wisconsin", null, null, null },
                    { new Guid("01a2340d-0c00-7b8c-889c-85d026fd1730"), new Guid("01a2340d-0c00-7455-9973-6249e8bf0129"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Saskatchewan", null, null, null },
                    { new Guid("01a2340d-0c00-7b8f-a5c1-85835cd3a096"), new Guid("01a2340d-0c00-7760-90d1-9d03c5dde75d"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Arizona", null, null, null },
                    { new Guid("01a2340d-0c00-7b97-843a-96d2ea391b4d"), new Guid("01a2340d-0c00-72ec-9df1-c4a846a0f593"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Indiana", null, null, null },
                    { new Guid("01a2340d-0c00-7b9b-85c8-184535adb948"), new Guid("01a2340d-0c00-7389-89dd-efe6dddfde7c"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Ontario", null, null, null },
                    { new Guid("01a2340d-0c00-7bc4-99ff-96c4494aff4c"), new Guid("01a2340d-0c00-7064-8423-42d624f4e0a7"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Jalisco", null, null, null },
                    { new Guid("01a2340d-0c00-7bf9-8506-c7860f073973"), new Guid("01a2340d-0c00-7301-90b3-873854b1b2a2"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Nouveau-Brunswick", null, null, null },
                    { new Guid("01a2340d-0c00-7c2e-b692-e9d02de7d498"), new Guid("01a2340d-0c00-7760-90d1-9d03c5dde75d"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Arizona", null, null, null },
                    { new Guid("01a2340d-0c00-7c44-bff3-a498599ceb3b"), new Guid("01a2340d-0c00-761c-a3aa-8cba4555c625"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Durango", null, null, null },
                    { new Guid("01a2340d-0c00-7c7c-b326-e88e986cf944"), new Guid("01a2340d-0c00-7389-89dd-efe6dddfde7c"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Ontario", null, null, null },
                    { new Guid("01a2340d-0c00-7c88-a5bd-cfcffd7221eb"), new Guid("01a2340d-0c00-721b-beac-14f7d1172517"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Wyoming", null, null, null },
                    { new Guid("01a2340d-0c00-7c89-a1a8-29e53df2e8b8"), new Guid("01a2340d-0c00-78c7-ae3b-7c2f099f41d1"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Manitoba", null, null, null },
                    { new Guid("01a2340d-0c00-7ca9-842e-e0841353a8bf"), new Guid("01a2340d-0c00-750b-94d2-a70bbada8c6f"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "California", null, null, null },
                    { new Guid("01a2340d-0c00-7cb6-aba5-9a18c1ade2ec"), new Guid("01a2340d-0c00-708a-931b-99a2e13e23ba"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Oregon", null, null, null },
                    { new Guid("01a2340d-0c00-7ccd-b31f-e9c04897d269"), new Guid("01a2340d-0c00-753e-886d-9c0659531cc1"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Vermont", null, null, null },
                    { new Guid("01a2340d-0c00-7cd6-bb11-343e95595728"), new Guid("01a2340d-0c00-74a4-a809-385fad636420"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Terre-Neuve-et-Labrador", null, null, null },
                    { new Guid("01a2340d-0c00-7ce5-a917-d76d5b01aba5"), new Guid("01a2340d-0c00-78c7-ae3b-7c2f099f41d1"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Manitoba", null, null, null },
                    { new Guid("01a2340d-0c00-7cf2-a6b5-9dc3c84eae23"), new Guid("01a2340d-0c00-7431-bd3e-8273339ad85d"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Delaware", null, null, null },
                    { new Guid("01a2340d-0c00-7d0e-b705-e62a153b2dbb"), new Guid("01a2340d-0c00-7fe9-b200-a8e0c9835a28"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Kansas", null, null, null },
                    { new Guid("01a2340d-0c00-7d10-a8d9-ecc91afe2513"), new Guid("01a2340d-0c00-7b5f-96d0-983738788805"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Idaho", null, null, null },
                    { new Guid("01a2340d-0c00-7d15-a544-91c48515fc2d"), new Guid("01a2340d-0c00-7139-901f-2e06fa308dff"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Quebec", null, null, null },
                    { new Guid("01a2340d-0c00-7d23-b137-1f350430c5c4"), new Guid("01a2340d-0c00-77e5-967c-da28dfee6216"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Îles Mariannes du Nord", null, null, null },
                    { new Guid("01a2340d-0c00-7d3a-9158-0fc2b2a75e14"), new Guid("01a2340d-0c00-780c-8aea-d9e2ea134c76"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Géorgie", null, null, null },
                    { new Guid("01a2340d-0c00-7d41-813d-467bd02ed92a"), new Guid("01a2340d-0c00-7565-9d18-af90578e07ad"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Basse-Californie", null, null, null },
                    { new Guid("01a2340d-0c00-7d4d-83a9-6ac3c1c77191"), new Guid("01a2340d-0c00-75af-bdc7-c96a278d0df0"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Nevada", null, null, null },
                    { new Guid("01a2340d-0c00-7d4e-a963-fffb8f7e9390"), new Guid("01a2340d-0c00-76c5-a656-9d372db0e9f1"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Yucatán", null, null, null },
                    { new Guid("01a2340d-0c00-7d6c-9068-569ddf6f7c27"), new Guid("01a2340d-0c00-7d43-847c-94123b1e1572"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Utah", null, null, null },
                    { new Guid("01a2340d-0c00-7d7a-958e-ccb9bc88ae87"), new Guid("01a2340d-0c00-76d8-acfb-1bed0521b436"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Nebraska", null, null, null },
                    { new Guid("01a2340d-0c00-7da7-ba1c-8ba63a4765ca"), new Guid("01a2340d-0c00-7a21-bc44-896b2e033629"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Chiapas", null, null, null },
                    { new Guid("01a2340d-0c00-7dab-be4a-92f8819ef6ec"), new Guid("01a2340d-0c00-71e1-ad3c-dacdd70d8853"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Hidalgo", null, null, null },
                    { new Guid("01a2340d-0c00-7dac-abbb-ead391be362c"), new Guid("01a2340d-0c00-781e-a87a-cf7d0cfe98f8"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Sinaloa", null, null, null },
                    { new Guid("01a2340d-0c00-7db4-8034-275fa9b7ebea"), new Guid("01a2340d-0c00-74a4-a809-385fad636420"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Newfoundland and Labrador", null, null, null },
                    { new Guid("01a2340d-0c00-7dba-9bee-30c9f59a13d0"), new Guid("01a2340d-0c00-7141-a823-b2b5e93d7db4"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Veracruz", null, null, null },
                    { new Guid("01a2340d-0c00-7dc0-99c4-a3ef106ead95"), new Guid("01a2340d-0c00-71a7-ac39-2dfc1a29baea"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Ohio", null, null, null },
                    { new Guid("01a2340d-0c00-7dc4-8610-f0bb80ca4cef"), new Guid("01a2340d-0c00-7bb3-aae2-5868f376c7fd"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "New Hampshire", null, null, null },
                    { new Guid("01a2340d-0c00-7dcb-afbd-dce9cbf03b39"), new Guid("01a2340d-0c00-7ce3-9a59-61a7c487516b"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Nova Scotia", null, null, null },
                    { new Guid("01a2340d-0c00-7ddb-95ee-72ff36ca9165"), new Guid("01a2340d-0c00-7f83-846c-31c40aaf7183"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "New York", null, null, null },
                    { new Guid("01a2340d-0c00-7ddb-af58-fabd95bcb059"), new Guid("01a2340d-0c00-739e-9d9c-e38c7d6230db"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Samoa américaines", null, null, null },
                    { new Guid("01a2340d-0c00-7dde-82e7-88108b0705ea"), new Guid("01a2340d-0c00-7d13-a6c4-1d2b6112eaee"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Kentucky", null, null, null },
                    { new Guid("01a2340d-0c00-7df8-80fc-8efdc39fe9ea"), new Guid("01a2340d-0c00-7416-a828-8f754a04f049"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Tlaxcala", null, null, null },
                    { new Guid("01a2340d-0c00-7dff-b863-9150ac4c341b"), new Guid("01a2340d-0c00-7ea9-bed0-f95be95bb743"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "South Carolina", null, null, null },
                    { new Guid("01a2340d-0c00-7e06-8856-a4f31b56a3b8"), new Guid("01a2340d-0c00-7821-9f04-c031511cc16e"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Tamaulipas", null, null, null },
                    { new Guid("01a2340d-0c00-7e07-a122-02ed637b3587"), new Guid("01a2340d-0c00-75a1-b54e-85f3d6adc90d"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Nouveau-Mexique", null, null, null },
                    { new Guid("01a2340d-0c00-7e14-8657-aee1eb975df1"), new Guid("01a2340d-0c00-7141-a823-b2b5e93d7db4"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Veracruz", null, null, null },
                    { new Guid("01a2340d-0c00-7e33-97f4-9ce3347c4dfb"), new Guid("01a2340d-0c00-75a1-b54e-85f3d6adc90d"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "New Mexico", null, null, null },
                    { new Guid("01a2340d-0c00-7e3f-8f94-7b9a0861f470"), new Guid("01a2340d-0c00-79ae-9e26-b7f32dc1f3d3"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Massachusetts", null, null, null },
                    { new Guid("01a2340d-0c00-7e46-8b39-22cb894f1160"), new Guid("01a2340d-0c00-7383-bcd1-779f9d4e4053"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Floride", null, null, null },
                    { new Guid("01a2340d-0c00-7e50-a7d8-210f78f4304b"), new Guid("01a2340d-0c00-7eb0-9ba6-d752f5c93eab"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Aguascalientes", null, null, null },
                    { new Guid("01a2340d-0c00-7e69-8065-a2954bdea7a6"), new Guid("01a2340d-0c00-7d4c-86c4-c5387958b84d"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Tabasco", null, null, null },
                    { new Guid("01a2340d-0c00-7e8e-8cd6-7de4b8abe750"), new Guid("01a2340d-0c00-792b-a337-fec55eb757a0"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Montana", null, null, null },
                    { new Guid("01a2340d-0c00-7eb5-bbbf-432306c1f35d"), new Guid("01a2340d-0c00-70df-9262-cee87c9557a9"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Guam", null, null, null },
                    { new Guid("01a2340d-0c00-7ebf-a277-475ef2a4cadf"), new Guid("01a2340d-0c00-761c-a3aa-8cba4555c625"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Durango", null, null, null },
                    { new Guid("01a2340d-0c00-7ee4-9eec-de9f47a73f41"), new Guid("01a2340d-0c00-7a15-9a0f-e4502c982f4c"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Colima", null, null, null },
                    { new Guid("01a2340d-0c00-7ee5-b4e8-1b034d3045fd"), new Guid("01a2340d-0c00-7a21-bc44-896b2e033629"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Chiapas", null, null, null },
                    { new Guid("01a2340d-0c00-7ef1-82fd-05d58325df1c"), new Guid("01a2340d-0c00-739e-9d9c-e38c7d6230db"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "American Samoa", null, null, null },
                    { new Guid("01a2340d-0c00-7f6b-98eb-dba23832cc1b"), new Guid("01a2340d-0c00-78ab-b71f-7d0d4dd5b77d"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Puebla", null, null, null },
                    { new Guid("01a2340d-0c00-7f7f-ab61-6d3d0c340f14"), new Guid("01a2340d-0c00-76d8-acfb-1bed0521b436"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Nebraska", null, null, null },
                    { new Guid("01a2340d-0c00-7f81-8311-5e62dc63df5f"), new Guid("01a2340d-0c00-7a15-9a0f-e4502c982f4c"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Colima", null, null, null },
                    { new Guid("01a2340d-0c00-7fa0-a76b-c06a5a424352"), new Guid("01a2340d-0c00-702c-a5f4-0a50d0ac403c"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "North Dakota", null, null, null },
                    { new Guid("01a2340d-0c00-7fb9-9116-af1dde2057f8"), new Guid("01a2340d-0c00-7045-8828-e0cc3a8a7a89"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Chihuahua", null, null, null },
                    { new Guid("01a2340d-0c00-7ff4-abc6-8e1e33eca95e"), new Guid("01a2340d-0c00-7594-b01a-6d24dd6c169b"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "Maryland", null, null, null },
                    { new Guid("01a2340d-0c00-7ffa-89ac-2e200518e79d"), new Guid("01a2340d-0c00-7bb3-aae2-5868f376c7fd"), "ADMINISTRATIVE_DIVISION", null, null, null, "en", "New Hampshire", null, null, null },
                    { new Guid("01a2340d-0c00-7ffd-93a3-627f9b00dbdb"), new Guid("01a2340d-0c00-7256-b94d-80355bb3aa29"), "ADMINISTRATIVE_DIVISION", null, null, null, "fr", "Alabama", null, null, null }
                });

            migrationBuilder.InsertData(
                table: "list_option_dependencies",
                columns: new[] { "list_option_dependency_id", "child_option_list_item_id", "created_by_user_id", "created_on", "dependency_revision", "dependency_sort_order", "parent_option_list_item_id", "retired_by_organization_catalog_change_id", "row_version_resolved_on", "row_version_state_name", "staged_by_organization_catalog_change_id", "tenant_id" },
                values: new object[,]
                {
                    { new Guid("01a2340d-0c00-7045-ad04-d4f9620112e0"), new Guid("01a2340d-0c00-7d2c-8845-1a527ef99fa9"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 18, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7063-93ed-3326fd9b5b63"), new Guid("01a2340d-0c00-7675-9e27-d3effad263fe"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 45, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7075-8108-88bac0a9a8fb"), new Guid("01a2340d-0c00-7f16-b420-7f4eb6881b1e"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 17, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-70aa-9994-a00d8af0d249"), new Guid("01a2340d-0c00-7421-81f9-30792f2804ba"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 33, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-70ce-80f7-f43163a38a8a"), new Guid("01a2340d-0c00-7557-83eb-f1d5251850be"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 57, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-70dd-a6bd-1ab01adb3b77"), new Guid("01a2340d-0c00-7dff-952f-3d3428425e1a"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 29, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-712f-b8b0-a5408705f092"), new Guid("01a2340d-0c00-7c97-b56d-d5706c7f61e7"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 8, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7135-b2f6-6aaca2358f82"), new Guid("01a2340d-0c00-7c8a-9da2-e5f35f3c176d"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 48, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-71a6-beb8-518d2cabbe0d"), new Guid("01a2340d-0c00-77e7-ad86-e42b4431bc64"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 6, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-71bd-b5ee-95310b5be237"), new Guid("01a2340d-0c00-7251-b78a-98661580107a"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 10, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-71d2-9fb8-1d68c8ed9e2f"), new Guid("01a2340d-0c00-71ff-a8bf-af7dc7cf7df2"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 10, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-71de-b2a7-31142483dfc2"), new Guid("01a2340d-0c00-7f75-b700-383af2cf731b"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 7, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7202-93dd-18831848b270"), new Guid("01a2340d-0c00-70fa-96f1-1deb4f0434df"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 9, new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7218-b235-a54a588b5668"), new Guid("01a2340d-0c00-7f50-a19c-bbc8362ed937"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 50, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-721c-8d6c-0596ce7c7e32"), new Guid("01a2340d-0c00-7baf-9d11-31608e28c94e"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 4, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7247-ae9d-b9fbc8c3acb3"), new Guid("01a2340d-0c00-73e7-9970-c9c069440a67"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 13, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7250-9216-f2f81093366d"), new Guid("01a2340d-0c00-737d-913c-a237d7504e6d"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 1, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-72ae-8cd6-16620b785ac7"), new Guid("01a2340d-0c00-7600-b275-e71a57509e0c"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 26, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-72b2-b693-048e0fe23999"), new Guid("01a2340d-0c00-72b4-97ed-006ab91e5556"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 7, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-72f2-af6b-00352effb15f"), new Guid("01a2340d-0c00-7239-be0e-57a2e5471abb"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 52, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-731f-abb0-b59230dd5556"), new Guid("01a2340d-0c00-711c-98f8-13acd7c21150"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 55, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7325-b6cd-0b957a4925b1"), new Guid("01a2340d-0c00-7f45-a546-e3e40f71eb31"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 44, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7349-9652-9cf64df425cd"), new Guid("01a2340d-0c00-7ec9-b3ed-99323ade95f9"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 30, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-73de-bb56-fc06d99bd0c4"), new Guid("01a2340d-0c00-73b7-a98f-531fc77b3a27"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 28, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-73e5-b87b-baf957466229"), new Guid("01a2340d-0c00-7e63-b955-d243fbdf6f08"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 17, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7445-9215-c6d9ce4d9025"), new Guid("01a2340d-0c00-74bd-97ef-ef1f18f506a7"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 28, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7445-b631-2017d24590f0"), new Guid("01a2340d-0c00-77d1-8a3d-acaf327fa13e"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 5, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-74c1-a23b-1e6a07e37700"), new Guid("01a2340d-0c00-7531-854c-40a440328489"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 2, new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-74c6-81b8-f7a58a6ecbf8"), new Guid("01a2340d-0c00-73c3-876e-d9569f543c44"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 16, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-74ee-9dfe-27752ab2473e"), new Guid("01a2340d-0c00-7354-a477-608821f0f4b4"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 42, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7528-bf45-839cdcdeb2ad"), new Guid("01a2340d-0c00-7a2f-a2d3-b0487d2caf05"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 34, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7531-a15e-ff18732451f4"), new Guid("01a2340d-0c00-70a6-995b-e51959c51615"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 21, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7565-8ac1-72c6623d7806"), new Guid("01a2340d-0c00-711e-a952-ab2f519fc9a7"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 6, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-75a6-9bd1-30886ead0a5b"), new Guid("01a2340d-0c00-78d1-b1ef-21245558ea7b"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 32, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-75b9-b0ae-f075ad71b308"), new Guid("01a2340d-0c00-7955-9a14-7cc5c07ea9e0"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 38, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-75ec-8aa2-4176e3e34cb4"), new Guid("01a2340d-0c00-7d76-b101-76c51005a033"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 15, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-75fb-b3c2-6916f4a84e92"), new Guid("01a2340d-0c00-702d-b4a9-272258918f53"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 20, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7621-8ee7-3e3103e04844"), new Guid("01a2340d-0c00-7a5b-bab6-068c997289ee"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 35, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7654-a7d6-54101255f570"), new Guid("01a2340d-0c00-7d9b-ad6f-be2b383adcf4"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 15, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7671-95d3-5605a29e6f22"), new Guid("01a2340d-0c00-7191-8447-6c72d95f95bf"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 11, new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7679-bd00-1b0bdd53e137"), new Guid("01a2340d-0c00-7baf-a915-932aefb6994e"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 8, new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-769f-bfc7-449d80c28989"), new Guid("01a2340d-0c00-7104-a5c1-7dbedddc9d72"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 1, new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-76f2-91fa-400b092a9a8e"), new Guid("01a2340d-0c00-7bab-850b-97669b7f16c0"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 24, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7728-a83c-bc2989d173f4"), new Guid("01a2340d-0c00-78c1-9e61-dc839bd6bd1b"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 19, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7781-ab8d-92befd683ea1"), new Guid("01a2340d-0c00-7a3f-aa0a-f9a962a7deb1"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 36, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7793-ae06-aa6b71ec3b96"), new Guid("01a2340d-0c00-72d0-ad01-5182723e8c36"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 21, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-77bd-9dbf-47661816aa7b"), new Guid("01a2340d-0c00-711d-aa34-88b0daac6e92"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 3, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-77d3-ae25-671a8e76f49c"), new Guid("01a2340d-0c00-7d0d-827f-d16d33268987"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 24, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-77d3-b2ba-927642f80346"), new Guid("01a2340d-0c00-7575-8e2b-53f4d72029a0"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 25, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-77ed-8047-e7ea16fae9bd"), new Guid("01a2340d-0c00-71f6-bdfc-ff1b851ece62"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 5, new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7821-a695-3964962ab08a"), new Guid("01a2340d-0c00-7d43-8c3b-21b645b88775"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 2, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7840-a237-016e0348f241"), new Guid("01a2340d-0c00-799b-b87f-ee34cb4a0ba7"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 31, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7856-b3ad-7f4b7a56e34d"), new Guid("01a2340d-0c00-70fb-9513-7f0d335d5805"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 12, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-786d-a411-c82c90ef4003"), new Guid("01a2340d-0c00-7afe-badd-6229c42e7ca2"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 25, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7871-9bd9-b0c3e63022c4"), new Guid("01a2340d-0c00-7654-9771-ad1c8a5d9590"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 12, new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-78ab-a50b-1acee6a377f4"), new Guid("01a2340d-0c00-74c1-831e-68209bc5960e"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 3, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-78c5-bcf9-073700b4bec4"), new Guid("01a2340d-0c00-77fa-98a8-d8a567e2d482"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 11, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-78d4-ba5d-6e504b9f1c8d"), new Guid("01a2340d-0c00-71e0-9332-6d6dbf7d668a"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 14, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-78d9-b1f3-69b0cc3c2a47"), new Guid("01a2340d-0c00-79c4-9808-bd7d05b9cea9"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 7, new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-78e8-9ee1-87a0bd1b3810"), new Guid("01a2340d-0c00-7c72-b849-ddddfbb38f03"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 6, new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-78f2-896d-b8a5e69a6b9d"), new Guid("01a2340d-0c00-71f5-875a-88134a9f818d"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 4, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-78fd-946a-39b7285fe07e"), new Guid("01a2340d-0c00-7ccb-a0ee-f48da7c45200"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 19, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7955-a2e5-665d22e0137f"), new Guid("01a2340d-0c00-7827-9113-4ba95c457ff1"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 12, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7965-b3a5-1910bd5f17aa"), new Guid("01a2340d-0c00-76e7-8033-d01f5addde5f"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 47, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-797a-9151-5a1c62b6d148"), new Guid("01a2340d-0c00-71e0-9417-3726e17408cd"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 56, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7984-8a6b-8de1c4b91c15"), new Guid("01a2340d-0c00-7607-9dc6-a9b25df8b1cb"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 49, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7a40-b3d7-5558dee0d805"), new Guid("01a2340d-0c00-71ac-9f9e-497e122c9985"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 22, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7a46-ac88-ac8415f6fd7e"), new Guid("01a2340d-0c00-7a12-95e4-f67df30a410c"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 30, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7a8b-bd55-2e87ec30730c"), new Guid("01a2340d-0c00-7d3c-8d3f-9152bb05852a"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 10, new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7b07-a385-5a1d5cedc97f"), new Guid("01a2340d-0c00-704d-93c5-cf835d26b3f6"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 13, new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7b2c-814d-40c814c77c48"), new Guid("01a2340d-0c00-73ff-9b3e-b96b8d38d01e"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 14, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7b76-9833-13602b13f21e"), new Guid("01a2340d-0c00-7edc-8aca-da54fc153684"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 51, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7b94-bd6a-f5fbc6ae1864"), new Guid("01a2340d-0c00-7526-a19b-281eba12c5d5"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 23, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7bb1-a9cc-4e8646036bda"), new Guid("01a2340d-0c00-7e10-bfc8-6ceb6536e98e"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 29, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7bca-80b2-f33fafb3fb12"), new Guid("01a2340d-0c00-78fd-956f-8895664df992"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 18, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7be0-ad8b-202140d4a6c5"), new Guid("01a2340d-0c00-7ebd-92ae-5cb39fefac35"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 39, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7c1c-8e79-ba446022938e"), new Guid("01a2340d-0c00-7391-b5bd-ea8c90aecb3b"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 41, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7c27-bc72-3a64558f8113"), new Guid("01a2340d-0c00-750e-a9bd-e717028b3614"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 53, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7c76-817d-54c7ef182e54"), new Guid("01a2340d-0c00-73da-abe8-1e229f92bf53"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 54, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7c8f-880b-9c15c08e8903"), new Guid("01a2340d-0c00-79c2-9979-46a7b107fd2b"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 26, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7cb0-8e80-0ca7aa76d225"), new Guid("01a2340d-0c00-7809-ac7f-7ed9966555a0"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 3, new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7cd6-b5f6-e684bec1ee5a"), new Guid("01a2340d-0c00-7eda-a239-ceb59c59da73"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 9, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7cd8-a564-c73a3cba0d08"), new Guid("01a2340d-0c00-7283-afc8-4d758e1e2089"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 27, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7d0f-8815-bd0890d78e87"), new Guid("01a2340d-0c00-7d35-bb77-d5f2d7d9af1e"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 27, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7d19-9152-37d9a116cbd2"), new Guid("01a2340d-0c00-7d86-8574-398abfdef040"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 5, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7d58-8f8e-bac3e008d78a"), new Guid("01a2340d-0c00-74ed-9ca0-8fe1b0c99b03"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 16, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7d5c-af02-1285e0fa6e41"), new Guid("01a2340d-0c00-7219-a64a-d63806d937e0"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 37, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7d7a-b68f-df6fdfe37408"), new Guid("01a2340d-0c00-76c8-8eb0-b3ddd589e61f"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 8, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7d8a-a2e7-6c977738dfe2"), new Guid("01a2340d-0c00-7619-9ee7-7892bcad2603"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 4, new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7d90-ad48-f6b8c8d6c73b"), new Guid("01a2340d-0c00-786d-9307-6055049d979e"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 32, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7da9-9191-d0a2f2bcb628"), new Guid("01a2340d-0c00-7d77-884b-871fbba96ccb"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 13, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7e09-8ad4-2c518ed184a5"), new Guid("01a2340d-0c00-7681-a228-e9eba9fbb8d0"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 46, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7ec4-98d9-b2edd3c33270"), new Guid("01a2340d-0c00-76bf-9fa6-2ba5cae6decf"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 11, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7ed9-8327-486fa4124369"), new Guid("01a2340d-0c00-7a58-b07d-a0ee25d9c6e0"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 23, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7ede-8e35-39f846b51308"), new Guid("01a2340d-0c00-7be6-ba4b-2ad519618f8e"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 43, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7ee3-959d-d5734a253410"), new Guid("01a2340d-0c00-7fe6-a39f-fabb43ad023d"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 2, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7f19-88b3-20c6d7545b00"), new Guid("01a2340d-0c00-75ef-8a99-e42cb168c181"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 20, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7f2b-add9-5bebd87bb79b"), new Guid("01a2340d-0c00-732c-9f3b-23e65bc4daf2"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 1, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7f8a-b984-0e5b9f475d57"), new Guid("01a2340d-0c00-78ef-bc4b-13a228d68a0b"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 31, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7fa8-a2ca-f2262be97849"), new Guid("01a2340d-0c00-7e1d-aaa0-fabb837c8669"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 22, new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7fb4-acec-8b077b92b801"), new Guid("01a2340d-0c00-7f15-a24e-641cb9042b6b"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 40, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null },
                    { new Guid("01a2340d-0c00-7fc0-b8fb-3745aa5c21eb"), new Guid("01a2340d-0c00-7319-9413-ef7e9de7b418"), null, new DateTimeOffset(new DateTime(2026, 12, 2, 0, 0, 0, 0, DateTimeKind.Unspecified), new TimeSpan(0, 0, 0, 0, 0)), 1L, 9, new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"), null, null, "Effective", null, null }
                });

            migrationBuilder.CreateIndex(
                name: "IX_organization_settings_default_country_code",
                table: "organization_settings",
                column: "default_country_code");

            migrationBuilder.CreateIndex(
                name: "IX_organization_settings_default_date_format_preset_key",
                table: "organization_settings",
                column: "default_date_format_preset_key");

            migrationBuilder.CreateIndex(
                name: "IX_organization_settings_default_iana_time_zone_id",
                table: "organization_settings",
                column: "default_iana_time_zone_id");

            migrationBuilder.CreateIndex(
                name: "IX_organization_settings_default_language_code",
                table: "organization_settings",
                column: "default_language_code");

            migrationBuilder.CreateIndex(
                name: "IX_organization_settings_default_number_format_preset_key",
                table: "organization_settings",
                column: "default_number_format_preset_key");

            migrationBuilder.CreateIndex(
                name: "IX_organization_settings_default_region_id",
                table: "organization_settings",
                column: "default_region_id");

            migrationBuilder.CreateIndex(
                name: "IX_organization_settings_effective_organization_catalog_change~",
                table: "organization_settings",
                column: "effective_organization_catalog_change_id");

            migrationBuilder.CreateIndex(
                name: "uq_option_lists_global_key",
                table: "option_lists",
                column: "global_list_key",
                unique: true,
                filter: "global_list_key IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "uq_option_lists_tenant_name",
                table: "option_lists",
                columns: new[] { "tenant_id", "option_list_name" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.AddCheckConstraint(
                name: "ck_option_lists_global_key",
                table: "option_lists",
                sql: "global_list_key IS NULL OR global_list_key ~ '^[a-z][a-z0-9_]{0,63}$'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_option_lists_scope",
                table: "option_lists",
                sql: "list_scope_name IN ('Organization','Global') AND (list_scope_name = 'Global') = (tenant_id IS NULL) AND (list_scope_name = 'Global') = (global_list_key IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_option_list_items_administrative_division_id",
                table: "option_list_items",
                column: "administrative_division_id");

            migrationBuilder.CreateIndex(
                name: "IX_option_list_items_country_id",
                table: "option_list_items",
                column: "country_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_option_list_items_geography",
                table: "option_list_items",
                sql: "num_nonnulls(country_id, administrative_division_id) <= 1");

            migrationBuilder.CreateIndex(
                name: "ix_administrative_divisions_country_sort",
                table: "administrative_divisions",
                columns: new[] { "country_id", "display_sort_order" });

            migrationBuilder.CreateIndex(
                name: "uq_administrative_divisions_code",
                table: "administrative_divisions",
                column: "division_code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_countries_geographic_region_id",
                table: "countries",
                column: "geographic_region_id");

            migrationBuilder.CreateIndex(
                name: "uq_geographic_regions_code",
                table: "geographic_regions",
                column: "region_code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_list_option_dependencies_child",
                table: "list_option_dependencies",
                column: "child_option_list_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_list_option_dependencies_parent",
                table: "list_option_dependencies",
                columns: new[] { "parent_option_list_item_id", "dependency_sort_order" });

            migrationBuilder.CreateIndex(
                name: "ix_list_option_dependencies_retired_change",
                table: "list_option_dependencies",
                column: "retired_by_organization_catalog_change_id",
                filter: "retired_by_organization_catalog_change_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_list_option_dependencies_staged_change",
                table: "list_option_dependencies",
                column: "staged_by_organization_catalog_change_id");

            migrationBuilder.CreateIndex(
                name: "uq_list_option_dependencies_effective",
                table: "list_option_dependencies",
                columns: new[] { "tenant_id", "parent_option_list_item_id", "child_option_list_item_id" },
                unique: true,
                filter: "row_version_state_name = 'Effective'")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "uq_list_option_dependencies_staged",
                table: "list_option_dependencies",
                columns: new[] { "tenant_id", "parent_option_list_item_id", "child_option_list_item_id" },
                unique: true,
                filter: "row_version_state_name = 'Staged'")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_option_geographic_affinities_administrative_division_id",
                table: "option_geographic_affinities",
                column: "administrative_division_id");

            migrationBuilder.CreateIndex(
                name: "IX_option_geographic_affinities_affinity_country_id",
                table: "option_geographic_affinities",
                column: "affinity_country_id");

            migrationBuilder.CreateIndex(
                name: "IX_option_geographic_affinities_affinity_geographic_region_id",
                table: "option_geographic_affinities",
                column: "affinity_geographic_region_id");

            migrationBuilder.CreateIndex(
                name: "IX_option_geographic_affinities_country_id",
                table: "option_geographic_affinities",
                column: "country_id");

            migrationBuilder.CreateIndex(
                name: "IX_option_geographic_affinities_date_format_preset_id",
                table: "option_geographic_affinities",
                column: "date_format_preset_id");

            migrationBuilder.CreateIndex(
                name: "IX_option_geographic_affinities_geographic_region_id",
                table: "option_geographic_affinities",
                column: "geographic_region_id");

            migrationBuilder.CreateIndex(
                name: "IX_option_geographic_affinities_number_format_preset_id",
                table: "option_geographic_affinities",
                column: "number_format_preset_id");

            migrationBuilder.CreateIndex(
                name: "IX_option_geographic_affinities_option_list_item_id",
                table: "option_geographic_affinities",
                column: "option_list_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_option_geographic_affinities_retired_change",
                table: "option_geographic_affinities",
                column: "retired_by_organization_catalog_change_id",
                filter: "retired_by_organization_catalog_change_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_option_geographic_affinities_staged_change",
                table: "option_geographic_affinities",
                column: "staged_by_organization_catalog_change_id");

            migrationBuilder.CreateIndex(
                name: "IX_option_geographic_affinities_supported_language_id",
                table: "option_geographic_affinities",
                column: "supported_language_id");

            migrationBuilder.CreateIndex(
                name: "IX_option_geographic_affinities_time_zone_catalog_id",
                table: "option_geographic_affinities",
                column: "time_zone_catalog_id");

            migrationBuilder.CreateIndex(
                name: "uq_option_geographic_affinities_effective",
                table: "option_geographic_affinities",
                columns: new[] { "tenant_id", "catalog_type_key", "geographic_region_id", "country_id", "administrative_division_id", "time_zone_catalog_id", "supported_language_id", "date_format_preset_id", "number_format_preset_id", "option_list_item_id", "affinity_country_id", "affinity_geographic_region_id" },
                unique: true,
                filter: "row_version_state_name = 'Effective'")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "uq_option_geographic_affinities_staged",
                table: "option_geographic_affinities",
                columns: new[] { "tenant_id", "catalog_type_key", "geographic_region_id", "country_id", "administrative_division_id", "time_zone_catalog_id", "supported_language_id", "date_format_preset_id", "number_format_preset_id", "option_list_item_id", "affinity_country_id", "affinity_geographic_region_id" },
                unique: true,
                filter: "row_version_state_name = 'Staged'")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_organization_catalog_changes_tenant_state",
                table: "organization_catalog_changes",
                columns: new[] { "tenant_id", "change_state_name", "change_staged_on" });

            migrationBuilder.CreateIndex(
                name: "uq_organization_catalog_changes_idempotency",
                table: "organization_catalog_changes",
                columns: new[] { "tenant_id", "idempotency_key_digest" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_organization_catalog_option_policies_administrative_divisio~",
                table: "organization_catalog_option_policies",
                column: "administrative_division_id");

            migrationBuilder.CreateIndex(
                name: "IX_organization_catalog_option_policies_country_id",
                table: "organization_catalog_option_policies",
                column: "country_id");

            migrationBuilder.CreateIndex(
                name: "IX_organization_catalog_option_policies_date_format_preset_id",
                table: "organization_catalog_option_policies",
                column: "date_format_preset_id");

            migrationBuilder.CreateIndex(
                name: "IX_organization_catalog_option_policies_field_option_id",
                table: "organization_catalog_option_policies",
                column: "field_option_id");

            migrationBuilder.CreateIndex(
                name: "IX_organization_catalog_option_policies_geographic_region_id",
                table: "organization_catalog_option_policies",
                column: "geographic_region_id");

            migrationBuilder.CreateIndex(
                name: "IX_organization_catalog_option_policies_number_format_preset_id",
                table: "organization_catalog_option_policies",
                column: "number_format_preset_id");

            migrationBuilder.CreateIndex(
                name: "IX_organization_catalog_option_policies_option_list_item_id",
                table: "organization_catalog_option_policies",
                column: "option_list_item_id");

            migrationBuilder.CreateIndex(
                name: "ix_organization_catalog_option_policies_retired_change",
                table: "organization_catalog_option_policies",
                column: "retired_by_organization_catalog_change_id",
                filter: "retired_by_organization_catalog_change_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_organization_catalog_option_policies_staged_change",
                table: "organization_catalog_option_policies",
                column: "staged_by_organization_catalog_change_id");

            migrationBuilder.CreateIndex(
                name: "IX_organization_catalog_option_policies_supported_language_id",
                table: "organization_catalog_option_policies",
                column: "supported_language_id");

            migrationBuilder.CreateIndex(
                name: "IX_organization_catalog_option_policies_time_zone_catalog_id",
                table: "organization_catalog_option_policies",
                column: "time_zone_catalog_id");

            migrationBuilder.CreateIndex(
                name: "uq_organization_catalog_option_policies_effective",
                table: "organization_catalog_option_policies",
                columns: new[] { "tenant_id", "catalog_type_key", "geographic_region_id", "country_id", "administrative_division_id", "time_zone_catalog_id", "supported_language_id", "date_format_preset_id", "number_format_preset_id", "option_list_item_id", "field_option_id" },
                unique: true,
                filter: "row_version_state_name = 'Effective'")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "uq_organization_catalog_option_policies_staged",
                table: "organization_catalog_option_policies",
                columns: new[] { "tenant_id", "catalog_type_key", "geographic_region_id", "country_id", "administrative_division_id", "time_zone_catalog_id", "supported_language_id", "date_format_preset_id", "number_format_preset_id", "option_list_item_id", "field_option_id" },
                unique: true,
                filter: "row_version_state_name = 'Staged'")
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "IX_organization_list_configurations_option_list_id_default_opt~",
                table: "organization_list_configurations",
                columns: new[] { "option_list_id", "default_option_list_item_id" });

            migrationBuilder.CreateIndex(
                name: "ix_organization_list_configurations_retired_change",
                table: "organization_list_configurations",
                column: "retired_by_organization_catalog_change_id",
                filter: "retired_by_organization_catalog_change_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_organization_list_configurations_staged_change",
                table: "organization_list_configurations",
                column: "staged_by_organization_catalog_change_id");

            migrationBuilder.CreateIndex(
                name: "uq_organization_list_configurations_effective",
                table: "organization_list_configurations",
                columns: new[] { "tenant_id", "option_list_id" },
                unique: true,
                filter: "row_version_state_name = 'Effective'");

            migrationBuilder.CreateIndex(
                name: "uq_organization_list_configurations_staged",
                table: "organization_list_configurations",
                columns: new[] { "tenant_id", "option_list_id" },
                unique: true,
                filter: "row_version_state_name = 'Staged'");

            migrationBuilder.CreateIndex(
                name: "IX_organization_setting_candidates_default_country_code",
                table: "organization_setting_candidates",
                column: "default_country_code");

            migrationBuilder.CreateIndex(
                name: "IX_organization_setting_candidates_default_date_format_preset_~",
                table: "organization_setting_candidates",
                column: "default_date_format_preset_key");

            migrationBuilder.CreateIndex(
                name: "IX_organization_setting_candidates_default_iana_time_zone_id",
                table: "organization_setting_candidates",
                column: "default_iana_time_zone_id");

            migrationBuilder.CreateIndex(
                name: "IX_organization_setting_candidates_default_language_code",
                table: "organization_setting_candidates",
                column: "default_language_code");

            migrationBuilder.CreateIndex(
                name: "IX_organization_setting_candidates_default_number_format_prese~",
                table: "organization_setting_candidates",
                column: "default_number_format_preset_key");

            migrationBuilder.CreateIndex(
                name: "IX_organization_setting_candidates_default_region_id",
                table: "organization_setting_candidates",
                column: "default_region_id");

            migrationBuilder.CreateIndex(
                name: "uq_organization_setting_candidates_change",
                table: "organization_setting_candidates",
                column: "organization_catalog_change_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_organization_setting_candidates_staged",
                table: "organization_setting_candidates",
                column: "tenant_id",
                unique: true,
                filter: "candidate_state_name = 'Staged'");

            migrationBuilder.CreateIndex(
                name: "IX_reference_catalog_names_administrative_division_id",
                table: "reference_catalog_names",
                column: "administrative_division_id");

            migrationBuilder.CreateIndex(
                name: "IX_reference_catalog_names_country_id",
                table: "reference_catalog_names",
                column: "country_id");

            migrationBuilder.CreateIndex(
                name: "IX_reference_catalog_names_date_format_preset_id",
                table: "reference_catalog_names",
                column: "date_format_preset_id");

            migrationBuilder.CreateIndex(
                name: "IX_reference_catalog_names_geographic_region_id",
                table: "reference_catalog_names",
                column: "geographic_region_id");

            migrationBuilder.CreateIndex(
                name: "IX_reference_catalog_names_number_format_preset_id",
                table: "reference_catalog_names",
                column: "number_format_preset_id");

            migrationBuilder.CreateIndex(
                name: "IX_reference_catalog_names_supported_language_id",
                table: "reference_catalog_names",
                column: "supported_language_id");

            migrationBuilder.CreateIndex(
                name: "IX_reference_catalog_names_time_zone_catalog_id",
                table: "reference_catalog_names",
                column: "time_zone_catalog_id");

            migrationBuilder.CreateIndex(
                name: "uq_reference_catalog_names_entry_language",
                table: "reference_catalog_names",
                columns: new[] { "catalog_type_key", "geographic_region_id", "country_id", "administrative_division_id", "time_zone_catalog_id", "supported_language_id", "date_format_preset_id", "number_format_preset_id", "language_code" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.CreateIndex(
                name: "ix_time_zone_geographic_mappings_country",
                table: "time_zone_geographic_mappings",
                column: "country_id");

            migrationBuilder.CreateIndex(
                name: "IX_time_zone_geographic_mappings_geographic_region_id",
                table: "time_zone_geographic_mappings",
                column: "geographic_region_id");

            migrationBuilder.CreateIndex(
                name: "uq_time_zone_geographic_mappings_target",
                table: "time_zone_geographic_mappings",
                columns: new[] { "time_zone_catalog_id", "country_id", "geographic_region_id" },
                unique: true)
                .Annotation("Npgsql:NullsDistinct", false);

            migrationBuilder.AddForeignKey(
                name: "fk_option_list_items_country",
                table: "option_list_items",
                column: "country_id",
                principalTable: "countries",
                principalColumn: "country_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_option_list_items_division",
                table: "option_list_items",
                column: "administrative_division_id",
                principalTable: "administrative_divisions",
                principalColumn: "administrative_division_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_option_lists_tenant",
                table: "option_lists",
                column: "tenant_id",
                principalTable: "tenants",
                principalColumn: "tenant_id");

            migrationBuilder.AddForeignKey(
                name: "fk_organization_settings_country",
                table: "organization_settings",
                column: "default_country_code",
                principalTable: "countries",
                principalColumn: "country_code",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_organization_settings_date_format",
                table: "organization_settings",
                column: "default_date_format_preset_key",
                principalTable: "date_format_presets",
                principalColumn: "date_format_preset_key",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_organization_settings_effective_change",
                table: "organization_settings",
                column: "effective_organization_catalog_change_id",
                principalTable: "organization_catalog_changes",
                principalColumn: "organization_catalog_change_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_organization_settings_language",
                table: "organization_settings",
                column: "default_language_code",
                principalTable: "supported_languages",
                principalColumn: "language_code",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_organization_settings_number_format",
                table: "organization_settings",
                column: "default_number_format_preset_key",
                principalTable: "number_format_presets",
                principalColumn: "number_format_preset_key",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_organization_settings_region",
                table: "organization_settings",
                column: "default_region_id",
                principalTable: "geographic_regions",
                principalColumn: "geographic_region_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_organization_settings_time_zone",
                table: "organization_settings",
                column: "default_iana_time_zone_id",
                principalTable: "time_zone_catalog",
                principalColumn: "iana_time_zone_id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.Sql(GuardSql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(DropGuardSql);

            migrationBuilder.DropForeignKey(
                name: "fk_option_list_items_country",
                table: "option_list_items");

            migrationBuilder.DropForeignKey(
                name: "fk_option_list_items_division",
                table: "option_list_items");

            migrationBuilder.DropForeignKey(
                name: "fk_option_lists_tenant",
                table: "option_lists");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_settings_country",
                table: "organization_settings");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_settings_date_format",
                table: "organization_settings");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_settings_effective_change",
                table: "organization_settings");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_settings_language",
                table: "organization_settings");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_settings_number_format",
                table: "organization_settings");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_settings_region",
                table: "organization_settings");

            migrationBuilder.DropForeignKey(
                name: "fk_organization_settings_time_zone",
                table: "organization_settings");

            migrationBuilder.DropTable(
                name: "list_option_dependencies");

            migrationBuilder.DropTable(
                name: "option_geographic_affinities");

            migrationBuilder.DropTable(
                name: "organization_catalog_option_policies");

            migrationBuilder.DropTable(
                name: "organization_list_configurations");

            migrationBuilder.DropTable(
                name: "organization_setting_candidates");

            migrationBuilder.DropTable(
                name: "reference_catalog_names");

            migrationBuilder.DropTable(
                name: "time_zone_geographic_mappings");

            migrationBuilder.DropTable(
                name: "organization_catalog_changes");

            migrationBuilder.DropTable(
                name: "date_format_presets");

            migrationBuilder.DropTable(
                name: "administrative_divisions");

            migrationBuilder.DropTable(
                name: "supported_languages");

            migrationBuilder.DropTable(
                name: "number_format_presets");

            migrationBuilder.DropTable(
                name: "time_zone_catalog");

            migrationBuilder.DropTable(
                name: "countries");

            migrationBuilder.DropTable(
                name: "geographic_regions");

            migrationBuilder.DropIndex(
                name: "IX_organization_settings_default_country_code",
                table: "organization_settings");

            migrationBuilder.DropIndex(
                name: "IX_organization_settings_default_date_format_preset_key",
                table: "organization_settings");

            migrationBuilder.DropIndex(
                name: "IX_organization_settings_default_iana_time_zone_id",
                table: "organization_settings");

            migrationBuilder.DropIndex(
                name: "IX_organization_settings_default_language_code",
                table: "organization_settings");

            migrationBuilder.DropIndex(
                name: "IX_organization_settings_default_number_format_preset_key",
                table: "organization_settings");

            migrationBuilder.DropIndex(
                name: "IX_organization_settings_default_region_id",
                table: "organization_settings");

            migrationBuilder.DropIndex(
                name: "IX_organization_settings_effective_organization_catalog_change~",
                table: "organization_settings");

            migrationBuilder.DropIndex(
                name: "uq_option_lists_global_key",
                table: "option_lists");

            migrationBuilder.DropIndex(
                name: "uq_option_lists_tenant_name",
                table: "option_lists");

            migrationBuilder.DropCheckConstraint(
                name: "ck_option_lists_global_key",
                table: "option_lists");

            migrationBuilder.DropCheckConstraint(
                name: "ck_option_lists_scope",
                table: "option_lists");

            migrationBuilder.DropUniqueConstraint(
                name: "uq_option_list_items_list_item",
                table: "option_list_items");

            migrationBuilder.DropIndex(
                name: "IX_option_list_items_administrative_division_id",
                table: "option_list_items");

            migrationBuilder.DropIndex(
                name: "IX_option_list_items_country_id",
                table: "option_list_items");

            migrationBuilder.DropCheckConstraint(
                name: "ck_option_list_items_geography",
                table: "option_list_items");

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-702d-b4a9-272258918f53"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-704d-93c5-cf835d26b3f6"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-70a6-995b-e51959c51615"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-70fa-96f1-1deb4f0434df"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-70fb-9513-7f0d335d5805"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7104-a5c1-7dbedddc9d72"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-711c-98f8-13acd7c21150"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-711d-aa34-88b0daac6e92"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-711e-a952-ab2f519fc9a7"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-714f-87bc-bfafa72b73ac"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7191-8447-6c72d95f95bf"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-71ac-9f9e-497e122c9985"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-71e0-9332-6d6dbf7d668a"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-71e0-9417-3726e17408cd"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-71f5-875a-88134a9f818d"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-71f6-bdfc-ff1b851ece62"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-71ff-a8bf-af7dc7cf7df2"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7219-a64a-d63806d937e0"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7239-be0e-57a2e5471abb"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7251-b78a-98661580107a"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7283-afc8-4d758e1e2089"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-72b4-97ed-006ab91e5556"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-72d0-ad01-5182723e8c36"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7319-9413-ef7e9de7b418"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-732c-9f3b-23e65bc4daf2"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7354-a477-608821f0f4b4"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-735f-a837-15efaf262f44"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-737d-913c-a237d7504e6d"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7391-b5bd-ea8c90aecb3b"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-73b7-a98f-531fc77b3a27"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-73c3-876e-d9569f543c44"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-73da-abe8-1e229f92bf53"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-73e7-9970-c9c069440a67"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-73ff-9b3e-b96b8d38d01e"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7421-81f9-30792f2804ba"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-74bd-97ef-ef1f18f506a7"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-74c1-831e-68209bc5960e"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-74ed-9ca0-8fe1b0c99b03"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-750e-a9bd-e717028b3614"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7526-a19b-281eba12c5d5"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7531-854c-40a440328489"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7557-83eb-f1d5251850be"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7575-8e2b-53f4d72029a0"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-75ef-8a99-e42cb168c181"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7600-b275-e71a57509e0c"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7607-9dc6-a9b25df8b1cb"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7607-a854-c1658089e13d"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7619-9ee7-7892bcad2603"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7631-855c-8c412b60bb81"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-763f-bda7-f1a29e0816a4"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7654-9771-ad1c8a5d9590"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7675-9e27-d3effad263fe"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7679-b774-ac262f4bf895"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7681-a228-e9eba9fbb8d0"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7682-87f2-66dda27e0ac1"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-76bf-9fa6-2ba5cae6decf"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-76c8-8eb0-b3ddd589e61f"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-76e7-8033-d01f5addde5f"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-77d1-8a3d-acaf327fa13e"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-77e7-ad86-e42b4431bc64"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-77fa-98a8-d8a567e2d482"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7809-ac7f-7ed9966555a0"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7827-9113-4ba95c457ff1"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-786d-9307-6055049d979e"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-78c1-9e61-dc839bd6bd1b"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-78d1-b1ef-21245558ea7b"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-78e3-94a0-5233f6a5cc62"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-78ef-bc4b-13a228d68a0b"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-78fd-956f-8895664df992"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7955-9a14-7cc5c07ea9e0"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-799b-b87f-ee34cb4a0ba7"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-79c2-9979-46a7b107fd2b"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-79c4-9808-bd7d05b9cea9"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-79d8-b5b1-8185ee168bdc"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7a12-95e4-f67df30a410c"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7a2f-a2d3-b0487d2caf05"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7a3f-aa0a-f9a962a7deb1"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7a58-b07d-a0ee25d9c6e0"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7a5b-bab6-068c997289ee"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7a9e-a33b-a22f323a770f"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7ac6-8132-ace76e76062e"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7afe-badd-6229c42e7ca2"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7b33-858b-19a455a09d1e"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7b49-bfcc-3f696e2088b6"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7bab-850b-97669b7f16c0"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7baf-9d11-31608e28c94e"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7baf-a915-932aefb6994e"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7be6-ba4b-2ad519618f8e"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7c1a-8b98-595175644d9d"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7c4f-ad90-96caffaf09da"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7c72-b849-ddddfbb38f03"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7c8a-9da2-e5f35f3c176d"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7c97-b56d-d5706c7f61e7"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7ccb-a0ee-f48da7c45200"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7d0d-827f-d16d33268987"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7d2c-8845-1a527ef99fa9"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7d35-bb77-d5f2d7d9af1e"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7d3c-8d3f-9152bb05852a"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7d43-8c3b-21b645b88775"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7d76-b101-76c51005a033"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7d77-884b-871fbba96ccb"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7d86-8574-398abfdef040"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7d9b-ad6f-be2b383adcf4"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7db6-86fe-115c377225ad"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7dff-952f-3d3428425e1a"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7e10-bfc8-6ceb6536e98e"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7e16-9970-a38eb252bfb2"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7e1d-aaa0-fabb837c8669"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7e63-b955-d243fbdf6f08"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7e8b-9b1f-32400d11dc9b"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7ebd-92ae-5cb39fefac35"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7ec9-b3ed-99323ade95f9"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7eda-a239-ceb59c59da73"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7edc-8aca-da54fc153684"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7f15-a24e-641cb9042b6b"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7f16-b420-7f4eb6881b1e"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7f45-a546-e3e40f71eb31"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7f50-a19c-bbc8362ed937"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7f75-b700-383af2cf731b"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7fbb-b444-9e055fa3f049"));

            migrationBuilder.DeleteData(
                table: "option_list_items",
                keyColumn: "option_list_item_id",
                keyValue: new Guid("01a2340d-0c00-7fe6-a39f-fabb43ad023d"));

            migrationBuilder.DeleteData(
                table: "option_lists",
                keyColumn: "option_list_id",
                keyValue: new Guid("01a2340d-0c00-7719-914d-c756b32e960d"));

            migrationBuilder.DeleteData(
                table: "option_lists",
                keyColumn: "option_list_id",
                keyValue: new Guid("01a2340d-0c00-77f7-afd9-f19b8e413c39"));

            migrationBuilder.DeleteData(
                table: "option_lists",
                keyColumn: "option_list_id",
                keyValue: new Guid("01a2340d-0c00-79e4-8d9e-45c1e800a9a5"));

            migrationBuilder.DeleteData(
                table: "option_lists",
                keyColumn: "option_list_id",
                keyValue: new Guid("01a2340d-0c00-7bd5-ab17-4fb61338b126"));

            migrationBuilder.DropColumn(
                name: "default_region_id",
                table: "organization_settings");

            migrationBuilder.DropColumn(
                name: "effective_organization_catalog_change_id",
                table: "organization_settings");

            migrationBuilder.DropColumn(
                name: "global_list_key",
                table: "option_lists");

            migrationBuilder.DropColumn(
                name: "list_scope_name",
                table: "option_lists");

            migrationBuilder.DropColumn(
                name: "administrative_division_id",
                table: "option_list_items");

            migrationBuilder.DropColumn(
                name: "country_id",
                table: "option_list_items");

            migrationBuilder.AlterColumn<Guid>(
                name: "tenant_id",
                table: "option_lists",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "uq_option_lists_tenant_name",
                table: "option_lists",
                columns: new[] { "tenant_id", "option_list_name" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_option_lists_tenant",
                table: "option_lists",
                column: "tenant_id",
                principalTable: "tenants",
                principalColumn: "tenant_id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
