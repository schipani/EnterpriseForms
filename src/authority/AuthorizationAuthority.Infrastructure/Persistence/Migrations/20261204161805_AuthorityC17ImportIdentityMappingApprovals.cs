using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC17ImportIdentityMappingApprovals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "import_identity_mapping_approvals",
                schema: "authority",
                columns: table => new
                {
                    import_identity_mapping_approval_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    migration_import_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mapping_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    source_export_authorization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    package_manifest_sha256 = table.Column<byte[]>(type: "bytea", nullable: false),
                    approved_mapping_json = table.Column<string>(type: "jsonb", nullable: false),
                    mapped_target_count = table.Column<int>(type: "integer", nullable: false),
                    owner_mapping_count = table.Column<int>(type: "integer", nullable: false),
                    approved_by_authority_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    approved_by_identity_binding_id = table.Column<Guid>(type: "uuid", nullable: false),
                    approved_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    approval_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_import_identity_mapping_approvals", x => x.import_identity_mapping_approval_id);
                    table.CheckConstraint("ck_import_identity_mapping_approval_counts", "mapped_target_count >= 0 AND owner_mapping_count >= 0 AND owner_mapping_count <= mapped_target_count + owner_mapping_count");
                    table.CheckConstraint("ck_import_identity_mapping_approval_digests", "octet_length(mapping_digest) = 32 AND octet_length(package_manifest_sha256) = 32");
                    table.CheckConstraint("ck_import_identity_mapping_approval_expiry", "approval_expires_on > approved_on");
                    table.ForeignKey(
                        name: "fk_import_identity_mapping_approval_binding",
                        column: x => x.approved_by_identity_binding_id,
                        principalSchema: "authority",
                        principalTable: "identity_bindings",
                        principalColumn: "identity_binding_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_import_identity_mapping_approval_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_import_identity_mapping_approval_job",
                schema: "authority",
                table: "import_identity_mapping_approvals",
                columns: new[] { "organization_id", "migration_import_job_id", "approved_on" });

            migrationBuilder.CreateIndex(
                name: "IX_import_identity_mapping_approvals_approved_by_identity_bind~",
                schema: "authority",
                table: "import_identity_mapping_approvals",
                column: "approved_by_identity_binding_id");
            // Review C17-M7: approvals are insert-only (a changed mapping is a new approval); the runtime has SELECT, INSERT only.
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_import_identity_mapping_approval_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp AS $guard$
                BEGIN
                    RAISE EXCEPTION 'IMPORT_IDENTITY_MAPPING_APPROVAL_INSERT_ONLY' USING ERRCODE = 'check_violation';
                END
                $guard$;
                REVOKE ALL ON FUNCTION authority.guard_import_identity_mapping_approval_update() FROM PUBLIC;
                CREATE TRIGGER trg_import_identity_mapping_approval_update
                    BEFORE UPDATE OR DELETE ON authority.import_identity_mapping_approvals
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_import_identity_mapping_approval_update();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS trg_import_identity_mapping_approval_update ON authority.import_identity_mapping_approvals; DROP FUNCTION IF EXISTS authority.guard_import_identity_mapping_approval_update();");

            migrationBuilder.DropTable(
                name: "import_identity_mapping_approvals",
                schema: "authority");
        }
    }
}
