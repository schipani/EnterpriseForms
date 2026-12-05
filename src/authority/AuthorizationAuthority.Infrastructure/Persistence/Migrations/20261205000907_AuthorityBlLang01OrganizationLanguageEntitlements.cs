using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityBlLang01OrganizationLanguageEntitlements : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "organization_language_entitlements",
                schema: "authority",
                columns: table => new
                {
                    organization_language_entitlement_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    permitted_language_codes = table.Column<string[]>(type: "text[]", nullable: false),
                    awaiting_enablement_language_codes = table.Column<string[]>(type: "text[]", nullable: false),
                    entitlement_revision = table.Column<long>(type: "bigint", nullable: false),
                    entitlement_created_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    entitlement_modified_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    modified_by_platform_operator_id = table.Column<Guid>(type: "uuid", nullable: true),
                    modified_by_authority_user_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_organization_language_entitlements", x => x.organization_language_entitlement_id);
                    table.CheckConstraint("ck_organization_language_entitlement_actor", "(modified_by_platform_operator_id IS NULL) <> (modified_by_authority_user_id IS NULL)");
                    table.CheckConstraint("ck_organization_language_entitlement_awaiting", "awaiting_enablement_language_codes <@ permitted_language_codes AND NOT ('en' = ANY(awaiting_enablement_language_codes))");
                    table.CheckConstraint("ck_organization_language_entitlement_permitted", "cardinality(permitted_language_codes) BETWEEN 1 AND 10 AND permitted_language_codes <@ ARRAY['en','fr','es','it','zh-Hans','de','pt','ar','hi','ru']::text[] AND 'en' = ANY(permitted_language_codes)");
                    table.CheckConstraint("ck_organization_language_entitlement_revision", "entitlement_revision >= 1");
                    table.ForeignKey(
                        name: "fk_organization_language_entitlement_operator",
                        column: x => x.modified_by_platform_operator_id,
                        principalSchema: "authority",
                        principalTable: "platform_operators",
                        principalColumn: "platform_operator_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_organization_language_entitlement_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_organization_language_entitlement_operator",
                schema: "authority",
                table: "organization_language_entitlements",
                column: "modified_by_platform_operator_id");

            migrationBuilder.CreateIndex(
                name: "uq_organization_language_entitlement_org",
                schema: "authority",
                table: "organization_language_entitlements",
                column: "organization_id",
                unique: true);

            // BL-LANG-01 (C-245): defence in depth for the entitlement row. A CHECK cannot hold a sub-select, so this trigger rejects duplicate
            // codes on insert and update; an existing row keeps its identity, organization and creation time, and its revision only grows.
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_organization_language_entitlement_write() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF (SELECT count(DISTINCT c) FROM unnest(NEW.permitted_language_codes) AS c) <> cardinality(NEW.permitted_language_codes)
                       OR (SELECT count(DISTINCT c) FROM unnest(NEW.awaiting_enablement_language_codes) AS c) <> cardinality(NEW.awaiting_enablement_language_codes) THEN
                        RAISE EXCEPTION 'BL-LANG-01: language codes of an entitlement are distinct' USING ERRCODE = 'check_violation';
                    END IF;
                    IF TG_OP = 'UPDATE' THEN
                        IF NEW.organization_language_entitlement_id IS DISTINCT FROM OLD.organization_language_entitlement_id
                           OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                           OR NEW.entitlement_created_on IS DISTINCT FROM OLD.entitlement_created_on THEN
                            RAISE EXCEPTION 'BL-LANG-01: a language entitlement keeps its identity and organization' USING ERRCODE = 'check_violation';
                        END IF;
                        IF NEW.entitlement_revision <= OLD.entitlement_revision THEN
                            RAISE EXCEPTION 'BL-LANG-01: a language entitlement change advances its revision' USING ERRCODE = 'check_violation';
                        END IF;
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_organization_language_entitlement_write
                    BEFORE INSERT OR UPDATE ON authority.organization_language_entitlements
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_organization_language_entitlement_write();
                REVOKE ALL ON FUNCTION authority.guard_organization_language_entitlement_write() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "organization_language_entitlements",
                schema: "authority");

            migrationBuilder.Sql("DROP FUNCTION IF EXISTS authority.guard_organization_language_entitlement_write();");
        }
    }
}
