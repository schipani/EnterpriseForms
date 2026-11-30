using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AuthorizationAuthority.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AuthorityC13ImportAuthorizations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "import_authorizations",
                schema: "authority",
                columns: table => new
                {
                    import_authorization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    import_job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_authority_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_by_identity_binding_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bound_authenticated_session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    bound_session_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    session_bound_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    session_rebind_count = table.Column<int>(type: "integer", nullable: false),
                    approval_request_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    dry_run_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    parts_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    job_seed_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    approved_item_set_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    owner_subject_kind_name = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    owner_team_id = table.Column<Guid>(type: "uuid", nullable: true),
                    approved_form_versions_json = table.Column<string>(type: "jsonb", nullable: false),
                    approved_item_count = table.Column<int>(type: "integer", nullable: false),
                    approved_document_entry_count = table.Column<int>(type: "integer", nullable: false),
                    approved_authorization_revision = table.Column<long>(type: "bigint", nullable: false),
                    approved_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    original_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    authorization_expires_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expiry_extended_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    authorization_revoked_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    authorization_revocation_reason_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    authorization_revoked_by_name = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_import_authorizations", x => x.import_authorization_id);
                    table.CheckConstraint("ck_import_authorization_counts", "approved_item_count BETWEEN 1 AND 2000 AND approved_document_entry_count BETWEEN 0 AND 10000 AND session_rebind_count >= 0");
                    table.CheckConstraint("ck_import_authorization_digests", "octet_length(bound_session_digest) = 32 AND octet_length(approval_request_digest) = 32 AND octet_length(dry_run_digest) = 32 AND octet_length(parts_digest) = 32 AND octet_length(job_seed_digest) = 32 AND octet_length(approved_item_set_digest) = 32");
                    table.CheckConstraint("ck_import_authorization_expiry", "original_expires_on > approved_on AND authorization_expires_on >= original_expires_on AND authorization_expires_on <= original_expires_on + interval '24 hours' AND (expiry_extended_on IS NULL) = (authorization_expires_on = original_expires_on)");
                    table.CheckConstraint("ck_import_authorization_owner", "(owner_subject_kind_name = 'User' AND owner_team_id IS NULL) OR (owner_subject_kind_name = 'Team' AND owner_team_id IS NOT NULL)");
                    table.CheckConstraint("ck_import_authorization_revocation", "(authorization_revoked_on IS NULL) = (authorization_revocation_reason_code IS NULL) AND (authorization_revoked_on IS NULL) = (authorization_revoked_by_name IS NULL)");
                    table.ForeignKey(
                        name: "fk_import_authorization_binding",
                        column: x => x.requested_by_identity_binding_id,
                        principalSchema: "authority",
                        principalTable: "identity_bindings",
                        principalColumn: "identity_binding_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_import_authorization_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_import_authorization_session",
                        column: x => x.bound_authenticated_session_id,
                        principalSchema: "authority",
                        principalTable: "authenticated_sessions",
                        principalColumn: "authenticated_session_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "import_authorization_items",
                schema: "authority",
                columns: table => new
                {
                    import_authorization_item_id = table.Column<Guid>(type: "uuid", nullable: false),
                    import_authorization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: false),
                    item_ordinal = table.Column<int>(type: "integer", nullable: false),
                    source_row_number = table.Column<int>(type: "integer", nullable: false),
                    item_path = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    parent_item_path = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: true),
                    form_definition_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_version_id = table.Column<Guid>(type: "uuid", nullable: false),
                    form_relationship_definition_id = table.Column<Guid>(type: "uuid", nullable: true),
                    derived_form_record_id = table.Column<Guid>(type: "uuid", nullable: false),
                    parent_form_record_id = table.Column<Guid>(type: "uuid", nullable: true),
                    item_candidate_digest = table.Column<byte[]>(type: "bytea", nullable: false),
                    document_entries_json = table.Column<string>(type: "jsonb", nullable: false),
                    document_entry_count = table.Column<int>(type: "integer", nullable: false),
                    registered_by_security_command_id = table.Column<Guid>(type: "uuid", nullable: true),
                    record_registered_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    first_content_operation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    first_content_committed_on = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_import_authorization_items", x => x.import_authorization_item_id);
                    table.CheckConstraint("ck_import_authorization_item_digest", "octet_length(item_candidate_digest) = 32");
                    table.CheckConstraint("ck_import_authorization_item_first_content", "(first_content_operation_id IS NULL) = (first_content_committed_on IS NULL) AND (first_content_operation_id IS NULL OR registered_by_security_command_id IS NOT NULL)");
                    table.CheckConstraint("ck_import_authorization_item_numbers", "item_ordinal >= 0 AND source_row_number >= 1 AND document_entry_count >= 0");
                    table.CheckConstraint("ck_import_authorization_item_parent", "(parent_item_path IS NULL) = (parent_form_record_id IS NULL) AND (parent_item_path IS NULL) = (form_relationship_definition_id IS NULL) AND parent_form_record_id IS DISTINCT FROM derived_form_record_id");
                    table.CheckConstraint("ck_import_authorization_item_registration", "(registered_by_security_command_id IS NULL) = (record_registered_on IS NULL)");
                    table.ForeignKey(
                        name: "fk_import_authorization_item_authorization",
                        column: x => x.import_authorization_id,
                        principalSchema: "authority",
                        principalTable: "import_authorizations",
                        principalColumn: "import_authorization_id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_import_authorization_item_org",
                        column: x => x.organization_id,
                        principalSchema: "authority",
                        principalTable: "organization_authorization_states",
                        principalColumn: "organization_id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_import_authorization_item_registered_command",
                        column: x => x.registered_by_security_command_id,
                        principalSchema: "authority",
                        principalTable: "security_commands",
                        principalColumn: "security_command_id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_import_authorization_items_registered_by_security_command_id",
                schema: "authority",
                table: "import_authorization_items",
                column: "registered_by_security_command_id");

            migrationBuilder.CreateIndex(
                name: "uq_import_authorization_item_ordinal",
                schema: "authority",
                table: "import_authorization_items",
                columns: new[] { "import_authorization_id", "item_ordinal" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_import_authorization_item_path",
                schema: "authority",
                table: "import_authorization_items",
                columns: new[] { "import_authorization_id", "item_path" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "uq_import_authorization_item_record",
                schema: "authority",
                table: "import_authorization_items",
                columns: new[] { "organization_id", "derived_form_record_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_import_authorization_requester",
                schema: "authority",
                table: "import_authorizations",
                columns: new[] { "organization_id", "requested_by_authority_user_id" });

            migrationBuilder.CreateIndex(
                name: "IX_import_authorizations_bound_authenticated_session_id",
                schema: "authority",
                table: "import_authorizations",
                column: "bound_authenticated_session_id");

            migrationBuilder.CreateIndex(
                name: "IX_import_authorizations_requested_by_identity_binding_id",
                schema: "authority",
                table: "import_authorizations",
                column: "requested_by_identity_binding_id");

            migrationBuilder.CreateIndex(
                name: "uq_import_authorization_job",
                schema: "authority",
                table: "import_authorizations",
                columns: new[] { "organization_id", "import_job_id" },
                unique: true);

            // Phase C13 WP1 (WP-0 §3.4, §5): the authorization's identity, importer, bound digests, owner, form versions, counts and original
            // expiry never change; the expiry moves once (the single rebind extension, capped by ck_import_authorization_expiry); a revocation
            // is final. An approved item never changes except its registration stamp and its first-content stamp, each written once from NULL.
            migrationBuilder.Sql("""
                CREATE FUNCTION authority.guard_import_authorization_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.import_authorization_id IS DISTINCT FROM OLD.import_authorization_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.import_job_id IS DISTINCT FROM OLD.import_job_id
                       OR NEW.requested_by_authority_user_id IS DISTINCT FROM OLD.requested_by_authority_user_id
                       OR NEW.requested_by_identity_binding_id IS DISTINCT FROM OLD.requested_by_identity_binding_id
                       OR NEW.approval_request_digest IS DISTINCT FROM OLD.approval_request_digest
                       OR NEW.dry_run_digest IS DISTINCT FROM OLD.dry_run_digest
                       OR NEW.parts_digest IS DISTINCT FROM OLD.parts_digest
                       OR NEW.job_seed_digest IS DISTINCT FROM OLD.job_seed_digest
                       OR NEW.approved_item_set_digest IS DISTINCT FROM OLD.approved_item_set_digest
                       OR NEW.owner_subject_kind_name IS DISTINCT FROM OLD.owner_subject_kind_name
                       OR NEW.owner_team_id IS DISTINCT FROM OLD.owner_team_id
                       OR NEW.approved_form_versions_json IS DISTINCT FROM OLD.approved_form_versions_json
                       OR NEW.approved_item_count IS DISTINCT FROM OLD.approved_item_count
                       OR NEW.approved_document_entry_count IS DISTINCT FROM OLD.approved_document_entry_count
                       OR NEW.approved_authorization_revision IS DISTINCT FROM OLD.approved_authorization_revision
                       OR NEW.approved_on IS DISTINCT FROM OLD.approved_on
                       OR NEW.original_expires_on IS DISTINCT FROM OLD.original_expires_on THEN
                        RAISE EXCEPTION 'C13: the import authorization binding is immutable' USING ERRCODE = 'check_violation';
                    END IF;
                    IF NEW.session_rebind_count < OLD.session_rebind_count
                       OR (OLD.expiry_extended_on IS NOT NULL AND (NEW.expiry_extended_on IS DISTINCT FROM OLD.expiry_extended_on OR NEW.authorization_expires_on IS DISTINCT FROM OLD.authorization_expires_on))
                       OR (OLD.expiry_extended_on IS NULL AND NEW.expiry_extended_on IS NULL AND NEW.authorization_expires_on IS DISTINCT FROM OLD.authorization_expires_on) THEN
                        RAISE EXCEPTION 'C13: the import authorization expiry moves at most once, by the rebind extension' USING ERRCODE = 'check_violation';
                    END IF;
                    IF OLD.authorization_revoked_on IS NOT NULL AND (NEW.authorization_revoked_on IS DISTINCT FROM OLD.authorization_revoked_on
                       OR NEW.authorization_revocation_reason_code IS DISTINCT FROM OLD.authorization_revocation_reason_code
                       OR NEW.authorization_revoked_by_name IS DISTINCT FROM OLD.authorization_revoked_by_name
                       OR NEW.bound_authenticated_session_id IS DISTINCT FROM OLD.bound_authenticated_session_id
                       OR NEW.bound_session_digest IS DISTINCT FROM OLD.bound_session_digest
                       OR NEW.authorization_expires_on IS DISTINCT FROM OLD.authorization_expires_on
                       OR NEW.expiry_extended_on IS DISTINCT FROM OLD.expiry_extended_on) THEN
                        RAISE EXCEPTION 'C13: a revoked import authorization is final' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_import_authorization_update
                    BEFORE UPDATE ON authority.import_authorizations
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_import_authorization_update();

                CREATE FUNCTION authority.guard_import_authorization_item_update() RETURNS trigger
                LANGUAGE plpgsql SET search_path = pg_catalog, pg_temp
                AS $$
                BEGIN
                    IF NEW.import_authorization_item_id IS DISTINCT FROM OLD.import_authorization_item_id
                       OR NEW.import_authorization_id IS DISTINCT FROM OLD.import_authorization_id
                       OR NEW.organization_id IS DISTINCT FROM OLD.organization_id
                       OR NEW.item_ordinal IS DISTINCT FROM OLD.item_ordinal
                       OR NEW.source_row_number IS DISTINCT FROM OLD.source_row_number
                       OR NEW.item_path IS DISTINCT FROM OLD.item_path
                       OR NEW.parent_item_path IS DISTINCT FROM OLD.parent_item_path
                       OR NEW.form_definition_id IS DISTINCT FROM OLD.form_definition_id
                       OR NEW.form_version_id IS DISTINCT FROM OLD.form_version_id
                       OR NEW.form_relationship_definition_id IS DISTINCT FROM OLD.form_relationship_definition_id
                       OR NEW.derived_form_record_id IS DISTINCT FROM OLD.derived_form_record_id
                       OR NEW.parent_form_record_id IS DISTINCT FROM OLD.parent_form_record_id
                       OR NEW.item_candidate_digest IS DISTINCT FROM OLD.item_candidate_digest
                       OR NEW.document_entries_json IS DISTINCT FROM OLD.document_entries_json
                       OR NEW.document_entry_count IS DISTINCT FROM OLD.document_entry_count THEN
                        RAISE EXCEPTION 'C13: an approved import item is immutable' USING ERRCODE = 'check_violation';
                    END IF;
                    IF (OLD.registered_by_security_command_id IS NOT NULL AND (NEW.registered_by_security_command_id IS DISTINCT FROM OLD.registered_by_security_command_id
                           OR NEW.record_registered_on IS DISTINCT FROM OLD.record_registered_on))
                       OR (OLD.first_content_operation_id IS NOT NULL AND (NEW.first_content_operation_id IS DISTINCT FROM OLD.first_content_operation_id
                           OR NEW.first_content_committed_on IS DISTINCT FROM OLD.first_content_committed_on)) THEN
                        RAISE EXCEPTION 'C13: an import item is registered once and its first content is recorded once' USING ERRCODE = 'check_violation';
                    END IF;
                    RETURN NEW;
                END
                $$;
                CREATE TRIGGER trg_import_authorization_item_update
                    BEFORE UPDATE ON authority.import_authorization_items
                    FOR EACH ROW EXECUTE FUNCTION authority.guard_import_authorization_item_update();
                REVOKE ALL ON FUNCTION authority.guard_import_authorization_update() FROM PUBLIC;
                REVOKE ALL ON FUNCTION authority.guard_import_authorization_item_update() FROM PUBLIC;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "import_authorization_items",
                schema: "authority");

            migrationBuilder.DropTable(
                name: "import_authorizations",
                schema: "authority");

            migrationBuilder.Sql("""
                DROP FUNCTION IF EXISTS authority.guard_import_authorization_update();
                DROP FUNCTION IF EXISTS authority.guard_import_authorization_item_update();
                """);
        }
    }
}
